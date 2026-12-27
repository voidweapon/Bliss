using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Bliss.Core;
using Bliss.Id;
using Bliss.Core.Network;
using ET;
using NUnit.Framework;

[assembly: LevelOfParallelism(1)]

namespace Bliss.ServerE2ETest;

/// <summary>Exercises the production Realm, Gate, and Map protocol against one real Server process.</summary>
[TestFixture]
[NonParallelizable]
public sealed class ServerE2ETests
{
    private int serverProcessId;
    private int serverZone;
    private int validMapId;
    private const int INVALID_MAP_ID = int.MaxValue;
    private const int SERVER_READY_TIMEOUT_SECONDS = 60, PROTOCOL_TIMEOUT_SECONDS = 75;
    private const int SERVER_CLEANUP_TIMEOUT_SECONDS = 10;
    private const int SERVER_FORCE_KILL_WAIT_SECONDS = 1;
    private const int REALM_LOGIN_TIMER_TIMEOUT_SECONDS = 3;
    private const int REALM_LOGIN_TIMER_MINIMUM_MILLISECONDS = 500;
    private const int REALM_LOGIN_TIMER_MAXIMUM_MILLISECONDS = 3000;
    private const string MAP_TRANSFER_LOG_SOURCE = "(MessageHandler_M2M_UnitTransferRequest.cs:";
    private const string GATE_MAP_ENTRY_LOG_SOURCE = "(MessageHandler_C2G_EnterMap.cs:";

    private readonly TaskCompletionSource serverReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object serverLogLock = new();
    private readonly List<string> mapEntryLog = new();
    private Process? server;
    private StreamWriter? serverLog;
    private Task? stdoutReader;
    private Task? stderrReader;
    private ILogger? previousLogger;
    private string? lifecycleEventsPath;
    private static readonly object protocolEventLock = new();
    private static string? protocolEventsPath;
    private static long protocolTraceStartTimestamp;
    private static int messageSequence;
    private World? world;
    private Root? clientRoot;
    private NetworkComponent? networkComponent;
    internal static M2C_ChangeMap? ChangeMap { get; set; }
    internal static M2C_CreateMyUnit? CreateMyUnit { get; set; }

