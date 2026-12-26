using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises dedicated and main-thread Root scheduling, ownership and child roots.</summary>
[NonParallelizable]
public sealed class RootSchedulingTests : MoverIntegrationTestBase
{
    private const string EARLY_UPDATE_PHASE = "EarlyUpdate";
    private const string UPDATE_PHASE = "Update";
    private const string LATE_UPDATE_PHASE = "LateUpdate";

    /// <summary>An unsupported scheduling mode fails before consuming a Root id (R24.1).</summary>
    [Test]
    public void CreateRejectsUnsupportedSchedulingModeWithoutConsumingId()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        int before = getGeneratedRootIdCounter(rootManager);

        ETTask<int> create = rootManager.Create(
            ROOT_ZONE,
            ELogicSceneType.None,
            nameof(CreateRejectsUnsupportedSchedulingModeWithoutConsumingId),
            (ERootSchedulingMode)999,
            false);

        Assert.That(create.IsCompleted, Is.True, "an invalid mode must fail before any await");
        Assert.Throws<ArgumentOutOfRangeException>(() => { create.GetResult(); });

        int after = getGeneratedRootIdCounter(rootManager);
        Assert.That(after, Is.EqualTo(before), "an invalid scheduling mode must not consume a Root id");
    }

    /// <summary>DedicatedThread creation requires the initialization gate and reserves no state when rejected.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void DedicatedThreadCreationRequiresInitializationGate(bool generatedId)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;

        try
        {
            Log.Logger = new RecordingLogger();
            ETTask<int> create = generatedId
                ? rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "ungated-dedicated",
                    ERootSchedulingMode.DedicatedThread, false)
                : rootManager.Create(FIRST_GENERATED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "ungated-dedicated",
                    ERootSchedulingMode.DedicatedThread, false);

            ArgumentException? exception = Assert.Throws<ArgumentException>(() => create.GetResult());
            Assert.That(exception!.ParamName, Is.EqualTo("useInitializationGate"));
            Assert.That(rootManager.Get(FIRST_GENERATED_ROOT_ID), Is.Null);
            int rootId = completeRootCreation(rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "valid",
                ERootSchedulingMode.MainThread, false));
            Assert.That(rootId, Is.EqualTo(FIRST_GENERATED_ROOT_ID));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A Root without a gate continues running all ordinary update phases.</summary>
    [Test]
    public void UngatedRootRunsOrdinaryUpdatePhases()
    {
        TestRootUpdateProbe probe = this.root.Scene.AddChild<TestRootUpdateProbe>();
        earlyUpdate(this.root);
        update(this.root);
        lateUpdate(this.root);
        Assert.That(probe.EarlyCount, Is.EqualTo(1));
        Assert.That(probe.UpdateCount, Is.EqualTo(1));
        Assert.That(probe.LateCount, Is.EqualTo(1));
        Assert.That(this.root.InitializationState, Is.EqualTo(ERootInitializationState.Unmanaged));
    }

    /// <summary>An initialization gate blocks ordinary Root systems until it is removed.</summary>
    [Test]
    public void RootInitializationGateBlocksUpdatesUntilRemoved()
    {
        TestRootUpdateProbe probe = this.root.Scene.AddChild<TestRootUpdateProbe>();
        this.root.Scene.AddComponent<RootInitializationGateComponent>();

        earlyUpdate(this.root);
        update(this.root);
        lateUpdate(this.root);
        Assert.That(probe.UpdateCount, Is.Zero);

        this.root.Scene.RemoveComponent<RootInitializationGateComponent>();
        earlyUpdate(this.root);
        update(this.root);
        lateUpdate(this.root);
        Assert.That(probe.UpdateCount, Is.EqualTo(1));
    }

    /// <summary>Only the explicitly allowed concrete update system runs while gated.</summary>
    [Test]
    public void RootInitializationGateAllowsOnlySpecifiedSystem()
    {
        TestRootUpdateProbe probe = this.root.Scene.AddChild<TestRootUpdateProbe>();
        RootInitializationGateComponent gate = this.root.Scene.AddComponent<RootInitializationGateComponent>();
        gate.AllowSystem(typeof(TestRootUpdateProbeSystem));

        earlyUpdate(this.root);
        update(this.root);
        lateUpdate(this.root);

        Assert.That(probe.EarlyCount, Is.Zero);
        Assert.That(probe.UpdateCount, Is.EqualTo(1));
        Assert.That(probe.LateCount, Is.Zero);
    }

    /// <summary>A gate mounted by an update immediately blocks subsequent entities and systems.</summary>
    [Test]
    public void GateMountedDuringUpdateBlocksRemainingDispatch()
    {
        TestRootUpdateProbe first = this.root.Scene.AddChild<TestRootUpdateProbe>();
        TestRootUpdateProbe second = this.root.Scene.AddChild<TestRootUpdateProbe>();
        first.MountGateOnUpdate = true;

        earlyUpdate(this.root);
        update(this.root);
        lateUpdate(this.root);

        Assert.That(first.UpdateCount, Is.EqualTo(1));
        Assert.That(second.UpdateCount, Is.Zero);
        Assert.That(first.LateCount, Is.Zero);
        Assert.That(second.LateCount, Is.Zero);
    }

    /// <summary>Allowing a World driver does not implicitly allow its nested update systems.</summary>
    [Test]
    public void GateFiltersGameplayWorldSystemsIndependentlyFromTheirDriver()
    {
        TestWorldUpdateProbe probe = this.world.AddChild<TestWorldUpdateProbe>();
        RootInitializationGateComponent gate = this.root.Scene.AddComponent<RootInitializationGateComponent>();
        Type driverType = typeof(GameplayWorld).Assembly.GetType("Bliss.GameplayWorldEarlyDriverSystem")
            ?? throw new InvalidOperationException("The GameplayWorld early driver was not found.");
        gate.AllowSystem(driverType);

        earlyUpdate(this.root);
        Assert.That(probe.EarlyCount, Is.Zero);

        gate.AllowSystem(typeof(TestWorldEarlyProbeSystem));
        earlyUpdate(this.root);
        Assert.That(probe.EarlyCount, Is.EqualTo(1));
    }

    /// <summary>Verifies that generated Root identifiers can be used to find the created Root.</summary>
    [Test]
    public void GeneratedRootIdIdentifiesCreatedRoot()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            int rootId = completeRootCreation(rootManager.Create(ROOT_ZONE, ELogicSceneType.None,
                nameof(GeneratedRootIdIdentifiesCreatedRoot), ERootSchedulingMode.MainThread, false));
            Assert.That(rootId, Is.EqualTo(FIRST_GENERATED_ROOT_ID));
            Assert.That(rootManager.Get(rootId).SchedulingMode, Is.EqualTo(ERootSchedulingMode.MainThread));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies that missing or unsupported ServerScene scheduling modes are rejected.</summary>
    [Test]
    public void ServerSceneSchedulingModeIsRequiredAndRejectsUnknownValues()
    {
        const string missingSchedulingModeJson =
            "{\"id\":1,\"Process\":1,\"Zone\":1,\"SceneType\":\"None\",\"Name\":\"Missing\",\"OuterPort\":0,\"IsTest\":true}";
        using JsonDocument missingSchedulingModeDocument = JsonDocument.Parse(missingSchedulingModeJson);
        Assert.Throws<KeyNotFoundException>(() =>
            ServerScene.DeserializeServerScene(missingSchedulingModeDocument.RootElement));

        Assert.Throws<ArgumentOutOfRangeException>(() => createServerScene(FIRST_MANAGED_ROOT_ID, 999));
    }

    /// <summary>Verifies that every production ServerScene row selects main-thread scheduling.</summary>
    [Test]
    public void ProductionServerSceneRowsUseMainThreadScheduling()
    {
        List<ServerScene> sceneConfigs = ConfigManager.Instance.Tables.TbServerScene.DataList;
        int productionCount = 0;
        foreach (ServerScene sceneConfig in sceneConfigs)
        {
            if (sceneConfig.IsTest)
            {
                continue;
            }

            ++productionCount;
            Assert.That(sceneConfig.RootSchedulingMode, Is.EqualTo(EServerRootSchedulingMode.MainThread));
        }

        Assert.That(productionCount, Is.GreaterThan(0));
    }

    /// <summary>Verifies that invalid scheduling input does not consume a generated Root identifier.</summary>
    [TestCase(-1, false)]
    [TestCase(-1, true)]
    [TestCase(999, false)]
    [TestCase(999, true)]
    public void InvalidSchedulingModeDoesNotConsumeGeneratedRootId(int invalidMode, bool useInitializationGate)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "invalid",
                    (ERootSchedulingMode)invalidMode, useInitializationGate).GetResult());
            Assert.That(rootManager.Get(FIRST_GENERATED_ROOT_ID), Is.Null);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                rootManager.Create(ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "invalid",
                    (ERootSchedulingMode)invalidMode, useInitializationGate).GetResult());
            Assert.That(rootManager.Get(ROOT_ID), Is.Null);

            int rootId = completeRootCreation(rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "valid",
                ERootSchedulingMode.MainThread, false));
            Assert.That(rootId, Is.EqualTo(FIRST_GENERATED_ROOT_ID));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [TestCase(-1, false)]
    [TestCase(-1, true)]
    [TestCase(999, false)]
    [TestCase(999, true)]
    public void InvalidSchedulingModeDoesNotRegisterExplicitRoot(int invalidMode, bool useInitializationGate)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            ArgumentOutOfRangeException? exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
                rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "invalid",
                    (ERootSchedulingMode)invalidMode, useInitializationGate).GetResult());
            Assert.That(exception!.ParamName, Is.EqualTo("schedulingMode"));
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);

            int rootId = completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "valid", ERootSchedulingMode.MainThread, useInitializationGate));
            Assert.That(rootId, Is.EqualTo(FIRST_MANAGED_ROOT_ID));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies that a generated identifier collision fails without replacing the existing Root.</summary>
    [Test]
    public void GeneratedRootIdCollisionDoesNotReplaceExistingRoot()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(FIRST_GENERATED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(GeneratedRootIdCollisionDoesNotReplaceExistingRoot)));
            Root original = rootManager.Get(FIRST_GENERATED_ROOT_ID);

            ETTask<int> create = rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "duplicate",
                ERootSchedulingMode.MainThread, false);
            Assert.Throws<InvalidOperationException>(() => create.GetResult());
            Assert.That(rootManager.Get(FIRST_GENERATED_ROOT_ID), Is.SameAs(original));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies that a child Root inherits its dedicated parent's owner.</summary>
    [Test]
    public void ChildRootInheritsDedicatedParentOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        Root? child = null;
        async ETTask Initialize(Root root)
        {
            child = root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None,
                nameof(ChildRootInheritsDedicatedParentOwner));
            await ETTask.CompletedTask;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ChildRootInheritsDedicatedParentOwner), ERootSchedulingMode.DedicatedThread,
                useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root dedicatedRoot = rootManager.Get(FIRST_MANAGED_ROOT_ID);

            Assert.That(dedicatedRoot.SchedulingMode, Is.EqualTo(ERootSchedulingMode.DedicatedThread));
            Assert.That(dedicatedRoot.OwnerThreadId, Is.EqualTo(dedicatedRoot.ActualOwnerThreadId));
            Assert.That(child, Is.Not.Null);
            Assert.That(child!.SchedulingMode, Is.EqualTo(ERootSchedulingMode.DedicatedThread));
            Assert.That(child.OwnerThreadId, Is.EqualTo(dedicatedRoot.OwnerThreadId));
            Assert.That(child.ActualOwnerThreadId, Is.EqualTo(dedicatedRoot.ActualOwnerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A Root cannot change its owner, mode or context, including after inheritance.</summary>
    [Test]
    public void RootOwnerAndSchedulingCannotBeReassigned()
    {
        ILogger previousLogger = Log.Logger;
        Root? root = null;
        try
        {
            Log.Logger = new RecordingLogger();
            root = createManualRoot(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootOwnerAndSchedulingCannotBeReassigned));
            Root child = root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None,
                nameof(RootOwnerAndSchedulingCannotBeReassigned));
            int ownerThreadId = root.OwnerThreadId;

            foreach (Root candidate in new[] { root, child })
            {
                TargetInvocationException schedulingFailure = Assert.Throws<TargetInvocationException>(() =>
                    assignRootScheduling(candidate, ERootSchedulingMode.DedicatedThread, ownerThreadId + 1))!;
                Assert.That(schedulingFailure.InnerException, Is.TypeOf<InvalidOperationException>());
                Assert.That(candidate.SchedulingMode, Is.EqualTo(ERootSchedulingMode.MainThread));
                Assert.That(candidate.OwnerThreadId, Is.EqualTo(ownerThreadId));

                TargetInvocationException contextFailure = Assert.Throws<TargetInvocationException>(() =>
                    assignRootOwnerContext(candidate, null))!;
                Assert.That(contextFailure.InnerException, Is.TypeOf<InvalidOperationException>());
            }
        }
        finally
        {
            root?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies that child Roots share their owner context and that the owner context keeps running after an intermediate child is removed.</summary>
    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void ChildRootLifecycleUsesOwnerContextAndRemovalKeepsItRunning(ERootSchedulingMode mode)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? ownerContext = null;
        TestRootLifecycleProbe? childProbe = null;
        TestRootLifecycleProbe? grandchildProbe = null;
        using System.Threading.ManualResetEventSlim postedAfterRemoval = new System.Threading.ManualResetEventSlim();
        int postedThreadId = 0;
        System.Threading.SynchronizationContext? postedContext = null;

        async ETTask Initialize(Root root)
        {
            ownerContext = System.Threading.SynchronizationContext.Current;
            Root child = root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, "child");
            childProbe = child.Scene.AddChild<TestRootLifecycleProbe>();
            Root grandchild = child.CreateChild(CHILD_ROOT_ID + 1, ELogicSceneType.None, "grandchild");
            grandchildProbe = grandchild.Scene.AddChild<TestRootLifecycleProbe>();
            await ETTask.CompletedTask;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ChildRootLifecycleUsesOwnerContextAndRemovalKeepsItRunning), mode, true));
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(ownerContext, Is.Not.Null);
            Assert.That(childProbe!.AwakeContext, Is.SameAs(ownerContext));
            Assert.That(grandchildProbe!.AwakeContext, Is.SameAs(ownerContext));
            Assert.That(childProbe.AwakeThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(grandchildProbe.AwakeThreadId, Is.EqualTo(root.OwnerThreadId));

            ownerContext!.Post(_ => root.RemoveLate(CHILD_ROOT_ID), null);
            pumpUntil(() =>
            {
                return System.Threading.Volatile.Read(ref childProbe.DestroyCount) != 0
                    && System.Threading.Volatile.Read(ref grandchildProbe.DestroyCount) != 0;
            }, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(childProbe.DestroyThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(grandchildProbe.DestroyCount, Is.EqualTo(1));

            ownerContext.Post(_ =>
            {
                postedThreadId = Environment.CurrentManagedThreadId;
                postedContext = System.Threading.SynchronizationContext.Current;
                postedAfterRemoval.Set();
            }, null);
            pumpUntil(() => postedAfterRemoval.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(postedThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(postedContext, Is.SameAs(ownerContext));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies that creation completes only after initialization publishes Ready.</summary>
    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void RootCreationWaitsForInitializationAndReady(ERootSchedulingMode schedulingMode)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        using System.Threading.ManualResetEventSlim started = new System.Threading.ManualResetEventSlim();
        System.Threading.SynchronizationContext? ownerContext = null;
        Action? completeInitialization = null;

        async ETTask Initialize(Root root)
        {
            ownerContext = System.Threading.SynchronizationContext.Current
                ?? throw new InvalidOperationException("The Root has no owner context.");
            ETTask pending = ETTask.Create();
            completeInitialization = pending.SetResult;
            started.Set();
            await pending;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootCreationWaitsForInitializationAndReady), schedulingMode, useInitializationGate: true);
            pumpUntil(() => started.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);

            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(create.IsCompleted, Is.False);
            ownerContext!.Post(_ => completeInitialization!(), null);
            Assert.That(completeRootCreation(create), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies the normal gated Root lifecycle on the selected owner.</summary>
    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void ManagedRootInitializesUpdatesAndRemovesOnItsOwner(ERootSchedulingMode schedulingMode)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        TestRootUpdateProbe? updateProbe = null;
        TestRootLifecycleProbe? lifecycleProbe = null;
        int initializationThreadId = 0;

        async ETTask Initialize(Root root)
        {
            initializationThreadId = Environment.CurrentManagedThreadId;
            updateProbe = root.Scene.AddChild<TestRootUpdateProbe>();
            lifecycleProbe = root.Scene.AddChild<TestRootLifecycleProbe>();
            await ETTask.CompletedTask;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            int rootId = completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ManagedRootInitializesUpdatesAndRemovesOnItsOwner),
                schedulingMode, useInitializationGate: true));
            Root root = rootManager.Get(rootId);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(initializationThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(updateProbe, Is.Not.Null);
            Assert.That(lifecycleProbe, Is.Not.Null);
            pumpUntil(() =>
            {
                return System.Threading.Volatile.Read(ref updateProbe!.EarlyThreadId) != 0
                    && System.Threading.Volatile.Read(ref updateProbe.UpdateThreadId) != 0
                    && System.Threading.Volatile.Read(ref updateProbe.LateThreadId) != 0;
            }, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(updateProbe!.EarlyThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(updateProbe.UpdateThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(updateProbe.LateThreadId, Is.EqualTo(root.OwnerThreadId));

            rootManager.Remove(rootId);
            Assert.That(rootManager.Get(rootId), Is.Null);
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(lifecycleProbe!.DestroyCount, Is.EqualTo(1));
            Assert.That(lifecycleProbe.DestroyThreadId, Is.EqualTo(root.OwnerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies per-row scheduling independence and the default for callers without an explicit mode.</summary>
    [Test]
    public void ServerSceneRowsSelectSchedulingPerRootAndDefaultCallersStayOnMainThread()
    {
        ServerScene mainThreadScene = createServerScene(FIRST_MANAGED_ROOT_ID,
            (int)EServerRootSchedulingMode.MainThread);
        ServerScene dedicatedThreadScene = createServerScene(SECOND_MANAGED_ROOT_ID,
            (int)EServerRootSchedulingMode.DedicatedThread);
        Assert.That(dedicatedThreadScene.LogicSceneType, Is.EqualTo(mainThreadScene.LogicSceneType));

        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(mainThreadScene.Id, mainThreadScene.Zone,
                mainThreadScene.LogicSceneType, mainThreadScene.Name, mainThreadScene.RootOwnerSchedulingMode));
            completeRootCreation(rootManager.Create(dedicatedThreadScene.Id, dedicatedThreadScene.Zone,
                dedicatedThreadScene.LogicSceneType, dedicatedThreadScene.Name,
                dedicatedThreadScene.RootOwnerSchedulingMode, useInitializationGate: true));
            completeRootCreation(rootManager.Create(CHILD_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ServerSceneRowsSelectSchedulingPerRootAndDefaultCallersStayOnMainThread)));

            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID).SchedulingMode,
                Is.EqualTo(ERootSchedulingMode.MainThread));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID).SchedulingMode,
                Is.EqualTo(ERootSchedulingMode.DedicatedThread));
            Assert.That(rootManager.Get(CHILD_ROOT_ID).SchedulingMode,
                Is.EqualTo(ERootSchedulingMode.MainThread));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void RootRejectsChildCreationFromAnotherThread()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootRejectsChildCreationFromAnotherThread)));
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Exception? failure = Task.Run(() =>
            {
                try
                {
                    root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, "wrong-owner");
                    return null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }).GetAwaiter().GetResult();

            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(root.Get(CHILD_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Rejects each RootManager dispatch phase when invoked outside the manager owner thread.</summary>
    [TestCase(EARLY_UPDATE_PHASE)]
    [TestCase(UPDATE_PHASE)]
    [TestCase(LATE_UPDATE_PHASE)]
    public void WorldRejectsRootSchedulingFromAnotherThread(string phase)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            Exception? failure = Task.Run(() =>
            {
                try
                {
                    switch (phase)
                    {
                        case EARLY_UPDATE_PHASE:
                            World.Instance.EarlyUpdate();
                            break;
                        case UPDATE_PHASE:
                            World.Instance.Update();
                            break;
                        case LATE_UPDATE_PHASE:
                            World.Instance.LateUpdate();
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(phase));
                    }
                    return null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }).GetAwaiter().GetResult();
            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Rejects RootManager.Remove outside the owner thread without stopping or disposing the Root.</summary>
    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void RootRemoveRejectsNonOwnerWithoutStoppingRoot(ERootSchedulingMode mode)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        TestRootUpdateProbe? probe = null;
        async ETTask Initialize(Root root)
        {
            probe = root.Scene.AddChild<TestRootUpdateProbe>();
            await ETTask.CompletedTask;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootRemoveRejectsNonOwnerWithoutStoppingRoot), mode, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);

            Exception? failure = Task.Run(() =>
            {
                try
                {
                    rootManager.Remove(FIRST_MANAGED_ROOT_ID);
                    return null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }).GetAwaiter().GetResult();

            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.SameAs(root));
            Assert.That(root.IsDisposed, Is.False);
            int updatesBefore = probe!.UpdateCount;
            pumpUntil(() => probe.UpdateCount > updatesBefore, MESSAGE_TEST_TIMEOUT_SECONDS);

            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RootCreationRejectsNonOwnerThread(bool generatedId)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            Exception? failure = Task.Run(() =>
            {
                try
                {
                    ETTask<int> create = generatedId
                        ? rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "wrong-owner",
                            ERootSchedulingMode.MainThread, false)
                        : rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "wrong-owner");
                    create.GetResult();
                    return null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }).GetAwaiter().GetResult();

            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(rootManager.Get(FIRST_GENERATED_ROOT_ID), Is.Null);
            Assert.That(completeRootCreation(rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "valid",
                ERootSchedulingMode.MainThread, false)), Is.EqualTo(FIRST_GENERATED_ROOT_ID));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [TestCase("BeginInitialization")]
    [TestCase("GetChild")]
    [TestCase("RemoveLate")]
    public void RootRejectsOwnerBoundOperationsFromAnotherThread(string operation)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootRejectsOwnerBoundOperationsFromAnotherThread)));
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Action action = operation switch
            {
                "BeginInitialization" => root.BeginInitialization,
                "GetChild" => () => root.Get(CHILD_ROOT_ID),
                "RemoveLate" => () => root.RemoveLate(CHILD_ROOT_ID),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            Exception? failure = Task.Run(() =>
            {
                try
                {
                    action();
                    return null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }).GetAwaiter().GetResult();

            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Unmanaged));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void RootRejectsDisposalFromAnotherThread()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootRejectsDisposalFromAnotherThread)));
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Exception? failure = Task.Run(() =>
            {
                try
                {
                    root.Dispose();
                    return null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }).GetAwaiter().GetResult();

            Assert.That(failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(root.IsDisposed, Is.False);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void MainRootInitializationUsesOwnerContextAndRestoresCallerContext()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        TestSynchronizationContext callerContext = new TestSynchronizationContext();
        System.Threading.SynchronizationContext? ownerContext = null;
        System.Threading.SynchronizationContext? continuationContext = null;
        Action? completeInitialization = null;

        async ETTask Initialize(Root root)
        {
            ownerContext = System.Threading.SynchronizationContext.Current;
            ETTask pending = ETTask.Create();
            completeInitialization = pending.SetResult;
            await pending;
            continuationContext = System.Threading.SynchronizationContext.Current;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            System.Threading.SynchronizationContext.SetSynchronizationContext(callerContext);
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(MainRootInitializationUsesOwnerContextAndRestoresCallerContext),
                ERootSchedulingMode.MainThread, useInitializationGate: true);

            Assert.That(create.IsCompleted, Is.False);
            Assert.That(System.Threading.SynchronizationContext.Current, Is.SameAs(callerContext));
            pumpUntil(() => completeInitialization != null, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(ownerContext, Is.Not.Null.And.Not.SameAs(callerContext));
            Assert.That(System.Threading.SynchronizationContext.Current, Is.SameAs(callerContext));
            Task.Run(() => ownerContext!.Post(_ => completeInitialization!(), null)).GetAwaiter().GetResult();
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                return create.IsCompleted;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);

            Assert.That(create.GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(continuationContext, Is.SameAs(ownerContext));
            Assert.That(System.Threading.SynchronizationContext.Current, Is.SameAs(callerContext));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void RootCreationCompletesOnCallerThreadWithCallerContext(ERootSchedulingMode mode)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        TestSynchronizationContext callerContext = new TestSynchronizationContext();
        int callerThreadId = Environment.CurrentManagedThreadId;
        int completionThreadId = 0;
        int completionCount = 0;
        System.Threading.SynchronizationContext? completionContext = null;
        try
        {
            Log.Logger = new RecordingLogger();
            System.Threading.SynchronizationContext.SetSynchronizationContext(callerContext);
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootCreationCompletesOnCallerThreadWithCallerContext), mode, true);
            create.UnsafeOnCompleted(() =>
            {
                completionThreadId = Environment.CurrentManagedThreadId;
                completionContext = System.Threading.SynchronizationContext.Current;
                completionCount++;
            });
            Assert.That(System.Threading.SynchronizationContext.Current, Is.SameAs(callerContext));
            Assert.That(completeRootCreation(create), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(completionThreadId, Is.EqualTo(callerThreadId));
            Assert.That(completionContext, Is.SameAs(callerContext));
            Assert.That(completionCount, Is.EqualTo(1));
            World.Instance.EarlyUpdate();
            Assert.That(completionCount, Is.EqualTo(1));
        }
        finally
        {
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void DedicatedInitializationResumesOnOwnerAfterPostedCompletion()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        TestSynchronizationContext callerContext = new TestSynchronizationContext();
        using System.Threading.ManualResetEventSlim started = new System.Threading.ManualResetEventSlim();
        System.Threading.SynchronizationContext? ownerContext = null;
        Action? completeInitialization = null;
        int continuationThreadId = 0;
        Root? initializedRoot = null;

        async ETTask Initialize(Root root)
        {
            initializedRoot = root;
            ownerContext = System.Threading.SynchronizationContext.Current;
            if (ownerContext == null)
            {
                started.Set();
                throw new InvalidOperationException("Dedicated Root has no owner context.");
            }

            ETTask pending = ETTask.Create();
            completeInitialization = pending.SetResult;
            started.Set();
            await pending;
            continuationThreadId = Environment.CurrentManagedThreadId;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            System.Threading.SynchronizationContext.SetSynchronizationContext(callerContext);
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedInitializationResumesOnOwnerAfterPostedCompletion),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);

            pumpUntil(() => started.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(ownerContext, Is.Not.Null);
            Assert.That(initializedRoot!.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(create.IsCompleted, Is.False);
            ownerContext!.Post(_ => completeInitialization!(), null);
            pumpUntil(() => create.IsCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.That(create.GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(continuationThreadId, Is.EqualTo(initializedRoot.OwnerThreadId));
            Assert.That(initializedRoot.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(System.Threading.SynchronizationContext.Current, Is.SameAs(callerContext));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void DedicatedCreationCompletesOnCallerWithoutSynchronizationContext()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        using System.Threading.ManualResetEventSlim started = new System.Threading.ManualResetEventSlim();
        System.Threading.SynchronizationContext? ownerContext = null;
        Action? completeInitialization = null;
        int callerThreadId = Environment.CurrentManagedThreadId;
        int completionThreadId = 0;

        async ETTask Initialize(Root root)
        {
            ownerContext = System.Threading.SynchronizationContext.Current
                ?? throw new InvalidOperationException("Dedicated Root has no owner context.");
            ETTask pending = ETTask.Create();
            completeInitialization = pending.SetResult;
            started.Set();
            await pending;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedCreationCompletesOnCallerWithoutSynchronizationContext),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            pumpUntil(() => started.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            create.UnsafeOnCompleted(() => completionThreadId = Environment.CurrentManagedThreadId);
            ownerContext!.Post(_ => completeInitialization!(), null);
            pumpUntil(() => create.IsCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.That(create.GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(completionThreadId, Is.EqualTo(callerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void CompletedDedicatedInitializationDoesNotBlockFatalCleanup()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(CompletedDedicatedInitializationDoesNotBlockFatalCleanup),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            pumpUntil(() => create.IsCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(create.GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));

            rootManager.ReportFatal(new InvalidOperationException("test fatal"));
            World.Instance.EarlyUpdate();
            Assert.That(rootManager.FatalCleanupCompleted, Is.True);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void InitializingDedicatedRootAdmitsOnlyAllowlistedOneWayMessages()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        opcodes.Init();
        registerSingleton.Invoke(opcodes, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ILogger previousLogger = Log.Logger;
        using System.Threading.ManualResetEventSlim started = new System.Threading.ManualResetEventSlim();
        System.Threading.SynchronizationContext? ownerContext = null;
        ETTask? pending = null;
        ETTask<int>? create = null;
        bool releaseRequested = false;

        async ETTask Initialize(Root root)
        {
            root.Scene.AddComponent<ProcessInnerMessageProxy>();
            root.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(PongMessage), ERootMessageIngress.Internal);
            ownerContext = System.Threading.SynchronizationContext.Current;
            pending = ETTask.Create();
            started.Set();
            await pending;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(InitializingDedicatedRootAdmitsOnlyAllowlistedOneWayMessages),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            pumpUntil(() => started.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS,
                "Dedicated initialization did not start while World frames were being published.");
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            RootAddress origin = new RootAddress(ROOT_ZONE, ROOT_ID);
            ActorAddress target = new ActorAddress(root.RootAddress);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(create.IsCompleted, Is.False);
            Assert.That(messages.Enqueue(origin, target, new ObjectAddRequest()),
                Is.EqualTo(EProcessMessageEnqueueResult.RejectedRootNotReady));
            Assert.That(messages.Enqueue(origin, target, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.RejectedByInitializationPolicy));
            Assert.That(messages.Enqueue(origin, target, new PongMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.Enqueued));
            List<ProcessMessageInfo> received = new List<ProcessMessageInfo>();
            messages.Fetch(root.Id, received, MAX_MESSAGES_PER_FETCH);
            Assert.That(received.Count, Is.EqualTo(1));
            Assert.That(received[0].MessageObject, Is.TypeOf<PongMessage>());

            ownerContext!.Post(_ => pending!.SetResult(), null);
            releaseRequested = true;
            completeRootCreation(create);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
        }
        finally
        {
            if (create != null && !releaseRequested && ownerContext != null)
            {
                ownerContext.Post(_ =>
                {
                    if (pending != null && !pending.IsCompleted)
                    {
                        pending.SetResult();
                    }
                }, null);
                SpinWait.SpinUntil(() =>
                {
                    World.Instance.EarlyUpdate();
                    return create.IsCompleted;
                }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
            }
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            options.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    [Explicit("Top-level Root creation from Root logic is outside the current design contract.")]
    public void DedicatedRootCanCreateMainRootAndResumeOnItsOwnOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        int mainThreadId = Environment.CurrentManagedThreadId;
        int nestedInitializationThreadId = 0;
        int dedicatedContinuationThreadId = 0;

        async ETTask Initialize(Root root)
        {
            if (root.Id == FIRST_MANAGED_ROOT_ID)
            {
                await rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "nested-main",
                    ERootSchedulingMode.MainThread, useInitializationGate: true);
                dedicatedContinuationThreadId = Environment.CurrentManagedThreadId;
            }
            else
            {
                nestedInitializationThreadId = Environment.CurrentManagedThreadId;
            }
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "dedicated", ERootSchedulingMode.DedicatedThread, useInitializationGate: true));

            Root dedicated = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Root main = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(nestedInitializationThreadId, Is.EqualTo(mainThreadId));
            Assert.That(dedicatedContinuationThreadId, Is.EqualTo(dedicated.OwnerThreadId));
            Assert.That(main.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(dedicated.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void DuplicateDedicatedRootIdDoesNotReplaceOrStopExistingMainRoot()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "existing", ERootSchedulingMode.MainThread, useInitializationGate: true));
            Root original = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            ETTask<int> duplicate = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "duplicate", ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                return duplicate.IsCompleted;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);

            Assert.Throws<InvalidOperationException>(() => duplicate.GetResult());
            Assert.That(rootManager.IsStopping, Is.False);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.SameAs(original));
            Assert.That(original.IsDisposed, Is.False);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void RemovingOneDedicatedRootLeavesTheOtherOwnerRunning()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Collections.Concurrent.ConcurrentDictionary<int, System.Threading.SynchronizationContext> contexts = new();
        async ETTask Initialize(Root root)
        {
            contexts[root.Id] = System.Threading.SynchronizationContext.Current
                ?? throw new InvalidOperationException("Dedicated Root has no owner context.");
            await ETTask.CompletedTask;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "first-owner", ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "second-owner", ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Root first = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Root second = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(first.OwnerThreadId, Is.Not.EqualTo(second.OwnerThreadId));
            rootManager.Remove(first.Id);

            using System.Threading.ManualResetEventSlim ran = new System.Threading.ManualResetEventSlim();
            int threadId = 0;
            bool isBackground = true;
            contexts[second.Id].Post(_ =>
            {
                threadId = Environment.CurrentManagedThreadId;
                isBackground = System.Threading.Thread.CurrentThread.IsBackground;
                ran.Set();
            }, null);
            pumpUntil(() => ran.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(threadId, Is.EqualTo(second.OwnerThreadId));
            Assert.That(isBackground, Is.False);
            Assert.That(rootManager.Get(first.Id), Is.Null);
            Assert.That(rootManager.Get(second.Id), Is.SameAs(second));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [TestCase(ERootSchedulingMode.MainThread, ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.MainThread, ERootSchedulingMode.DedicatedThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread, ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread, ERootSchedulingMode.DedicatedThread)]
    public void RemovedRootIdIsReservedUntilSchedulerCleanup(
        ERootSchedulingMode oldMode, ERootSchedulingMode newMode)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "original", oldMode, useInitializationGate: true));
            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);

            ETTask<int> duplicate = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "duplicate", newMode, useInitializationGate: true);
            Assert.That(duplicate.IsCompleted, Is.True);
            Assert.Throws<InvalidOperationException>(() => duplicate.GetResult());
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);

            World.Instance.EarlyUpdate();
            World.Instance.Update();
            World.Instance.LateUpdate();
            int rootId = completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "replacement", newMode, useInitializationGate: true));
            Root replacement = rootManager.Get(rootId);
            Assert.That(replacement.SchedulingMode, Is.EqualTo(newMode));
            Assert.That(replacement.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
        }
        finally
        {
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Returns initialization failures to the caller on its original thread and context.</summary>
    [TestCase(ERootSchedulingMode.MainThread, false)]
    [TestCase(ERootSchedulingMode.MainThread, true)]
    [TestCase(ERootSchedulingMode.DedicatedThread, true)]
    public void RootCreationReturnsInitializationFailureOnCaller(
        ERootSchedulingMode mode, bool useInitializationGate)
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        System.Threading.SynchronizationContext? previousContext = System.Threading.SynchronizationContext.Current;
        TestSynchronizationContext callerContext = new TestSynchronizationContext();
        InvalidOperationException expected = new InvalidOperationException("test initialization failure");
        int callerThreadId = Environment.CurrentManagedThreadId;
        int completionThreadId = 0;
        System.Threading.SynchronizationContext? completionContext = null;

        async ETTask Initialize(Root root)
        {
            await ETTask.CompletedTask;
            throw expected;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            System.Threading.SynchronizationContext.SetSynchronizationContext(callerContext);
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RootCreationReturnsInitializationFailureOnCaller), mode, useInitializationGate);
            create.UnsafeOnCompleted(() =>
            {
                completionThreadId = Environment.CurrentManagedThreadId;
                completionContext = System.Threading.SynchronizationContext.Current;
            });
            pumpUntil(() => create.IsCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.That(Assert.Throws<InvalidOperationException>(() => create.GetResult()), Is.SameAs(expected));
            Assert.That(completionThreadId, Is.EqualTo(callerThreadId));
            Assert.That(completionContext, Is.SameAs(callerContext));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void FailedDedicatedInitializationIsCleanedUpOnItsOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        TestRootLifecycleProbe? probe = null;
        int ownerThreadId = 0;

        async ETTask Initialize(Root root)
        {
            ownerThreadId = root.OwnerThreadId;
            probe = root.Scene.AddChild<TestRootLifecycleProbe>();
            await ETTask.CompletedTask;
            throw new InvalidOperationException("test initialization failure");
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(FailedDedicatedInitializationIsCleanedUpOnItsOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            pumpUntil(() => create.IsCompleted && rootManager.FatalCleanupCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.Throws<InvalidOperationException>(() => create.GetResult());
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(probe!.DestroyCount, Is.EqualTo(1));
            Assert.That(probe.DestroyThreadId, Is.EqualTo(ownerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void FatalCancellationOfDedicatedInitializationRunsOnItsOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        using System.Threading.ManualResetEventSlim started = new System.Threading.ManualResetEventSlim();
        System.Threading.SynchronizationContext? ownerContext = null;
        ETTask? pending = null;
        int ownerThreadId = 0;
        int cancellationThreadId = 0;

        async ETTask Initialize(Invoke_RootInit args)
        {
            ownerThreadId = args.Root.OwnerThreadId;
            ownerContext = System.Threading.SynchronizationContext.Current;
            pending = ETTask.Create();
            args.CancellationToken!.Add(() =>
            {
                cancellationThreadId = Environment.CurrentManagedThreadId;
                pending.SetException(new Bliss.TaskAbortedException("test cancellation", args.CancellationToken));
            });
            started.Set();
            await pending;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.InitializationWithCancellation = Initialize;
            rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(FatalCancellationOfDedicatedInitializationRunsOnItsOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            pumpUntil(() => started.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS,
                "Dedicated initialization did not start while World frames were being published.");

            rootManager.ReportFatal(new InvalidOperationException("test fatal"));
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                return rootManager.FatalCleanupCompleted;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            Assert.That(cancellationThreadId, Is.EqualTo(ownerThreadId));
        }
        finally
        {
            if (ownerContext != null && pending != null && !rootManager.FatalCleanupCompleted)
            {
                using System.Threading.ManualResetEventSlim released = new System.Threading.ManualResetEventSlim();
                ownerContext.Post(_ =>
                {
                    if (!pending.IsCompleted)
                    {
                        pending.SetException(new InvalidOperationException("test cleanup"));
                    }
                    released.Set();
                }, null);
                released.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
            }
            TestRootInit.InitializationWithCancellation = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    [Test]
    public void RemovingDedicatedRootDestroysItsEntitiesOnOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        TestRootLifecycleProbe? probe = null;
        int ownerThreadId = 0;

        async ETTask Initialize(Root root)
        {
            ownerThreadId = root.OwnerThreadId;
            probe = root.Scene.AddChild<TestRootLifecycleProbe>();
            await ETTask.CompletedTask;
        }

        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = Initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RemovingDedicatedRootDestroysItsEntitiesOnOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true);
            Assert.That(completeRootCreation(create), Is.EqualTo(FIRST_MANAGED_ROOT_ID));

            rootManager.Remove(FIRST_MANAGED_ROOT_ID);

            Assert.That(probe!.DestroyCount, Is.EqualTo(1));
            Assert.That(probe.DestroyThreadId, Is.EqualTo(ownerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A missing gate cannot open an initializing Root to updates.</summary>
    [Test]
    public void MissingInitializationGateFailsClosed()
    {
        TestRootUpdateProbe probe = this.root.Scene.AddChild<TestRootUpdateProbe>();
        this.root.BeginInitialization();
        this.root.Scene.RemoveComponent<RootInitializationGateComponent>();

        Assert.Throws<InvalidOperationException>(() => earlyUpdate(this.root));
        Assert.That(probe.EarlyCount, Is.Zero);
        Assert.That(probe.UpdateCount, Is.Zero);
    }

    /// <summary>A duplicate gate is rejected before changing the Root's initialization state.</summary>
    [Test]
    public void BeginInitializationRejectsExistingGateWithoutChangingState()
    {
        TestRootUpdateProbe probe = this.root.Scene.AddChild<TestRootUpdateProbe>();
        RootInitializationGateComponent gate = this.root.Scene.AddComponent<RootInitializationGateComponent>();

        Assert.Throws<InvalidOperationException>(() => this.root.BeginInitialization());
        Assert.That(this.root.InitializationState, Is.EqualTo(ERootInitializationState.Unmanaged));
        Assert.That(this.root.Scene.GetComponent<RootInitializationGateComponent>(), Is.SameAs(gate));
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(probe.UpdateCount, Is.Zero);

        this.root.Scene.RemoveComponent<RootInitializationGateComponent>();
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(probe.UpdateCount, Is.EqualTo(1));
    }

    /// <summary>A remounted gate starts with an empty system allowlist.</summary>
    [Test]
    public void RemountedInitializationGateDoesNotRetainAllowedSystems()
    {
        TestRootUpdateProbe probe = this.root.Scene.AddChild<TestRootUpdateProbe>();
        RootInitializationGateComponent first = this.root.Scene.AddComponent<RootInitializationGateComponent>();
        first.AllowSystem(typeof(TestRootUpdateProbeSystem));
        this.root.Scene.RemoveComponent<RootInitializationGateComponent>();
        this.root.Scene.AddComponent(first);

        earlyUpdate(this.root);
        update(this.root);
        Assert.That(probe.UpdateCount, Is.Zero);
    }
}
