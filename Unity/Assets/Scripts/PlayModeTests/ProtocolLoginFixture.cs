using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using Bliss;
using Bliss.Core;
using Bliss.Core.EventSystem;
using Bliss.Core.Network;
using Bliss.Timer;
using ET;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

internal static class ProtocolLoginFixture
{
    internal const int REALM_PORT = 30300;
    private const long GATE_TOKEN = 112233;
    private const long PLAYER_ID = 12345;
    private const string ACCOUNT = "protocol-test";
    private const string PASSWORD = "test-password";
    private const float TIMEOUT_SECONDS = 15f;
    private const float MAP_OPERATION_DEADLINE_SECONDS = 60f;
    private const float MAP_OPERATION_TIMEOUT_TOLERANCE_SECONDS = 3f;
    private const float MAP_OPERATION_OBSERVATION_SECONDS = 66f;
    private const float MAP_CANCEL_OBSERVATION_SECONDS = 2f;
    private const float MAP_NO_RETRY_OBSERVATION_SECONDS = 2.5f;
    private const float MAP_BACKOFF_CANCEL_OBSERVATION_SECONDS = 0.05f;
    private const float MAP_SCENE_CANCEL_OBSERVATION_SECONDS = 0.1f;
    private const float NO_STAGE_OBSERVATION_SECONDS = 0f;
    private const int MAP_ENTER_TEST_MAP_ID = 5;
    private const int FIRST_MAP_ENTER_REQUEST = 1;
    private const int SECOND_MAP_ENTER_REQUEST = 2;
    private static LogicScene clientScene;
    private static int loginEvents;
    private static RunResources activeRun;

    private enum EMapEnterTestMode
    {
        None,
        CancelRpc,
        TimeoutRpc,
        CancelBackoff,
        TimeoutBackoff,
        CancelSceneWait,
        TimeoutSceneWait,
        TimeoutRetryRpc,
        CancelRetryRpc,
        CancelThenSubsequentSuccess,
        TimeoutThenSubsequentSuccess,
    }

    internal static IEnumerator RunRejectedLogin()
    {
        return RunLogin(true);
    }

    internal static IEnumerator RunSuccessfulLogin()
    {
        return RunLogin(false);
    }

    internal static IEnumerator RunOneWayRejection()
    {
        return RunLogin(false, true);
    }