    /// <summary>Starts the configured Server process and waits for its live readiness log.</summary>
    [OneTimeSetUp]
    public async Task StartServer()
    {
        this.serverProcessId = readIntEnvironment("BLISS_SERVER_E2E_PROCESS_ID", 1);
        this.serverZone = readIntEnvironment("BLISS_SERVER_E2E_ZONE", 1);
        this.validMapId = readIntEnvironment("BLISS_SERVER_E2E_VALID_MAP_ID", 5);
        string outputDirectory = Environment.GetEnvironmentVariable("BLISS_SERVER_E2E_OUTPUT_DIRECTORY")
            ?? throw new InvalidOperationException("The runner did not provide the run evidence directory.");
        this.lifecycleEventsPath = Path.Combine(outputDirectory, "server-lifecycle.jsonl");
        initializeProtocolTrace(Path.Combine(outputDirectory, "client-protocol-events.jsonl"));
        this.serverLog = new StreamWriter(
            Path.Combine(outputDirectory, "server.log"), append: false, System.Text.Encoding.UTF8)
        {
            AutoFlush = true,
        };
        this.previousLogger = Log.Logger;
        Log.Logger = new ServerE2ELogger();
        this.initializeClientRuntime();

        string repositoryRoot = Environment.GetEnvironmentVariable("BLISS_SERVER_E2E_REPOSITORY_ROOT")
            ?? throw new InvalidOperationException("The runner did not provide the repository root.");
        string serverProgram = Path.Combine(repositoryRoot, "Bin", "App.dll");
        if (!File.Exists(serverProgram))
        {
            throw new FileNotFoundException("The current Server build output was not found.", serverProgram);
        }

        ProcessStartInfo startInfo = new("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(serverProgram)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        startInfo.ArgumentList.Add(serverProgram);
        startInfo.ArgumentList.Add("--Process");
        startInfo.ArgumentList.Add(this.serverProcessId.ToString());
        this.server = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start the current Server process.");
        this.writeLifecycleEvent("server_started", this.server.Id);
        this.stdoutReader = this.captureOutput(this.server.StandardOutput);
        this.stderrReader = this.captureOutput(this.server.StandardError);

        Task exited = this.server.WaitForExitAsync();
        if (!await waitForReadiness(
                this.serverReady.Task, exited, TimeSpan.FromSeconds(SERVER_READY_TIMEOUT_SECONDS)))
        {
            bool exitedBeforeReadiness = this.server.HasExited;
            this.writeLifecycleEvent(
                exitedBeforeReadiness ? "server_exited_before_readiness" : "readiness_timeout",
                this.server.Id,
                exitedBeforeReadiness ? this.server.ExitCode : null);
            string exitStatus = this.server.HasExited
                ? this.server.ExitCode.ToString()
                : "still running";
            throw new TimeoutException(
                $"Server PID {this.server.Id} did not emit its readiness line within "
                + $"{SERVER_READY_TIMEOUT_SECONDS} seconds ({exitStatus}).");
        }
        if (this.server.HasExited)
        {
            this.writeLifecycleEvent("server_exited_after_readiness_signal", this.server.Id);
            throw new InvalidOperationException(
                $"Server PID {this.server.Id} exited immediately after its readiness line "
                + $"(exit {this.server.ExitCode}).");
        }
        this.writeLifecycleEvent("readiness_succeeded", this.server.Id);
    }

    internal static async Task<bool> waitForReadiness(Task ready, Task exited, TimeSpan timeout)
    {
        Task deadline = Task.Delay(timeout);
        Task completed = await Task.WhenAny(ready, exited, deadline);
        return completed == ready;
    }

    /// <summary>Creates a client Root and UDP network component for one protocol case.</summary>
    [SetUp]
    public void CreateClient()
    {
        this.clientRoot = Bliss.Tests.RootTestHelper.createManualRoot(
            880001, this.serverZone, ELogicSceneType.Client, nameof(ServerE2ETests));
        this.clientRoot.Scene.AddComponent<Bliss.Timer.TimerComponent>();
        this.networkComponent = this.clientRoot.Scene.AddComponent<NetworkComponent, NetworkClientParam>(new NetworkClientParam
        {
            AddressFamily = AddressFamily.InterNetwork,
            DriverType = ENetDriverType.Udp,
            UseNetThread = true,
        });
        resetMessages();
    }

    /// <summary>Releases the client Root between protocol cases.</summary>
    [TearDown]
    public void DisposeClient()
    {
        this.clientRoot?.Dispose();
        this.clientRoot = null;
        this.networkComponent = null;
        resetMessages();
    }

    /// <summary>Stops only the Server process started by this fixture and releases runtime state.</summary>
    [OneTimeTearDown]
    public async Task StopServer()
    {
        try
        {
            if (this.server is { HasExited: false } process)
            {
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
                {
                    using Process signal = Process.Start(new ProcessStartInfo("/bin/kill", $"-TERM {process.Id}")
                    {
                        UseShellExecute = false,
                    }) ?? throw new InvalidOperationException("Failed to signal the owned Server process.");
                    await signal.WaitForExitAsync();
                }
                else
                {
                    // Windows console Server has no main window. This is owned forced cleanup,
                    // not graceful shutdown evidence; the Sprint-4 stop stage covers that.
                    process.Kill(entireProcessTree: true);
                }

                using CancellationTokenSource cleanupDeadline =
                    new(TimeSpan.FromSeconds(
                        SERVER_CLEANUP_TIMEOUT_SECONDS - SERVER_FORCE_KILL_WAIT_SECONDS));
                try
                {
                    await process.WaitForExitAsync(cleanupDeadline.Token);
                }
                catch (OperationCanceledException) when (!process.HasExited)
                {
                    process.Kill(entireProcessTree: false);
                    await process.WaitForExitAsync().WaitAsync(
                        TimeSpan.FromSeconds(SERVER_FORCE_KILL_WAIT_SECONDS));
                }
            }

            if (this.server is not null)
            {
                await this.server.WaitForExitAsync();
            }
            this.clientRoot?.Dispose();
            this.clientRoot = null;
            if (this.stdoutReader is not null && this.stderrReader is not null)
            {
                await Task.WhenAll(this.stdoutReader, this.stderrReader);
            }
            this.serverLog?.Dispose();
            this.world?.Dispose();
            this.world = null;
        }
        finally
        {
            Log.Logger = this.previousLogger;
        }
    }

    private void writeLifecycleEvent(string eventName, int processId, int? exitCode = null)
    {
        string path = this.lifecycleEventsPath
            ?? throw new InvalidOperationException("The lifecycle evidence path was not initialized.");
        string json = JsonSerializer.Serialize(new
        {
            @event = eventName,
            pid = processId,
            exit_code = exitCode,
            timestamp_utc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        });
        File.AppendAllText(path, json + Environment.NewLine);
    }

    private static void initializeProtocolTrace(string path)
    {
        lock (protocolEventLock)
        {
            File.WriteAllText(path, string.Empty);
            protocolEventsPath = path;
            protocolTraceStartTimestamp = Stopwatch.GetTimestamp();
            messageSequence = 0;
        }
        recordProtocolEvent("protocol_trace_started");
    }

    internal static void recordProtocolEvent(string eventName, double? observedMilliseconds = null)
    {
        lock (protocolEventLock)
        {
            string path = protocolEventsPath
                ?? throw new InvalidOperationException("The client protocol trace was not initialized.");
            int sequence = ++messageSequence;
            string json = JsonSerializer.Serialize(new
            {
                sequence,
                @event = eventName,
                timestamp_utc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                elapsed_ms = Stopwatch.GetElapsedTime(protocolTraceStartTimestamp).TotalMilliseconds,
                observed_ms = observedMilliseconds,
            });
            File.AppendAllText(path, json + Environment.NewLine);
        }
    }

    /// <summary>Confirms the Server completes the transfer and the client receives the success response and both pushes.</summary>
    [Test]
    public void ValidMapEntersAndReceivesOwnUnit()
    {
        Session gateSession = this.login();
        resetMessages();

        C2G_EnterMap request = new() { MapId = this.validMapId };
        ETCancellationToken cancellation = new();
        recordProtocolEvent("enter_map_request_started");
        ETTask<IResponse> call = gateSession.Call(request, cancellation);
        call.GetAwaiter().OnCompleted(recordResponseCompletion);
        this.pumpUntil(
            () => call.IsCompleted
                && ChangeMap is not null
                && CreateMyUnit is not null,
            "The valid map request did not return its response and both map notifications.");
        IResponse rawResponse = call.GetAwaiter().GetResult();
        Assert.That(rawResponse, Is.TypeOf<G2C_EnterMap>());
        G2C_EnterMap response = (G2C_EnterMap)rawResponse;
        M2C_ChangeMap changeMap = ChangeMap!;
        M2C_CreateMyUnit createMyUnit = CreateMyUnit!;

        Assert.That(response.RpcId, Is.EqualTo(request.RpcId));
        Assert.That(response.Error, Is.EqualTo(ErrorCode.ERR_Success));
        Assert.That(changeMap.IsLogin, Is.True);
        Assert.That(changeMap.LevelId, Is.EqualTo(request.MapId));
        Assert.That(changeMap.LevelConfigId, Is.EqualTo(this.getDefaultLevelConfigId(request.MapId)));
        Assert.That(createMyUnit.ActorId, Is.EqualTo(changeMap.ActorId));
        Assert.That(createMyUnit.Unit, Is.Not.Null);
        Assert.That(createMyUnit.Unit.UnitId, Is.Not.Zero);
        Assert.That(new IdStruct(createMyUnit.Unit.UnitId).Process, Is.EqualTo((short)this.serverProcessId),
            "The map unit must carry the configured Server process identity.");
        this.assertServerTransferBeforeGateCompletion(createMyUnit.Unit.UnitId, request.MapId);
    }

    /// <summary>Confirms the Realm Root's 1 second Timer closes the login session after its response.</summary>
    [Test]
    public void RealmLoginTimerClosesRealmSessionAfterReady()
    {
        string account = $"server-e2e-timer-{Guid.NewGuid():N}";
        Session realmSession = this.connectRealmSession();
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            R2C_Login response = this.call<R2C_Login>(
                realmSession,
                new C2R_Login { Account = account, Password = "synthetic-password" },
                "The production Realm login did not complete for the Timer case.");
            Assert.That(response.Error, Is.EqualTo(ErrorCode.ERR_Success));
            Assert.That(response.GateAddress, Is.Not.Null.And.Not.Empty);
            Assert.That(realmSession.IsDisposed, Is.False,
                "The client must remain responsible for disposing; only the Server Realm Timer should close this session.");
            recordProtocolEvent("realm_login_timer_wait_started");
            this.pumpUntil(
                () => realmSession.IsDisposed,
                "The Server Realm Root Timer did not close the login session.",
                REALM_LOGIN_TIMER_TIMEOUT_SECONDS);
            long elapsedMilliseconds = elapsed.ElapsedMilliseconds;
            recordProtocolEvent("realm_login_timer_session_disposed");
            recordProtocolEvent("realm_login_timer_elapsed", elapsedMilliseconds);
            Assert.That(elapsedMilliseconds,
                Is.InRange(REALM_LOGIN_TIMER_MINIMUM_MILLISECONDS, REALM_LOGIN_TIMER_MAXIMUM_MILLISECONDS),
                "The login session close must be delayed by the Realm Root's 1 second Timer, not immediate or late.");
        }
        finally
        {
            if (!realmSession.IsDisposed)
            {
                realmSession.Dispose();
            }
        }
    }

