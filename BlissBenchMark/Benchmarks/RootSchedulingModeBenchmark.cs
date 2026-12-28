using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using Bliss;
using Bliss.Core;
using Bliss.Core.EventSystem;
using ET;

namespace BlissBenchMark;

/// <summary>Compares MainThread and DedicatedThread root dispatch over the same completed frame workload.</summary>
[MemoryDiagnoser]
public class RootSchedulingModeBenchmark
{
    private const int SMALL_ROOT_COUNT = 1;
    private const int MEDIUM_ROOT_COUNT = 10;
    private const int LARGE_ROOT_COUNT = 100;
    private const int ROOT_ID_BASE = 1000;
    private const int CHILD_ROOT_ID = 2000;
    private const int ROOT_ZONE = 1;
    private const int SUPPRESS_INFO_LOG_LEVEL = 4;
    private const int ROOT_CREATION_TIMEOUT_SECONDS = 10;
    private const long WORLD_ID = 1;
    private const long WORLD_INSTANCE_ID = 2;
    private readonly List<RootSchedulingParticipant> participants = new();
    private int[] previousUpdateCounts = Array.Empty<int>();
    private int previousLogLevel;

    /// <summary>Number of top-level Roots, each with a child Root and two active Worlds.</summary>
    [Params(SMALL_ROOT_COUNT, MEDIUM_ROOT_COUNT, LARGE_ROOT_COUNT)]
    public int RootCount { get; set; }

    /// <summary>Scheduling mode used for every top-level Root in this benchmark case.</summary>
    [Params(ERootSchedulingMode.MainThread, ERootSchedulingMode.DedicatedThread)]
    public ERootSchedulingMode SchedulingMode { get; set; }

    /// <summary>Initializes production schedulers and verifies that every World is updated.</summary>
    [GlobalSetup]
    public void Initialize()
    {
        this.previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        TypeManager typeManager = new TypeManager();
        typeManager.Init(new List<System.Reflection.Assembly>
        {
            typeof(Entity).Assembly,
            typeof(GameplayWorld).Assembly,
            typeof(RootSchedulingModeBenchmark).Assembly,
        });
        World.Instance.AddSingleton(typeManager);
        World.Instance.AddSingleton<EntitySystemManager>();
        World.Instance.AddSingleton<EventSystem>();
        RootManager rootManager = World.Instance.AddSingleton<RootManager>();
        RootSchedulingInit.CustomInitialization = this.initializeRootOnOwner;
        try
        {
            for (int index = 0; index < this.RootCount; index++)
            {
                ETTask<int> create = rootManager.Create(
                    ROOT_ID_BASE + index, ROOT_ZONE, ELogicSceneType.None,
                    nameof(RootSchedulingModeBenchmark), this.SchedulingMode,
                    useInitializationGate: true);
                int rootId = waitForCreation(create);
                Root root = rootManager.Get(rootId)
                    ?? throw new InvalidOperationException("The benchmark Root was not registered.");
                if (root.SchedulingMode != this.SchedulingMode)
                {
                    throw new InvalidOperationException("The benchmark Root has the wrong scheduling mode.");
                }
            }
        }
        finally
        {
            RootSchedulingInit.CustomInitialization = null;
        }

        this.waitForInitialUpdates();
        this.previousUpdateCounts = new int[this.participants.Count];
    }

    /// <summary>Advances and waits for one complete root frame for every benchmark Root.</summary>
    [Benchmark]
    public void CompleteFrame() => this.completeFrame();

    /// <summary>Releases Roots, Worlds and production registries.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        try
        {
            RootSchedulingInit.CustomInitialization = null;
            RootManager.Instance?.Dispose();
            World.Instance.Dispose();
        }
        finally
        {
            Log.LogLevel = this.previousLogLevel;
        }
    }

    private void waitForInitialUpdates()
    {
        Stopwatch deadline = Stopwatch.StartNew();
        while (this.participants.Any(participant => Volatile.Read(ref participant.UpdateCount) == 0))
        {
            if (deadline.Elapsed >= TimeSpan.FromSeconds(ROOT_CREATION_TIMEOUT_SECONDS))
            {
                throw new InvalidOperationException("The benchmark did not update every GameplayWorld.");
            }

            World.Instance.EarlyUpdate();
            World.Instance.Update();
            World.Instance.LateUpdate();
            Thread.Sleep(1);
        }
    }

    private void initializeRootOnOwner(Root root)
    {
        Root child = root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None,
            nameof(RootSchedulingModeBenchmark));
        this.addWorld(root);
        this.addWorld(child);
    }

    private void addWorld(Root root)
    {
        GameplayWorld world = GameplayWorldFactory.Create(
            root.Scene, WORLD_ID, WORLD_INSTANCE_ID, nameof(RootSchedulingModeBenchmark));
        this.participants.Add(world.AddChild<RootSchedulingParticipant>());
    }

    private void completeFrame()
    {
        for (int index = 0; index < this.participants.Count; index++)
        {
            this.previousUpdateCounts[index] = Volatile.Read(ref this.participants[index].UpdateCount);
        }

        World.Instance.EarlyUpdate();
        World.Instance.Update();
        World.Instance.LateUpdate();

        if (this.SchedulingMode == ERootSchedulingMode.DedicatedThread)
        {
            for (int index = 0; index < this.participants.Count; index++)
            {
                RootSchedulingParticipant participant = this.participants[index];
                int previous = this.previousUpdateCounts[index];
                if (!SpinWait.SpinUntil(
                        () => Volatile.Read(ref participant.UpdateCount) != previous,
                        TimeSpan.FromSeconds(ROOT_CREATION_TIMEOUT_SECONDS)))
                {
                    throw new InvalidOperationException(
                        $"A Dedicated benchmark Root did not complete the published frame: " +
                        $"RootCount={this.RootCount}, participant={index}, previous={previous}, " +
                        $"current={Volatile.Read(ref participant.UpdateCount)}.");
                }
            }
        }
    }

    internal static int waitForCreation(ETTask<int> create)
    {
        if (!SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return create.IsCompleted;
            }, TimeSpan.FromSeconds(ROOT_CREATION_TIMEOUT_SECONDS)))
        {
            throw new InvalidOperationException("The benchmark Root did not become Ready before the timeout.");
        }

        return create.GetResult();
    }
}