    internal static IEnumerator runCancelMapSceneWait()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.CancelSceneWait);
    }

    internal static IEnumerator runCancelMapRpc()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.CancelRpc);
    }

    internal static IEnumerator runTimeoutMapRpc()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.TimeoutRpc);
    }

    internal static IEnumerator runCancelMapBackoff()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.CancelBackoff);
    }

    internal static IEnumerator runTimeoutMapBackoff()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.TimeoutBackoff);
    }

    internal static IEnumerator runTimeoutMapSceneWait()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.TimeoutSceneWait);
    }

    internal static IEnumerator runTimeoutRetryMapRpc()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.TimeoutRetryRpc);
    }

    internal static IEnumerator runCancelRetryMapRpc()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.CancelRetryRpc);
    }

    internal static IEnumerator runMapAfterCancellation()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.CancelThenSubsequentSuccess);
    }

    internal static IEnumerator runMapAfterTimeout()
    {
        return RunLogin(false, mapEnterMode: EMapEnterTestMode.TimeoutThenSubsequentSuccess);
    }

    internal static IEnumerator RunRealmNotReadyLogin()
    {
        return RunLogin(false, rejectRealmOnce: true);
    }

    internal static IEnumerator RunGateNotReadyLogin()
    {
        return RunLogin(false, rejectGateOnce: true);
    }

    internal static IEnumerator RunUnansweredRealmLogin()
    {
        return RunLogin(false, holdRealm: true);
    }

    internal static IEnumerator RunCanceledRealmLogin()
    {
        return RunLogin(false, holdRealm: true, cancelRealm: true);
    }

    internal static IEnumerator RunBackoffLogin()
    {
        return RunLogin(false, unreadyRealmAttempts: 5);
    }

    internal static IEnumerator RunUiCanceledLogin()
    {
        return RunLogin(false, holdRealm: true, cancelViaUi: true);
    }

    internal static IEnumerator RunRejectedRealmLogin()
    {
        return RunLogin(false, rejectRealm: true);
    }

    internal static IEnumerator RunCanceledBackoffLogin()
    {
        return RunLogin(false, rejectRealmOnce: true, cancelBackoff: true);
    }

    internal static IEnumerator RunCanceledGateLogin()
    {
        return RunLogin(false, holdGate: true, cancelGate: true);
    }

    internal static IEnumerator RunUnreadyTimeoutLogin()
    {
        return RunLogin(false, unreadyRealmAttempts: int.MaxValue);
    }

    internal static IEnumerator RunUnansweredGateLogin()
    {
        return RunLogin(false, holdGate: true);
    }

    internal static IEnumerator RunUiCanceledBackoffLogin()
    {
        return RunLogin(false, rejectRealmOnce: true, cancelViaUi: true);
    }

    internal static IEnumerator RunAlreadyCanceledLogin()
    {
        return RunLogin(false, alreadyCanceled: true);
    }

    internal static IEnumerator RunDisconnectedRealmLogin()
    {
        return RunLogin(false, disconnectRealm: true);
    }

    internal static IEnumerator RunClockJumpLogin()
    {
        return RunLogin(false, holdRealm: true, clockJump: true);
    }

    internal static IEnumerator RunConcurrentLogin()
    {
        return RunLogin(false, concurrentLogin: true);
    }

    internal static IEnumerator RunLoginAfterCancellation()
    {
        return RunLogin(false, holdRealm: true, cancelRealm: true, restartAfterCancellation: true);
    }

    internal static IEnumerator RunClockJumpBackoffLogin()
    {
        return RunLogin(false, rejectRealmOnce: true, clockJumpBackoff: true);
    }

    internal static IEnumerator RunSceneDestroyedDuringBackoff()
    {
        return RunLogin(false, rejectRealmOnce: true, destroyScene: true);
    }

    internal static IEnumerator RunSceneDestroyedDuringRealm()
    {
        return RunLogin(false, holdRealm: true, destroyScene: true);
    }

    internal static IEnumerator RunSceneDestroyedDuringGate()
    {
        return RunLogin(false, holdGate: true, destroyScene: true);
    }

    internal static IEnumerator RunSceneDestroyedWithCallerToken()
    {
        return RunLogin(false, holdRealm: true, destroyScene: true, sceneHasCallerToken: true);
    }

    internal static IEnumerator RunNetworkDestroyedDuringBackoff()
    {
        return RunLogin(false, rejectRealmOnce: true, destroyNetworkDuringBackoff: true);
    }

    internal static IEnumerator RunDisconnectAtDeadline()
    {
        return RunLogin(false, holdRealm: true, disconnectAtDeadline: true);
    }

    internal static IEnumerator RunReentrantNetworkTeardown()
    {
        return RunLogin(false, holdRealm: true, destroyNetwork: true);
    }

    internal static IEnumerator RunNetworkTeardownWithFailingCallback()
    {
        return RunLogin(false, holdRealm: true, destroyNetwork: true, throwContinuation: true);
    }

    private static IEnumerator RunLogin(bool rejectGate, bool rejectOneWay = false,
        bool rejectRealmOnce = false, bool rejectGateOnce = false, bool holdRealm = false, bool cancelRealm = false,
        int unreadyRealmAttempts = 0, bool cancelViaUi = false, bool rejectRealm = false,
        bool cancelBackoff = false, bool holdGate = false, bool cancelGate = false, bool alreadyCanceled = false,
        bool disconnectRealm = false, bool clockJump = false, bool concurrentLogin = false,
        bool clockJumpBackoff = false, bool destroyScene = false, bool destroyNetwork = false,
        bool throwContinuation = false, bool disconnectAtDeadline = false, bool sceneHasCallerToken = false,
        bool destroyNetworkDuringBackoff = false, bool restartAfterCancellation = false,
        EMapEnterTestMode mapEnterMode = EMapEnterTestMode.None)
    {
        FieldInfo worldField = typeof(World).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("World instance field was not found.");
        if (worldField.GetValue(null) != null || UnityEngine.Object.FindObjectsByType<Init>(FindObjectsSortMode.None).Length != 0)
        {
            throw new InvalidOperationException("An active World or production Init already exists; the test cannot take ownership.");
        }

        RunResources resources = new RunResources();
        activeRun = resources;
        UdpNetDriver realm;
        UdpNetDriver gate;
        World world;
        ETCancellationToken cancellation = resources.cancellation;
        ETTask login = null;
        ETTask secondLogin = null;
        ETTask<IResponse> extraCall = null;
        Thread networkThread = null;
        Session session = null;
        Application.LogCallback notificationObserver = null;
        string notificationLog = null;
        long originalServerOffset = 0;
        bool changedServerOffset = false;
        bool networkDestroyedDuringBackoff = false;
        try
        {
            resources.cleanupObject = new GameObject("ProtocolPlayModeCleanup");
            resources.cleanupObject.AddComponent<ProtocolFixtureCleanup>().resources = resources;
            Log.Logger = new UnityLogger();
            realm = new UdpNetDriver();
            resources.realm = realm;
            realm.InitServer(new IPEndPoint(IPAddress.Loopback, REALM_PORT));
            int gatePort;
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                gatePort = ((IPEndPoint)socket.LocalEndPoint).Port;
            }
            gate = new UdpNetDriver();
            resources.gate = gate;
            gate.InitServer(new IPEndPoint(IPAddress.Loopback, gatePort));

            bool realmReceived = false;
            bool gateReceived = false;
            int realmRequests = 0;
            List<float> realmRequestTimes = new List<float>();
            int gateRequests = 0;
            int mapEnterRequests = 0;
            uint disconnectRealmId = 0;
            long lastRealmToken = 0;
            HashSet<long> issuedTokens = new HashSet<long>();
            int oneWayCount = 0;
            UdpNetDriver realmDriver = realm;
            UdpNetDriver gateDriver = gate;
            // The callbacks are owned by these drivers and capture only this test run's state.
            realm.OnConnectionReceive += (connectionId, buffer) =>
            {
                try
                {
                    var (_, message) = MessageSerializer.NetStreamToMessage(buffer);
                    C2R_Login request = message as C2R_Login
                        ?? throw new InvalidOperationException($"Unexpected Realm message: {message.GetType()}");
                    Assert.That(request.Account, Is.EqualTo(ACCOUNT));
                    Assert.That(request.Password, Is.EqualTo(PASSWORD));
                    realmReceived = true;
                    realmRequests++;
                    realmRequestTimes.Add(Time.realtimeSinceStartup);
                    if (disconnectRealm)
                    {
                        disconnectRealmId = connectionId;
                        return;
                    }
                    if (holdRealm)
                    {
                        return;
                    }
                    lastRealmToken = GATE_TOKEN + realmRequests - 1;
                    issuedTokens.Add(lastRealmToken);
                    realmDriver.Send(connectionId, MessageSerializer.MessageToNetStream(realmDriver, new R2C_Login
                    {
                        RpcId = request.RpcId,
                        Error = rejectRealm ? ErrorCode.ERR_CONNECT_GATE_KEY_ERROR
                            : (rejectRealmOnce && realmRequests == 1) || realmRequests <= unreadyRealmAttempts
                                ? ErrorCode.ERR_ROOT_NOT_READY : ErrorCode.ERR_Success,
                        GateToken = lastRealmToken,
                        GateAddress = $"127.0.0.1:{gatePort}",
                    }), true);
                }
                finally
                {
                    buffer.Dispose();
                }
            };
            gate.OnConnectionReceive += (connectionId, buffer) =>
            {
                try
                {
                    var (_, message) = MessageSerializer.NetStreamToMessage(buffer);
                    if (message is C2G_EnterMap enterMapRequest)
                    {
                        mapEnterRequests++;
                        if (mapEnterMode == EMapEnterTestMode.TimeoutRpc ||
                            mapEnterMode == EMapEnterTestMode.CancelRpc ||
                            (mapEnterMode == EMapEnterTestMode.TimeoutThenSubsequentSuccess &&
                             mapEnterRequests == FIRST_MAP_ENTER_REQUEST))
                        {
                            return;
                        }
                        if (mapEnterMode == EMapEnterTestMode.CancelThenSubsequentSuccess &&
                            mapEnterRequests == FIRST_MAP_ENTER_REQUEST)
                        {
                            return;
                        }
                        if (mapEnterMode == EMapEnterTestMode.TimeoutBackoff ||
                            mapEnterMode == EMapEnterTestMode.CancelBackoff)
                        {
                            gateDriver.Send(connectionId, MessageSerializer.MessageToNetStream(gateDriver, new G2C_EnterMap
                            {
                                RpcId = enterMapRequest.RpcId,
                                Error = ErrorCode.ERR_ROOT_NOT_READY,
                            }), true);
                            return;
                        }
                        if (mapEnterMode == EMapEnterTestMode.TimeoutRetryRpc ||
                            mapEnterMode == EMapEnterTestMode.CancelRetryRpc)
                        {
                            if (mapEnterRequests == FIRST_MAP_ENTER_REQUEST)
                            {
                                gateDriver.Send(connectionId, MessageSerializer.MessageToNetStream(gateDriver, new G2C_EnterMap
                                {
                                    RpcId = enterMapRequest.RpcId,
                                    Error = ErrorCode.ERR_ROOT_NOT_READY,
                                }), true);
                            }
                            return;
                        }
                        gateDriver.Send(connectionId, MessageSerializer.MessageToNetStream(gateDriver, new G2C_EnterMap
                        {
                            RpcId = enterMapRequest.RpcId,
                            Error = ErrorCode.ERR_Success,
                        }), true);
                        return;
                    }
                    if (rejectOneWay && message is PingMessage)
                    {
                        oneWayCount++;
                        gateDriver.Send(connectionId, MessageSerializer.MessageToNetStream(gateDriver,
                            new S2C_RootNotReady
                            {
                                Error = ErrorCode.ERR_ROOT_NOT_READY,
                                RejectedOpcode = OuterMessageOpcode.PingMessage,
                            }), true);
                        return;
                    }
                    C2G_Login request = message as C2G_Login
                        ?? throw new InvalidOperationException($"Unexpected Gate message: {message.GetType()}");
                    Assert.That(issuedTokens.Contains(request.GateToken), Is.True);
                    if (!concurrentLogin)
                    {
                        Assert.That(request.GateToken, Is.EqualTo(lastRealmToken));
                    }
                    gateReceived = true;
                    gateRequests++;
                    if (holdGate)
                    {
                        return;
                    }
                    gateDriver.Send(connectionId, MessageSerializer.MessageToNetStream(gateDriver, new G2C_Login
                    {
                        RpcId = request.RpcId,
                        PlayerId = PLAYER_ID,
                        Error = rejectGate ? ErrorCode.ERR_CONNECT_GATE_KEY_ERROR
                            : rejectGateOnce && gateRequests == 1 ? ErrorCode.ERR_ROOT_NOT_READY : ErrorCode.ERR_Success,
                    }), true);
                }
                finally
                {
                    buffer.Dispose();
                }
            };

            world = World.Instance;
            resources.world = world;
            world.AddSingleton<RootManager>();
            world.AddSingleton(new Options { AppName = "ProtocolPlayModeTests" });
            TimeInfo.Instance.Init();
            TimeInfo.Instance.Update();
            TypeManager types = world.AddSingleton<TypeManager, List<Assembly>>(new List<Assembly>
            {
                typeof(Entity).Assembly,
                typeof(Player).Assembly,
                typeof(LoginHelper).Assembly,
                typeof(UILoginComponent).Assembly,
                typeof(UILoginComponentSystems).Assembly,
                typeof(ProtocolLoginFixture).Assembly,
            });
            types.GetTypes(typeof(EventAttribute)).RemoveWhere(type => type != typeof(ProtocolLoginEvent));
            types.GetTypes(typeof(InvokeAttribute)).RemoveWhere(type =>
                type != typeof(ProtocolRootInit) && type != typeof(InvokeHandler_OnReceiveMessage));
            world.AddSingleton<EntitySystemManager>();
            world.AddSingleton<Bliss.EventSystem>();
            MemoryPackSerializerRegister.Init();
            world.AddSingleton<MessageOpcodeManager>();
            world.AddSingleton<LogMsg>();
            world.AddSingleton<GameNetworkManager>();
            clientScene = null;
            loginEvents = 0;
            SynchronizationContext callerContext = SynchronizationContext.Current;
            int callerThreadId = Environment.CurrentManagedThreadId;
            SynchronizationContext completionContext = null;
            int completionThreadId = 0;
            ETTask<int> create = RootManager.Instance.Create(0, 1, ELogicSceneType.Client, "ProtocolTest");
            create.UnsafeOnCompleted(() =>
            {
                completionContext = SynchronizationContext.Current;
                completionThreadId = Environment.CurrentManagedThreadId;
            });
            float creationDeadline = Time.realtimeSinceStartup + TIMEOUT_SECONDS;
            while (!create.IsCompleted && Time.realtimeSinceStartup < creationDeadline)
            {
                world.EarlyUpdate();
                world.Update();
                world.LateUpdate();
                Assert.That(SynchronizationContext.Current, Is.SameAs(callerContext));
                yield return null;
            }
            Assert.That(create.IsCompleted, Is.True);
            create.GetResult();
            Assert.That(completionContext, Is.SameAs(callerContext));
            Assert.That(completionThreadId, Is.EqualTo(callerThreadId));
            Assert.That(clientScene, Is.Not.Null);
            clientScene.AddComponent<TimerComponent>();
            clientScene.AddComponent<ObjectWait>();
            NetworkComponent network = clientScene.AddComponent<NetworkComponent, NetworkClientParam>(new NetworkClientParam
            {
                AddressFamily = AddressFamily.InterNetwork,
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            networkThread = network.NetThread;
            resources.networkThread = networkThread;
            if (cancelViaUi)
            {
                GameObject uiObject = new GameObject("LoginUI");
                ReferenceCollector collector = uiObject.AddComponent<ReferenceCollector>();
                GameObject userObject = new GameObject("User");
                GameObject passwordObject = new GameObject("Password");
                GameObject buttonObject = new GameObject("Login");
                userObject.transform.SetParent(uiObject.transform);
                passwordObject.transform.SetParent(uiObject.transform);
                buttonObject.transform.SetParent(uiObject.transform);
                userObject.AddComponent<TMP_InputField>().text = ACCOUNT;
                passwordObject.AddComponent<TMP_InputField>().text = PASSWORD;
                Button button = buttonObject.AddComponent<Button>();
                collector.data.Add(new ReferenceCollectorData { key = "Input_User", gameObject = userObject });
                collector.data.Add(new ReferenceCollectorData { key = "Input_Pwd", gameObject = passwordObject });
                collector.data.Add(new ReferenceCollectorData { key = "Btn_Login", gameObject = buttonObject });
                collector.OnAfterDeserialize();
                UI ui = clientScene.AddChild<UI, UIAwakeInfo>(new UIAwakeInfo
                {
                    NodeName = "Login",
                    GameObject = uiObject,
                });
                ui.AddComponent<UILoginComponent>();
                button.onClick.Invoke();
                float uiDeadline = Time.realtimeSinceStartup + TIMEOUT_SECONDS;
                    while ((!realmReceived || (rejectRealmOnce && network.ChildCount != 0)) &&
                        Time.realtimeSinceStartup < uiDeadline)
                    {
                        realm.Update();
                        gate.Update();
                    world.EarlyUpdate();
                    world.Update();
                    world.LateUpdate();
                    yield return null;
                }
                Assert.That(realmReceived, Is.True);
                ui.Dispose();
                float afterCloseDeadline = Time.realtimeSinceStartup + 0.6f;
                while (Time.realtimeSinceStartup < afterCloseDeadline)
                {
                    realm.Update();
                    gate.Update();
                    world.EarlyUpdate();
                    world.Update();
                    world.LateUpdate();
                    yield return null;
                }
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(network.ChildCount, Is.Zero);
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Null);
                Assert.That(loginEvents, Is.Zero);
                yield break;
            }
            if (rejectGate || rejectRealm)
            {
                LogAssert.Expect(LogType.Error, new Regex("登录失败: " + ErrorCode.ERR_CONNECT_GATE_KEY_ERROR));
            }
            if (alreadyCanceled)
            {
                cancellation.Cancel();
            }
            login = LoginHelper.Login(clientScene, ACCOUNT, PASSWORD,
                destroyScene && !sceneHasCallerToken ? null : cancellation);
            resources.login = login;
            if (concurrentLogin)
            {
                secondLogin = LoginHelper.Login(clientScene, ACCOUNT, PASSWORD, cancellation);
                Assert.That(secondLogin.IsCompleted, Is.True, "Concurrent login should be rejected immediately.");
                InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => secondLogin.GetResult());
                Assert.That(exception.Message, Does.Contain("already in progress"));
                secondLogin = null;
            }
            float startTime = Time.realtimeSinceStartup;
            bool expectTimeout = (holdRealm && !cancelRealm && !clockJump) || (holdGate && !cancelGate) ||
                unreadyRealmAttempts == int.MaxValue;
            float deadline = startTime + (expectTimeout ? 66f : TIMEOUT_SECONDS);
            int maxSessions = network.ChildCount;
            while ((!login.IsCompleted || (secondLogin != null && !secondLogin.IsCompleted)) &&
                Time.realtimeSinceStartup < deadline)
            {
                realm.Update();
                if (disconnectRealmId != 0)
                {
                    realm.RemoveConnection(disconnectRealmId, ConnectionError.ERR_PEER_DISCONNECT);
                    disconnectRealmId = 0;
                }
                gate.Update();
                if (disconnectAtDeadline && realmReceived &&
                    clientScene.Children.Values.OfType<LoginDeadline>().Single().Elapsed.ElapsedMilliseconds >= 59900)
                {
                    LoginDeadline loginDeadline = clientScene.Children.Values.OfType<LoginDeadline>().Single();
                    while (loginDeadline.Elapsed.ElapsedMilliseconds < 60000)
                    {
                        Thread.Sleep(1);
                    }
                    network.Children.Values.OfType<Session>().Single().Dispose();
                    break;
                }
                world.EarlyUpdate();
                world.Update();
                world.LateUpdate();
                maxSessions = Math.Max(maxSessions, network.ChildCount);
                if ((clockJump && realmReceived ||
                     clockJumpBackoff && realmReceived && network.ChildCount == 0) && !changedServerOffset)
                {
                    PropertyInfo offset = typeof(TimeInfo).GetProperty(nameof(TimeInfo.ServerMinusClientTime));
                    originalServerOffset = (long)offset.GetValue(TimeInfo.Instance);
                    TimeInfo.Instance.ServerMinusClientTime = originalServerOffset + 120000;
                    changedServerOffset = true;
                }
                if ((cancelRealm && realmReceived) || (cancelGate && gateReceived) ||
                    (cancelBackoff && realmReceived && network.ChildCount == 0) ||
                    (clockJump && changedServerOffset && Time.realtimeSinceStartup - startTime >= 1f))
                {
                    cancellation.Cancel();
                }
                if (destroyScene && ((holdRealm && realmReceived) || (holdGate && gateReceived) ||
                    (!holdRealm && !holdGate && realmReceived && network.ChildCount == 0)))
                {
                    clientScene.Dispose();
                    break;
                }
                if (destroyNetworkDuringBackoff && !networkDestroyedDuringBackoff &&
                    realmReceived && network.ChildCount == 0)
                {
                    networkDestroyedDuringBackoff = true;
                    clientScene.RemoveComponent<NetworkComponent>();
                }
                if (destroyNetwork && realmRequests == 1)
                {
                    if (throwContinuation)
                    {
                        Session sharedSession = network.Children.Values.OfType<Session>().Single();
                        IRequest request = (IRequest)Activator.CreateInstance(typeof(C2R_Login));
                        extraCall = sharedSession.Call(request, null);
                        LogAssert.Expect(LogType.Error, new Regex("Login test continuation failed"));
                        login.OnCompleted(() => throw new InvalidOperationException("Login test continuation failed."));
                    }
                    else
                    {
                        Session secondSession = network.CreateConnection(new IPEndPoint(IPAddress.Loopback, REALM_PORT));
                        secondSession.FailPendingCallsOnDestroy = true;
                        IRequest request = (IRequest)Activator.CreateInstance(typeof(C2R_Login));
                        extraCall = secondSession.Call(request, null);
                        LoginDeadline otherChild = clientScene.AddChild<LoginDeadline>();
                        login.OnCompleted(() =>
                        {
                            network.RemoveChild(secondSession.Id);
                            Assert.Throws<InvalidOperationException>(() => otherChild.SetParent(network));
                            Assert.Throws<InvalidOperationException>(() => secondSession.SetParent(clientScene));
                        });
                    }
                    clientScene.RemoveComponent<NetworkComponent>();
                    break;
                }
                yield return null;
            }
            Assert.That(login.IsCompleted, Is.True, "Login did not finish before the deadline.");
            if (destroyNetwork)
            {
                Assert.Throws<RpcException>(() => login.GetResult());
                if (throwContinuation)
                {
                    Assert.That(extraCall.IsCompleted, Is.True);
                    Assert.Throws<RpcException>(() => extraCall.GetResult());
                }
                else
                {
                    Assert.That(extraCall.IsCompleted, Is.True);
                    Assert.Throws<RpcException>(() => extraCall.GetResult());
                }
                Assert.That(network.IsDisposed, Is.True);
                yield break;
            }
            if (destroyScene)
            {
                TaskAbortedException exception = Assert.Throws<TaskAbortedException>(() => login.GetResult());
                if (sceneHasCallerToken)
                {
                    Assert.That(cancellation.IsCancel(), Is.False);
                    Assert.That(exception.ETCancellationToken, Is.Not.SameAs(cancellation));
                    Assert.That(exception.ETCancellationToken.IsCancel(), Is.True);
                }
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(network.IsDisposed, Is.True);
                yield break;
            }
            if (destroyNetworkDuringBackoff)
            {
                Assert.That(networkDestroyedDuringBackoff, Is.True);
                Assert.Throws<RpcException>(() => login.GetResult());
                Assert.That(realmRequests, Is.EqualTo(1));
                yield break;
            }
            if (disconnectAtDeadline)
            {
                TaskTimeoutException exception = Assert.Throws<TaskTimeoutException>(() => login.GetResult());
                Assert.That(exception.InnerException, Is.TypeOf<RpcException>());
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(network.ChildCount, Is.Zero);
                yield break;
            }
            if (concurrentLogin)
            {
                login.GetResult();
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(gateRequests, Is.EqualTo(1));
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Not.Null);
                Assert.That(network.ChildCount, Is.EqualTo(1));
                Assert.That(loginEvents, Is.EqualTo(1));
                yield break;
            }
            if (disconnectRealm)
            {
                RpcException exception = Assert.Throws<RpcException>(() => login.GetResult());
                Assert.That(exception.ErrorCode, Is.EqualTo(ConnectionError.ERR_PEER_DISCONNECT));
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(gateRequests, Is.Zero);
                Assert.That(network.ChildCount, Is.Zero);
                yield break;
            }
            if (cancelRealm || cancelBackoff || cancelGate || alreadyCanceled || clockJump)
            {
                TaskAbortedException exception = Assert.Throws<TaskAbortedException>(() => login.GetResult());
                Assert.That(exception.ETCancellationToken, Is.SameAs(cancellation));
                Assert.That(realmRequests, Is.EqualTo(alreadyCanceled ? 0 : 1));
                Assert.That(gateRequests, Is.EqualTo(cancelGate ? 1 : 0));
                Assert.That(network.ChildCount, Is.Zero);
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Null);
                Assert.That(loginEvents, Is.Zero);
                if (restartAfterCancellation)
                {
                    ETCancellationToken nextCancellation = new ETCancellationToken();
                    ETTask nextLogin = LoginHelper.Login(clientScene, ACCOUNT, PASSWORD, nextCancellation);
                    Assert.That(nextLogin.IsCompleted, Is.False);
                    Assert.That(network.ChildCount, Is.EqualTo(1));
                    nextCancellation.Cancel();
                    Assert.That(nextLogin.IsCompleted, Is.True);
                    Assert.Throws<TaskAbortedException>(() => nextLogin.GetResult());
                    Assert.That(network.ChildCount, Is.Zero);
                }
                yield break;
            }
            if (expectTimeout)
            {
                Assert.Throws<TaskTimeoutException>(() => login.GetResult());
                Assert.That(Time.realtimeSinceStartup - startTime, Is.InRange(59f, 66f));
                Assert.That(realmRequests, unreadyRealmAttempts == int.MaxValue ? Is.GreaterThan(1) : Is.EqualTo(1));
                Assert.That(gateRequests, Is.EqualTo(holdGate ? 1 : 0));
                Assert.That(network.ChildCount, Is.Zero);
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Null);
                Assert.That(loginEvents, Is.Zero);
                yield break;
            }
            login.GetResult();
            Assert.That(maxSessions, Is.LessThanOrEqualTo(1), "Each attempt must release its temporary session.");
            Assert.That(realmReceived, Is.True);
            if (rejectRealm)
            {
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(gateRequests, Is.Zero);
                Assert.That(network.ChildCount, Is.Zero);
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Null);
                Assert.That(loginEvents, Is.Zero);
                yield break;
            }
            if (rejectRealmOnce)
            {
                Assert.That(realmRequests, Is.EqualTo(2));
            }
            if (clockJumpBackoff)
            {
                Assert.That(changedServerOffset, Is.True);
                Assert.That(realmRequestTimes[1] - realmRequestTimes[0], Is.GreaterThanOrEqualTo(0.12f));
            }
            if (rejectGateOnce)
            {
                Assert.That(realmRequests, Is.EqualTo(2));
                Assert.That(gateRequests, Is.EqualTo(2));
                Assert.That(network.ChildCount, Is.EqualTo(1));
            }
            if (unreadyRealmAttempts == 5)
            {
                Assert.That(realmRequests, Is.EqualTo(6));
                Assert.That(realmRequestTimes[1] - realmRequestTimes[0], Is.InRange(0.12f, 0.7f));
                Assert.That(realmRequestTimes[2] - realmRequestTimes[1], Is.InRange(0.25f, 1f));
                Assert.That(realmRequestTimes[3] - realmRequestTimes[2], Is.InRange(0.5f, 1.6f));
                Assert.That(realmRequestTimes[4] - realmRequestTimes[3], Is.InRange(1f, 2.6f));
                Assert.That(realmRequestTimes[5] - realmRequestTimes[4], Is.InRange(1f, 2.6f));
                Assert.That(network.ChildCount, Is.EqualTo(1));
            }
            Assert.That(gateReceived, Is.True);
            if (rejectGate)
            {
                Assert.That(realmRequests, Is.EqualTo(1));
                Assert.That(gateRequests, Is.EqualTo(1));
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Null);
                Assert.That(clientScene.Children.Values.OfType<Player>(), Is.Empty);
                Assert.That(network.ChildCount, Is.Zero);
                Assert.That(loginEvents, Is.Zero);
            }
            else
            {
                Assert.That(clientScene.GetComponent<ClientSessionComponent>(), Is.Not.Null);
                session = (Session)clientScene.GetComponent<ClientSessionComponent>().Session;
                Assert.That(session, Is.Not.Null, "The client session reference must be valid.");
                Assert.That(session.IsDisposed, Is.False, "The client session must still be live.");
                Assert.That(session.FailPendingCallsOnDestroy, Is.False,
                    "Established sessions retain their existing RPC lifecycle.");
                Assert.That(clientScene.Children.Values.OfType<Player>().Single().Account, Is.EqualTo(ACCOUNT));
                Assert.That(loginEvents, Is.EqualTo(1));
                if (mapEnterMode != EMapEnterTestMode.None)
                {
                    ETCancellationToken mapCancellation = new ETCancellationToken();
                    float mapStartTime = Time.realtimeSinceStartup;
                    ETTask<bool> mapEnter = MapHelper.EnterMap(clientScene, MAP_ENTER_TEST_MAP_ID, mapCancellation);
                    float mapDeadline = Time.realtimeSinceStartup +
                        (mapEnterMode == EMapEnterTestMode.TimeoutRpc ||
                         mapEnterMode == EMapEnterTestMode.TimeoutBackoff ||
                         mapEnterMode == EMapEnterTestMode.TimeoutSceneWait ||
                         mapEnterMode == EMapEnterTestMode.TimeoutRetryRpc ||
                         mapEnterMode == EMapEnterTestMode.TimeoutThenSubsequentSuccess
                            ? MAP_OPERATION_OBSERVATION_SECONDS : MAP_CANCEL_OBSERVATION_SECONDS);
                    float stageObservationDeadline = Time.realtimeSinceStartup +
                        (mapEnterMode == EMapEnterTestMode.CancelBackoff
                            ? MAP_BACKOFF_CANCEL_OBSERVATION_SECONDS :
                         mapEnterMode == EMapEnterTestMode.CancelSceneWait
                            ? MAP_SCENE_CANCEL_OBSERVATION_SECONDS :
                         mapEnterMode == EMapEnterTestMode.TimeoutSceneWait
                            ? MAP_SCENE_CANCEL_OBSERVATION_SECONDS : NO_STAGE_OBSERVATION_SECONDS);
                    bool sceneWaitObserved = false;

                    while (!mapEnter.IsCompleted && Time.realtimeSinceStartup < mapDeadline)
                    {
                        realm.Update();
                        gate.Update();
                        world.EarlyUpdate();
                        world.Update();
                        world.LateUpdate();
                        if ((mapEnterMode == EMapEnterTestMode.CancelRpc ||
                             mapEnterMode == EMapEnterTestMode.CancelThenSubsequentSuccess) &&
                            mapEnterRequests == FIRST_MAP_ENTER_REQUEST)
                        {
                            mapCancellation.Cancel();
                        }
                        if (mapEnterMode == EMapEnterTestMode.CancelBackoff &&
                            mapEnterRequests >= FIRST_MAP_ENTER_REQUEST &&
                            Time.realtimeSinceStartup >= stageObservationDeadline)
                        {
                            mapCancellation.Cancel();
                        }
                        if (mapEnterMode == EMapEnterTestMode.CancelSceneWait &&
                            mapEnterRequests == FIRST_MAP_ENTER_REQUEST &&
                            Time.realtimeSinceStartup >= stageObservationDeadline)
                        {
                            world.EarlyUpdate();
                            world.Update();
                            world.LateUpdate();
                            Assert.That(mapEnter.IsCompleted, Is.False);
                            mapCancellation.Cancel();
                        }
                        if (mapEnterMode == EMapEnterTestMode.CancelRetryRpc &&
                            mapEnterRequests == SECOND_MAP_ENTER_REQUEST)
                        {
                            mapCancellation.Cancel();
                        }
                        if (mapEnterMode == EMapEnterTestMode.TimeoutSceneWait &&
                            mapEnterRequests == FIRST_MAP_ENTER_REQUEST &&
                            Time.realtimeSinceStartup >= stageObservationDeadline &&
                            !sceneWaitObserved)
                        {
                            sceneWaitObserved = true;
                            Assert.That(mapEnter.IsCompleted, Is.False);
                        }
                        yield return null;
                    }

                    if (mapEnterMode == EMapEnterTestMode.CancelRpc ||
                        mapEnterMode == EMapEnterTestMode.CancelBackoff ||
                        mapEnterMode == EMapEnterTestMode.CancelSceneWait ||
                        mapEnterMode == EMapEnterTestMode.CancelRetryRpc ||
                        mapEnterMode == EMapEnterTestMode.CancelThenSubsequentSuccess)
                    {
                        Assert.That(mapEnter.IsCompleted, Is.True);
                        Assert.Throws<TaskAbortedException>(() => mapEnter.GetResult());
                    }
                    else
                    {
                        Assert.Throws<TaskTimeoutException>(() => mapEnter.GetResult());
                        float mapElapsed = Time.realtimeSinceStartup - mapStartTime;
                        Assert.That(mapElapsed, Is.InRange(
                                MAP_OPERATION_DEADLINE_SECONDS - MAP_OPERATION_TIMEOUT_TOLERANCE_SECONDS,
                                MAP_OPERATION_DEADLINE_SECONDS + MAP_OPERATION_TIMEOUT_TOLERANCE_SECONDS),
                            $"Map operation timed out after {mapElapsed:F2}s; expected the 60-second budget within " +
                            $"{MAP_OPERATION_TIMEOUT_TOLERANCE_SECONDS:F0}s of frame-scheduling tolerance.");
                    }
                    if (mapEnterMode == EMapEnterTestMode.CancelRpc ||
                        mapEnterMode == EMapEnterTestMode.TimeoutRpc ||
                        mapEnterMode == EMapEnterTestMode.CancelSceneWait ||
                        mapEnterMode == EMapEnterTestMode.TimeoutSceneWait ||
                        mapEnterMode == EMapEnterTestMode.TimeoutThenSubsequentSuccess)
                    {
                        Assert.That(mapEnterRequests, Is.EqualTo(FIRST_MAP_ENTER_REQUEST));
                    }
                    if (mapEnterMode == EMapEnterTestMode.TimeoutRetryRpc ||
                        mapEnterMode == EMapEnterTestMode.CancelRetryRpc)
                    {
                        Assert.That(mapEnterRequests, Is.EqualTo(SECOND_MAP_ENTER_REQUEST));
                    }
                    if (mapEnterMode == EMapEnterTestMode.CancelBackoff)
                    {
                        Assert.That(mapEnterRequests, Is.EqualTo(FIRST_MAP_ENTER_REQUEST));
                    }
                    if (mapEnterMode == EMapEnterTestMode.CancelRpc ||
                        mapEnterMode == EMapEnterTestMode.CancelBackoff ||
                        mapEnterMode == EMapEnterTestMode.CancelSceneWait ||
                        mapEnterMode == EMapEnterTestMode.CancelRetryRpc ||
                        mapEnterMode == EMapEnterTestMode.TimeoutRpc ||
                        mapEnterMode == EMapEnterTestMode.TimeoutSceneWait ||
                        mapEnterMode == EMapEnterTestMode.TimeoutRetryRpc ||
                        mapEnterMode == EMapEnterTestMode.TimeoutThenSubsequentSuccess)
                    {
                        int requestsAtCompletion = mapEnterRequests;
                        float noRetryDeadline = Time.realtimeSinceStartup +
                            MAP_NO_RETRY_OBSERVATION_SECONDS;
                        while (Time.realtimeSinceStartup < noRetryDeadline)
                        {
                            realm.Update();
                            gate.Update();
                            world.EarlyUpdate();
                            world.Update();
                            world.LateUpdate();
                            yield return null;
                        }
                        Assert.That(mapEnterRequests, Is.EqualTo(requestsAtCompletion));
                    }
                    if (mapEnterMode == EMapEnterTestMode.TimeoutBackoff)
                    {
                        Assert.That(mapEnterRequests, Is.GreaterThan(FIRST_MAP_ENTER_REQUEST));
                        int requestsAtCompletion = mapEnterRequests;
                        float noRetryDeadline = Time.realtimeSinceStartup +
                            MAP_NO_RETRY_OBSERVATION_SECONDS;
                        while (Time.realtimeSinceStartup < noRetryDeadline)
                        {
                            realm.Update();
                            gate.Update();
                            world.EarlyUpdate();
                            world.Update();
                            world.LateUpdate();
                            yield return null;
                        }
                        Assert.That(mapEnterRequests, Is.EqualTo(requestsAtCompletion));
                    }
                    if (mapEnterMode == EMapEnterTestMode.TimeoutSceneWait)
                    {
                        Assert.That(sceneWaitObserved, Is.True);
                    }

                    Assert.That(session.IsDisposed, Is.False);
                    Session retainedSession = (Session)clientScene.GetComponent<ClientSessionComponent>()?.Session;
                    Assert.That(retainedSession, Is.SameAs(session));

                    if (mapEnterMode == EMapEnterTestMode.CancelThenSubsequentSuccess ||
                        mapEnterMode == EMapEnterTestMode.TimeoutThenSubsequentSuccess)
                    {
                        if (mapEnterMode == EMapEnterTestMode.CancelThenSubsequentSuccess)
                        {
                            int requestsBeforeSubsequent = mapEnterRequests;
                            float noRetryDeadline = Time.realtimeSinceStartup +
                                MAP_NO_RETRY_OBSERVATION_SECONDS;
                            while (Time.realtimeSinceStartup < noRetryDeadline)
                            {
                                realm.Update();
                                gate.Update();
                                world.EarlyUpdate();
                                world.Update();
                                world.LateUpdate();
                                yield return null;
                            }
                            Assert.That(mapEnterRequests, Is.EqualTo(requestsBeforeSubsequent));
                        }
                        ETCancellationToken nextCancellation = new ETCancellationToken();
                        ETTask<bool> nextEnter = MapHelper.EnterMap(
                            clientScene, MAP_ENTER_TEST_MAP_ID, nextCancellation);
                        float nextDeadline = Time.realtimeSinceStartup +
                            MAP_CANCEL_OBSERVATION_SECONDS;
                        while (!nextEnter.IsCompleted && Time.realtimeSinceStartup < nextDeadline)
                        {
                            realm.Update();
                            gate.Update();
                            world.EarlyUpdate();
                            world.Update();
                            world.LateUpdate();
                            if (mapEnterRequests >= SECOND_MAP_ENTER_REQUEST)
                            {
                                clientScene.GetComponent<ObjectWait>()?.Notify(
                                    new Wait_FinishChangeLevelScene());
                            }
                            yield return null;
                        }
                        Assert.That(nextEnter.IsCompleted, Is.True);
                        Assert.That(nextEnter.GetResult(), Is.True);
                        Assert.That(session.IsDisposed, Is.False);
                    }
                    yield break;
                }
                if (rejectOneWay)
                {
                    notificationObserver = (condition, _, type) =>
                    {
                        if (type == LogType.Warning && condition.Contains("RootNotReady"))
                        {
                            notificationLog = condition;
                        }
                    };
                    Application.logMessageReceived += notificationObserver;
                    resources.notificationObserver = notificationObserver;
                    session.Send(new PingMessage());
                    deadline = Time.realtimeSinceStartup + 1f;
                    while (Time.realtimeSinceStartup < deadline)
                    {
                        realm.Update();
                        gate.Update();
                        world.EarlyUpdate();
                        world.Update();
                        world.LateUpdate();
                        yield return null;
                    }
                    Assert.That(notificationLog, Does.Contain(ErrorCode.ERR_ROOT_NOT_READY.ToString()));
                    Assert.That(notificationLog, Does.Contain(OuterMessageOpcode.PingMessage.ToString()));
                    Assert.That(oneWayCount, Is.EqualTo(1), "The rejected operation must not be replayed.");
                    Assert.That(session.IsDisposed, Is.False);
                }
            }
        }
        finally
        {
            if (changedServerOffset)
            {
                TimeInfo.Instance.ServerMinusClientTime = originalServerOffset;
            }
            resources.Dispose();
        }
        Assert.That(networkThread.IsAlive, Is.False, "The client network thread did not stop.");
        if (session != null)
        {
            Assert.That(session.IsDisposed, Is.True);
        }
    }

    internal static void DisposeActiveRun()
    {
        activeRun?.Dispose();
    }

    private static void Cleanup(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            // Keep releasing the remaining owned resources without masking a test failure.
            Debug.LogException(exception);
        }
    }

    internal sealed class RunResources : IDisposable
    {
        internal readonly ETCancellationToken cancellation = new ETCancellationToken();
        internal readonly Bliss.ILogger previousLogger = Log.Logger;
        internal UdpNetDriver realm;
        internal UdpNetDriver gate;
        internal World world;
        internal ETTask login;
        internal ETTask secondLogin;
        internal Thread networkThread;
        internal GameObject cleanupObject;
        internal Application.LogCallback notificationObserver;
        private bool disposed;

        /// <summary>Releases only resources owned by this test run.</summary>
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (ReferenceEquals(activeRun, this))
            {
                activeRun = null;
            }
            if (notificationObserver != null)
            {
                Application.logMessageReceived -= notificationObserver;
                notificationObserver = null;
            }
            if ((login != null && !login.IsCompleted) || (secondLogin != null && !secondLogin.IsCompleted))
            {
                Cleanup(cancellation.Cancel);
            }
            if (world != null) Cleanup(world.Dispose);
            if (gate != null) Cleanup(gate.Dispose);
            if (realm != null) Cleanup(realm.Dispose);
            if (networkThread != null && networkThread.IsAlive)
            {
                Debug.LogError("The protocol test network thread did not stop.");
            }
            if (cleanupObject != null) Cleanup(DestroyCleanupObject);
            Log.Logger = previousLogger;
            clientScene = null;
        }

        private void DestroyCleanupObject()
        {
            UnityEngine.Object.DestroyImmediate(cleanupObject);
        }
    }

    /// <summary>Creates the isolated client Root without running the production boot chain.</summary>
    [Invoke((long)ELogicSceneType.Client)]
    public class ProtocolRootInit : AInvokeHandler<Invoke_RootInit, ETTask>
    {
        /// <summary>Captures the client scene for the fixture.</summary>
        public override ETTask Handle(Invoke_RootInit args)
        {
            clientScene = args.Root.Scene;
            ETTask result = ETTask.Create();
            result.SetResult();
            return result;
        }
    }

    internal sealed class ProtocolFixtureCleanup : MonoBehaviour
    {
        internal ProtocolLoginFixture.RunResources resources;

        private void OnDestroy()
        {
            if (resources != null)
            {
                resources.cleanupObject = null;
                resources.Dispose();
            }
        }
    }

    /// <summary>Observes the real login-success event without loading production UI.</summary>
    [Event(ELogicSceneType.Client)]
    public class ProtocolLoginEvent : AEvent<LogicScene, Event_LoginSuccess>
    {
        protected override async ETTask Run(LogicScene scene, Event_LoginSuccess eventInfo)
        {
            loginEvents++;
            await ETTask.CompletedTask;
        }
    }
}