    private void assertServerTransferBeforeGateCompletion(long unitId, int mapId)
    {
        string mapCompleted = FormattableString.Invariant($"单位 {unitId} 进入地图{mapId}!");
        string gateCompleted = FormattableString.Invariant($"玩家 {unitId} 进入地图{mapId}!");

        // The Gate marker follows the awaited Map RPC; the session handler sends the response after Gate returns.
        int gateIndex = -1;
        this.pumpUntil(() => (gateIndex = this.findMapEntryLogIndex(gateCompleted)) >= 0,
            "The Server did not log Gate completion for this map entry. See server.log.");
        Assert.That(this.findMapEntryLogIndex(mapCompleted),
            Is.GreaterThanOrEqualTo(0).And.LessThan(gateIndex),
            "The Server must log completion of this unit's Map transfer before Gate completion. See server.log.");
    }

    private int findMapEntryLogIndex(string message)
    {
        lock (this.serverLogLock)
        {
            for (int index = 0; index < this.mapEntryLog.Count; ++index)
            {
                if (this.mapEntryLog[index].EndsWith(message, StringComparison.Ordinal))
                {
                    return index;
                }
            }
            return -1;
        }
    }

    private int getDefaultLevelConfigId(int mapId)
    {
        string path = Path.Combine(this.server!.StartInfo.WorkingDirectory,
            "..", "ServerRes", "Configs", "tblevelconfig.json");
        using JsonDocument levels = JsonDocument.Parse(File.ReadAllText(path));
        // The Server uses the first configured level for that map scene.
        return levels.RootElement.EnumerateArray()
            .First(level => level.GetProperty("sceneId").GetInt32() == mapId)
            .GetProperty("id").GetInt32();
    }

    /// <summary>Confirms an unknown map is rejected without transition or own-unit messages.</summary>
    [Test]
    public void InvalidMapIsRejected()
    {
        Session gateSession = this.login();
        resetMessages();

        C2G_EnterMap request = new() { MapId = INVALID_MAP_ID };
        ETCancellationToken cancellation = new();
        ETTask<IResponse> call = gateSession.Call(request, cancellation);
        this.pumpUntil(() => call.IsCompleted, "The invalid map request did not return a response.");
        IResponse rawResponse = call.GetAwaiter().GetResult();
        Assert.That(rawResponse, Is.TypeOf<G2C_EnterMap>());
        G2C_EnterMap response = (G2C_EnterMap)rawResponse;

        Assert.That(response.RpcId, Is.EqualTo(request.RpcId));
        Assert.That(response.Error, Is.EqualTo(ErrorCode.ERR_NOT_FOUND_MAP));
        Assert.That(response.UnitId, Is.Zero);
        Assert.That(ChangeMap, Is.Null);
        Assert.That(CreateMyUnit, Is.Null);
    }

    private void initializeClientRuntime()
    {
        this.world = World.Instance;
        this.world.AddSingleton(new Options { Process = this.serverProcessId, AppName = "ServerE2ETest" });
        TypeManager typeManager = this.world.AddSingleton<TypeManager, List<Assembly>>(new List<Assembly>
        {
            typeof(Entity).Assembly,
            typeof(GameplayWorld).Assembly,
            typeof(ServerE2ETests).Assembly,
        });
        this.world.AddSingleton<EntitySystemManager>();
        this.world.AddSingleton<EventSystem>();
        MemoryPackSerializerRegister.Init();
        this.world.AddSingleton<MessageOpcodeManager>();
        this.world.AddSingleton<LogMsg>();
        this.world.AddSingleton<GameNetworkManager>();
        this.world.AddSingleton<MessageDispatcher>();
        this.world.AddSingleton<SessionMessageDispatcher>();
    }

    private Session connectRealmSession()
    {
        string realmIp = Environment.GetEnvironmentVariable("BLISS_SERVER_E2E_REALM_IP")
            ?? throw new InvalidOperationException("The runner did not provide the configured Realm IP.");
        string realmPort = Environment.GetEnvironmentVariable("BLISS_SERVER_E2E_REALM_PORT")
            ?? throw new InvalidOperationException("The runner did not provide the configured Realm port.");
        Session realmSession = this.networkComponent!.CreateConnection(
            NetworkHelper.ToIPEndPoint(realmIp, int.Parse(realmPort, CultureInfo.InvariantCulture)));
        realmSession.FailPendingCallsOnDestroy = true;
        return realmSession;
    }

    private Session login()
    {
        string account = $"server-e2e-{Guid.NewGuid():N}";
        Session realmSession = this.connectRealmSession();
        R2C_Login realmResponse = this.call<R2C_Login>(
            realmSession,
            new C2R_Login { Account = account, Password = "synthetic-password" },
            "The production Realm login did not complete.");
        realmSession.Dispose();

        Assert.That(realmResponse.Error, Is.EqualTo(ErrorCode.ERR_Success));
        Assert.That(realmResponse.GateAddress, Is.Not.Null.And.Not.Empty);
        Session gateSession = this.networkComponent.CreateConnection(
            NetworkHelper.ToIPEndPoint(realmResponse.GateAddress));
        gateSession.FailPendingCallsOnDestroy = true;
        G2C_Login gateResponse = this.call<G2C_Login>(
            gateSession,
            new C2G_Login { GateToken = realmResponse.GateToken },
            "The production Gate login did not complete.");
        Assert.That(gateResponse.Error, Is.EqualTo(ErrorCode.ERR_Success));
        gateSession.FailPendingCallsOnDestroy = false;
        return gateSession;
    }

    private TResponse call<TResponse>(Session session, IRequest request, string failureMessage)
        where TResponse : class, IResponse
    {
        ETCancellationToken cancellation = new();
        ETTask<IResponse> call = session.Call(request, cancellation);
        try
        {
            this.pumpUntil(() => call.IsCompleted, failureMessage);
            return call.GetAwaiter().GetResult() as TResponse
                ?? throw new InvalidOperationException(
                    $"The response to {request.GetType().Name} was not {typeof(TResponse).Name}.");
        }
        catch
        {
            cancellation.Cancel();
            if (!session.IsDisposed)
            {
                session.Dispose();
            }
            throw;
        }
    }

    private void pumpUntil(Func<bool> completed, string failureMessage,
        int timeoutSeconds = PROTOCOL_TIMEOUT_SECONDS)
    {
        Stopwatch deadline = Stopwatch.StartNew();
        while (!completed())
        {
            if (this.server is { HasExited: true } process)
            {
                Assert.Fail($"Server exited during protocol work with code {process.ExitCode}.");
            }
            this.clientRoot!.EntitySystem.EarlyUpdate();
            this.clientRoot.EntitySystem.Update();
            this.clientRoot.EntitySystem.LateUpdate();
            if (deadline.Elapsed >= TimeSpan.FromSeconds(timeoutSeconds))
            {
                Assert.Fail($"{failureMessage} Timed out after {timeoutSeconds} seconds.");
            }
            Thread.Yield();
        }
        this.clientRoot!.EntitySystem.EarlyUpdate();
        this.clientRoot.EntitySystem.Update();
        this.clientRoot.EntitySystem.LateUpdate();
    }

    private async Task captureOutput(StreamReader reader)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            lock (this.serverLogLock)
            {
                this.serverLog!.WriteLine(line);
                if (line.Contains(MAP_TRANSFER_LOG_SOURCE, StringComparison.Ordinal)
                    || line.Contains(GATE_MAP_ENTRY_LOG_SOURCE, StringComparison.Ordinal))
                {
                    this.mapEntryLog.Add(line);
                }
            }
            if (line.Contains("Server Init Success", StringComparison.Ordinal))
            {
                this.serverReady.TrySetResult();
            }
        }
    }

    private static int readIntEnvironment(string name, int fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value))
        {
            return fallback;
        }
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
        {
            throw new InvalidOperationException($"{name} must be a positive integer; got {value}.");
        }
        return parsed;
    }

    private static void resetMessages()
    {
        ChangeMap = null;
        CreateMyUnit = null;
    }

    private static void recordResponseCompletion() =>
        recordProtocolEvent("enter_map_response_completed");
}

// Network threads call Log.Error; without a logger a handled transport error can crash the test host.
internal sealed class ServerE2ELogger : ILogger
{
    /// <inheritdoc />
    public void Trace(string message) { }
    /// <inheritdoc />
    public void Warning(string message) => Console.Error.WriteLine(message);
    /// <inheritdoc />
    public void Info(string message) { }
    /// <inheritdoc />
    public void Debug(string message) { }
    /// <inheritdoc />
    public void Error(string message) => Console.Error.WriteLine(message);
    /// <inheritdoc />
    public void Error(Exception exception) => Console.Error.WriteLine(exception);
    /// <inheritdoc />
    public void Trace(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
    /// <inheritdoc />
    public void Warning(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) =>
        this.Warning(message.ToStringAndClear());
    /// <inheritdoc />
    public void Info(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
    /// <inheritdoc />
    public void Debug(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
    /// <inheritdoc />
    public void Error(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) =>
        this.Error(message.ToStringAndClear());
}

/// <summary>Captures the production map-transition notification for protocol assertions.</summary>
[MessageHandler(ELogicSceneType.Client)]
public sealed class ServerE2EChangeMapHandler : MessageHandler<LogicScene, M2C_ChangeMap>
{
    protected override async ETTask Run(LogicScene clientScene, M2C_ChangeMap message)
    {
        ServerE2ETests.recordProtocolEvent("change_map_received");
        ServerE2ETests.ChangeMap = message;
        await ETTask.CompletedTask;
    }
}

/// <summary>Captures the production own-unit notification for protocol assertions.</summary>
[MessageHandler(ELogicSceneType.Client)]
public sealed class ServerE2ECreateMyUnitHandler : MessageHandler<LogicScene, M2C_CreateMyUnit>
{
    protected override async ETTask Run(LogicScene clientScene, M2C_CreateMyUnit message)
    {
        ServerE2ETests.recordProtocolEvent("create_my_unit_received");
        ServerE2ETests.CreateMyUnit = message;
        await ETTask.CompletedTask;
    }
}
