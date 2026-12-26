using System.Reflection;
using System.Runtime.CompilerServices;
using Bliss.Core;
using ET;

namespace Bliss.Tests;

[NonParallelizable]
public class GameplayWorldLifecycleTests
{
    private const int ROOT_ID = 101;
    private const int ROOT_ZONE = 1;
    private const long GAMEPLAY_WORLD_ID = 202;
    private const long GAMEPLAY_WORLD_INSTANCE_ID = 10001;
    private const int LEVEL_SCENE_ID = 303;
    private const long LEVEL_SCENE_INSTANCE_ID = 10002;
    private const int FIRST_TEST_INSTANCE_ID = 20000;
    private const long INVALID_INSTANCE_ID = 0;
    private const int NESTED_LEVEL_CONFIG_ID = 404;
    private const int ROOT_LEVEL_CONFIG_ID = 405;
    private const long NESTED_LEVEL_ID = 406;
    private const long NESTED_CLIENT_SCENE_ID = 407;
    private const long FIRST_FRAME_TIME = 1000;
    private const long FIRST_LOGIC_TICK_TIME = 1050;
    private const int TEST_LOGIC_PRIORITY = 100;
    private const long IMMEDIATE_DELAY = 0;
    private const long NO_SERVER_TIME_OFFSET = 0;

    private TypeManager _typeManager;
    private EntitySystemManager _entitySystemManager;
    private Root _root;
    private int _nextInstanceId;

    public static List<string> ExecutionLog { get; } = new List<string>();

    [SetUp]
    public void SetUp()
    {
        ExecutionLog.Clear();
        _nextInstanceId = FIRST_TEST_INSTANCE_ID;
        TestLevelInitializationHandler.Fail = false;
        TestLevelInitializationHandler.CreateNested = false;
        TestLevelInitializationHandler.ParentDuringInitialization = null;
        TestLevelEnableHandler.EnableCount = 0;
        TestLevelEnableHandler.UpdateEntity = null;
        TestLevelEnableHandler.Fail = false;
        TestLevelEnableHandler.AddUpdateEntity = false;
        TestLevelStopEnableHandler.Fail = false;

        _typeManager = new TypeManager();
        _typeManager.Init(new List<Assembly>
        {
            typeof(Entity).Assembly,
            typeof(GameplayWorldLifecycleTests).Assembly,
        });
        _typeManager.Register();

        _entitySystemManager = new EntitySystemManager();
        _entitySystemManager.Init();
        _entitySystemManager.Register();
        _root = RootTestHelper.createManualRoot(ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(GameplayWorldLifecycleTests));
    }

    /// <summary>Manual fixture creation preserves caller state and binds lifecycle work to the current thread.</summary>
    [Test]
    public void ManualRootCreationPreservesCallerStateAndBindsOwner()
    {
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        Root root = RootTestHelper.createManualRoot(ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(RootTestHelper));
        try
        {
            Assert.That(root.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(root.SchedulingMode, Is.EqualTo(ERootSchedulingMode.MainThread));
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Unmanaged));
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
            Assert.That(SynchronizationContext.Current, Is.SameAs(previousContext));
        }
        finally
        {
            root.Dispose();
        }
    }

    [Test]
    public void LevelEntitiesEnterRootUpdateSchedulingOnlyAfterExplicitEnable()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        TestLevelEnableHandler.AddUpdateEntity = true;

        try
        {
            LogicScene levelScene = LevelSceneFactory.Create(
                gameplayWorld,
                gameplayWorld,
                ROOT_LEVEL_CONFIG_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();

            Assert.That(levelScene.GetComponent<LevelGameWorldComponent>().IsPrepared, Is.True);
            Assert.That(levelScene.GetComponent<LevelGameWorldComponent>().IsEnabled, Is.False);
            Assert.That(TestLevelEnableHandler.EnableCount, Is.Zero);

            _root.EarlyUpdate();
            _root.Update();

            Assert.That(ExecutionLog, Is.Empty);

            LevelSceneFactory.Enable(levelScene).GetAwaiter().GetResult();

            OrdinaryUpdateEntity entity = TestLevelEnableHandler.UpdateEntity
                ?? throw new InvalidOperationException("The enable handler did not create an update entity.");
            Assert.That(TestLevelEnableHandler.EnableCount, Is.EqualTo(1));
            Assert.That(levelScene.GetComponent<LevelGameWorldComponent>().IsEnabled, Is.True);

            ExecutionLog.Clear();
            _root.EarlyUpdate();
            _root.Update();

            Assert.That(ExecutionLog, Does.Contain($"rootUpdate:{entity.InstanceId}"));
        }
        finally
        {
            eventSystem.Dispose();
        }
    }

    [TearDown]
    public void TearDown()
    {
        _root?.Dispose();
        _entitySystemManager.Dispose();
        _typeManager.Dispose();
        TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
    }

    [Test]
    public void GeneralSceneFactoryRejectsLevelScenesWithoutAddingAChild()
    {
        Assert.Throws<InvalidOperationException>(() =>
            LogicSceneFactoryCore.CreateLogicScene(
                _root.Scene,
                LEVEL_SCENE_ID,
                LEVEL_SCENE_INSTANCE_ID,
                ELogicSceneType.Level,
                nameof(LEVEL_SCENE_ID)));

        Assert.That(_root.Scene.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
    }

    [Test]
    public void MissingLevelInitializationHandlerRemovesNewSceneAndReportsError()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Register();

        try
        {
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                LevelSceneFactory.Create(
                    gameplayWorld,
                    gameplayWorld,
                    LEVEL_SCENE_ID,
                    LEVEL_SCENE_ID,
                    nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain(nameof(Event_AfterCreateLevelScene)));
            Assert.That(gameplayWorld.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
        }
        finally
        {
            eventSystem.Dispose();
        }
    }

    [Test]
    public void LevelFactoryRejectsParentOutsideOwningWorldWithoutAddingScene()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));

        Assert.Throws<InvalidOperationException>(() =>
            LevelSceneFactory.Create(
                _root.Scene,
                gameplayWorld,
                LEVEL_SCENE_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult());

        Assert.That(_root.Scene.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
    }

    [Test]
    public void LevelInitializationFailurePropagatesAndRemovesScene()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        TestLevelInitializationHandler.Fail = true;

        try
        {
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                LevelSceneFactory.Create(
                    gameplayWorld,
                    gameplayWorld,
                    LEVEL_SCENE_ID,
                    LEVEL_SCENE_ID,
                    nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult());

            Assert.That(exception.Message, Is.EqualTo("level initialization failed"));
            Assert.That(gameplayWorld.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
        }
        finally
        {
            TestLevelInitializationHandler.Fail = false;
            eventSystem.Dispose();
        }
    }

    [Test]
    public void NestedLevelScenesRemainPreparedUntilTheRootEnablesTheWholeTree()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        TestLevelInitializationHandler.CreateNested = true;

        try
        {
            LogicScene rootLevel = LevelSceneFactory.Create(
                gameplayWorld,
                gameplayWorld,
                ROOT_LEVEL_CONFIG_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();
            LogicScene nestedLevel = rootLevel.GetChild<LogicScene>(NESTED_LEVEL_ID);

            Assert.That(nestedLevel, Is.Not.Null);
            Assert.That(rootLevel.GetComponent<LevelGameWorldComponent>().IsPrepared, Is.True);
            Assert.That(nestedLevel.GetComponent<LevelGameWorldComponent>().IsPrepared, Is.True);
            Assert.That(rootLevel.GetComponent<LevelGameWorldComponent>().IsEnabled, Is.False);
            Assert.That(nestedLevel.GetComponent<LevelGameWorldComponent>().IsEnabled, Is.False);
            Assert.That(nestedLevel.GetComponent<LevelGameWorldComponent>().GameplayWorld, Is.SameAs(gameplayWorld));

            Assert.Throws<InvalidOperationException>(
                () => LevelSceneFactory.Enable(nestedLevel).GetAwaiter().GetResult());
            Assert.That(nestedLevel.GetComponent<LevelGameWorldComponent>().IsPrepared, Is.True);

            LevelSceneFactory.Enable(rootLevel).GetAwaiter().GetResult();

            Assert.That(rootLevel.GetComponent<LevelGameWorldComponent>().IsEnabled, Is.True);
            Assert.That(nestedLevel.GetComponent<LevelGameWorldComponent>().IsEnabled, Is.True);
            Assert.That(TestLevelEnableHandler.EnableCount, Is.EqualTo(2));
            Assert.Throws<InvalidOperationException>(
                () => LevelSceneFactory.Enable(nestedLevel).GetAwaiter().GetResult());
            Assert.Throws<InvalidOperationException>(
                () => LevelSceneFactory.Create(
                    rootLevel,
                    gameplayWorld,
                    ROOT_LEVEL_CONFIG_ID,
                    NESTED_LEVEL_ID,
                    nameof(NESTED_LEVEL_ID)).GetAwaiter().GetResult());
            Assert.That(TestLevelEnableHandler.EnableCount, Is.EqualTo(2));
        }
        finally
        {
            TestLevelInitializationHandler.CreateNested = false;
            eventSystem.Dispose();
        }
    }

    [Test]
    public void FailedNestedEnableDestroysThePreparedTreeAndPreservesExistingWorldComponents()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        WorldMarkerComponent existingWorldMarker = gameplayWorld.AddComponent<WorldMarkerComponent>();
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        TestLevelInitializationHandler.CreateNested = true;
        TestLevelEnableHandler.Fail = true;
        TestLevelEnableHandler.AddUpdateEntity = true;

        try
        {
            LogicScene rootLevel = LevelSceneFactory.Create(
                gameplayWorld,
                gameplayWorld,
                ROOT_LEVEL_CONFIG_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => LevelSceneFactory.Enable(rootLevel).GetAwaiter().GetResult());

            Assert.That(exception.Message, Is.EqualTo("level enable failed"));
            Assert.That(gameplayWorld.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
            Assert.That(gameplayWorld.GetComponent<WorldMarkerComponent>(), Is.SameAs(existingWorldMarker));
            Assert.That(TestLevelEnableHandler.EnableCount, Is.EqualTo(1));
            _root.EarlyUpdate();
            _root.Update();
            Assert.That(ExecutionLog, Is.Empty);
        }
        finally
        {
            TestLevelInitializationHandler.CreateNested = false;
            TestLevelEnableHandler.Fail = false;
            TestLevelEnableHandler.AddUpdateEntity = false;
            eventSystem.Dispose();
        }
    }

    [Test]
    public void EnableCleanupFailurePreservesEnableErrorAndLogsCleanupError()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        TestLevelEnableHandler.Fail = true;
        TestLevelStopEnableHandler.Fail = true;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Log.Logger = logger;

        try
        {
            LogicScene levelScene = LevelSceneFactory.Create(
                gameplayWorld,
                gameplayWorld,
                ROOT_LEVEL_CONFIG_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => LevelSceneFactory.Enable(levelScene).GetAwaiter().GetResult());

            Assert.That(exception.Message, Is.EqualTo("level enable failed"));
            Assert.That(logger.Errors, Has.Count.EqualTo(1));
            StringAssert.Contains("level enable failed", logger.Errors[0]);
            StringAssert.Contains("level cleanup failed", logger.Errors[0]);
            Assert.That(gameplayWorld.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
        }
        finally
        {
            Log.Logger = previousLogger;
            TestLevelEnableHandler.Fail = false;
            TestLevelStopEnableHandler.Fail = false;
            eventSystem.Dispose();
        }
    }

    /// <summary>Preparation rejects direct LevelScene reparenting and cleans up the incomplete scene.</summary>
    [Test]
    public void LevelPreparationRejectsDirectSceneReparentAndCleansItUp()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        TestLevelInitializationHandler.ParentDuringInitialization = _root.Scene;

        try
        {
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                LevelSceneFactory.Create(
                    gameplayWorld,
                    gameplayWorld,
                    ROOT_LEVEL_CONFIG_ID,
                    LEVEL_SCENE_ID,
                    nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain("must use gameplay subtree migration"));
            Assert.That(gameplayWorld.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
            Assert.That(_root.Scene.GetChild<LogicScene>(LEVEL_SCENE_ID), Is.Null);
        }
        finally
        {
            TestLevelInitializationHandler.ParentDuringInitialization = null;
            eventSystem.Dispose();
        }
    }

    [Test]
    public void NestedLevelSceneRejectsConflictingGameplayWorld()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        GameplayWorld otherWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID + 1,
            GAMEPLAY_WORLD_INSTANCE_ID + 1,
            nameof(otherWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();

        try
        {
            LogicScene levelScene = LevelSceneFactory.Create(
                gameplayWorld,
                gameplayWorld,
                ROOT_LEVEL_CONFIG_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                LevelSceneFactory.Create(
                    levelScene,
                    otherWorld,
                    NESTED_LEVEL_CONFIG_ID,
                    NESTED_LEVEL_ID,
                    nameof(NESTED_LEVEL_ID)).GetAwaiter().GetResult());

            Assert.That(exception.Message, Does.Contain("share the same GameplayWorld"));
            Assert.That(levelScene.GetChild<LogicScene>(NESTED_LEVEL_ID), Is.Null);
        }
        finally
        {
            eventSystem.Dispose();
        }
    }

    /// <summary>Checks complete Root phase ordering with a real enabled LevelScene.</summary>
    [Test]
    public void RootRunsWorldPhasesInFixedSimulationOrderWithEnabledLevelScene()
    {
        TimeInfo.Instance.ServerMinusClientTime = FIRST_FRAME_TIME - TimeInfo.Instance.FrameTime;
        GameplayWorld world = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        try
        {
            LogicScene levelScene = LevelSceneFactory.Create(
                world, world, ROOT_LEVEL_CONFIG_ID, LEVEL_SCENE_ID, nameof(LEVEL_SCENE_ID))
                .GetAwaiter().GetResult();
            LevelSceneFactory.Enable(levelScene).GetAwaiter().GetResult();
            var entity = world.AddChild<UpdateGameplayEntity>();
            _root.Scene.AddChild<FirstGroupUpdateEntity>();
            world.Timer.ScheduleOnce(IMMEDIATE_DELAY, () => ExecutionLog.Add("timer"));
            world.LogicUpdate.Register(entity, "logic", TEST_LOGIC_PRIORITY, _ => ExecutionLog.Add("logic"));

            TimeInfo.Instance.ServerMinusClientTime = FIRST_LOGIC_TICK_TIME - TimeInfo.Instance.FrameTime;
            _root.EarlyUpdate();
            _root.Update();
            _root.LateUpdate();

            Assert.That(ExecutionLog, Is.EqualTo(new[]
            {
                $"gameplayEarly:{entity.InstanceId}",
                "timer",
                "logic",
                $"gameplayUpdate:{entity.InstanceId}",
                "rootFirstUpdate",
                $"gameplayLate:{entity.InstanceId}",
            }));
        }
        finally
        {
            eventSystem.Dispose();
        }
    }

    [Test]
    public void FactoryCreatesGameplayWorldWithRequestedIdentityAndParent()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));

        Assert.That(gameplayWorld, Is.TypeOf<GameplayWorld>());
        Assert.That(gameplayWorld.Parent, Is.SameAs(_root.Scene));
        Assert.That(gameplayWorld.Id, Is.EqualTo(GAMEPLAY_WORLD_ID));
        Assert.That(gameplayWorld.InstanceId, Is.EqualTo(GAMEPLAY_WORLD_INSTANCE_ID));
        Assert.That(gameplayWorld.SceneType, Is.EqualTo(ELogicSceneType.GameplayWorld));
        Assert.That(gameplayWorld.Name, Is.EqualTo(nameof(GameplayWorld)));
    }

    /// <summary>Checks that ordinary World phases do not depend on LevelScene enablement.</summary>
    [Test]
    public void RootPhasesForwardToGameplayWorldIndependentlyOfLevelSceneEnable()
    {
        GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
            _root.Scene,
            GAMEPLAY_WORLD_ID,
            GAMEPLAY_WORLD_INSTANCE_ID,
            nameof(GameplayWorld));
        var entity = gameplayWorld.AddChild<UpdateGameplayEntity>();
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();
        LogicScene levelScene = LevelSceneFactory.Create(
            gameplayWorld,
            gameplayWorld,
            ROOT_LEVEL_CONFIG_ID,
            LEVEL_SCENE_ID,
            nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();

        try
        {
            _root.EarlyUpdate();
            _root.Update();
            _root.LateUpdate();

            CollectionAssert.AreEqual(
                new[]
                {
                    $"gameplayEarly:{entity.InstanceId}",
                    $"gameplayUpdate:{entity.InstanceId}",
                    $"gameplayLate:{entity.InstanceId}",
                },
                ExecutionLog);

            LevelSceneFactory.Enable(levelScene).GetAwaiter().GetResult();
            ExecutionLog.Clear();
            _root.EarlyUpdate();
            _root.Update();
            _root.LateUpdate();

            CollectionAssert.AreEqual(
                new[]
                {
                    $"gameplayEarly:{entity.InstanceId}",
                    $"gameplayUpdate:{entity.InstanceId}",
                    $"gameplayLate:{entity.InstanceId}",
                },
                ExecutionLog);
        }
        finally
        {
            eventSystem.Dispose();
        }
    }

    [Test]
    public void GameplayEntityRegistrationOutsideGameplayWorldThrowsWithTypeDetails()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => _root.Scene.AddChild<UpdateGameplayEntity>());

        Assert.That(exception.Message, Does.Contain(typeof(UpdateGameplayEntity).FullName));
        Assert.That(exception.Message, Does.Contain(typeof(LogicScene).FullName));
    }

    [Test]
    public void OrdinaryEntityStillRunsThroughTheRootEntitySystem()
    {
        var entity = _root.Scene.AddChild<OrdinaryUpdateEntity>();

        _root.EarlyUpdate();
        _root.Update();

        CollectionAssert.AreEqual(new[] { $"rootUpdate:{entity.InstanceId}" }, ExecutionLog);
    }

    public class UpdateGameplayEntity : GamePlayEntity, IEarlyUpdate, IUpdate, ILateUpdate
    {
        public void SetInstanceId(long instanceId)
        {
            InstanceId = instanceId;
        }

        public void Invalidate()
        {
            InstanceId = INVALID_INSTANCE_ID;
        }
    }

    public class OrdinaryUpdateEntity : Entity, IUpdate
    {
    }

    /// <summary>Ordinary Root participant in the first Update group.</summary>
    public class FirstGroupUpdateEntity : Entity, IUpdate
    {
    }

    public class WorldMarkerComponent : Entity
    {
    }

    [Event(ELogicSceneType.Level)]
    public class TestLevelInitializationHandler : AEvent<LogicScene, Event_AfterCreateLevelScene>
    {
        public static bool Fail { get; set; }
        public static bool CreateNested { get; set; }
        public static Entity? ParentDuringInitialization { get; set; }

        protected override async ETTask Run(LogicScene scene, Event_AfterCreateLevelScene eventInfo)
        {
            if (Fail)
            {
                throw new InvalidOperationException("level initialization failed");
            }

            LevelGameWorldComponent association = scene.GetComponent<LevelGameWorldComponent>();
            if (ParentDuringInitialization != null)
            {
                scene.SetParent(ParentDuringInitialization);
            }

            if (CreateNested && eventInfo.LevelConfigId == ROOT_LEVEL_CONFIG_ID)
            {
                await LevelSceneFactory.Create(
                    scene,
                    association.GameplayWorld,
                    NESTED_LEVEL_CONFIG_ID,
                    NESTED_LEVEL_ID,
                    nameof(NESTED_LEVEL_ID));
            }

            await ETTask.CompletedTask;
        }
    }

    [Event(ELogicSceneType.Level)]
    public class TestLevelEnableHandler : AEvent<LogicScene, Event_EnableLevelScene>
    {
        public static int EnableCount { get; set; }
        public static OrdinaryUpdateEntity? UpdateEntity { get; set; }
        public static bool Fail { get; set; }
        public static bool AddUpdateEntity { get; set; }

        protected override async ETTask Run(LogicScene scene, Event_EnableLevelScene eventInfo)
        {
            EnableCount++;
            if (AddUpdateEntity)
            {
                UpdateEntity = scene.AddChild<OrdinaryUpdateEntity>();
            }

            if (Fail)
            {
                throw new InvalidOperationException("level enable failed");
            }

            await ETTask.CompletedTask;
        }
    }

    [Event(ELogicSceneType.Level)]
    public class TestLevelStopEnableHandler : AEvent<LogicScene, Event_StopEnableLevelScene>
    {
        public static bool Fail { get; set; }

        protected override async ETTask Run(LogicScene scene, Event_StopEnableLevelScene eventInfo)
        {
            if (Fail)
            {
                throw new InvalidOperationException("level cleanup failed");
            }

            await ETTask.CompletedTask;
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Errors { get; } = new List<string>();

        public void Trace(string message) { }
        public void Warning(string message) { }
        public void Info(string message) { }
        public void Debug(string message) { }
        public void Error(string message) => Errors.Add(message);
        public void Error(Exception exception) => Errors.Add(exception.ToString());

#if DOTNET
        public void Trace(ref DefaultInterpolatedStringHandler message) { }
        public void Warning(ref DefaultInterpolatedStringHandler message) { }
        public void Info(ref DefaultInterpolatedStringHandler message) { }
        public void Debug(ref DefaultInterpolatedStringHandler message) { }
        public void Error(ref DefaultInterpolatedStringHandler message) { }
#endif
    }

    [EntitySystem]
    public class EarlyGameplayEntitySystem : EarlyUpdateSystem<UpdateGameplayEntity>
    {
        protected override void EarlyUpdate(UpdateGameplayEntity entity)
        {
            ExecutionLog.Add($"gameplayEarly:{entity.InstanceId}");
        }
    }

    [EntitySystem]
    public class UpdateGameplayEntitySystem : UpdateSystem<UpdateGameplayEntity>
    {
        protected override void Update(UpdateGameplayEntity entity)
        {
            ExecutionLog.Add($"gameplayUpdate:{entity.InstanceId}");
        }
    }

    [EntitySystem]
    public class LateGameplayEntitySystem : LateUpdateSystem<UpdateGameplayEntity>
    {
        protected override void LateUpdate(UpdateGameplayEntity entity)
        {
            ExecutionLog.Add($"gameplayLate:{entity.InstanceId}");
        }
    }

    [EntitySystem]
    public class OrdinaryUpdateEntitySystem : UpdateSystem<OrdinaryUpdateEntity>
    {
        protected override void Update(OrdinaryUpdateEntity entity)
        {
            ExecutionLog.Add($"rootUpdate:{entity.InstanceId}");
        }
    }

    /// <summary>Records an ordinary update in the first Update group.</summary>
    [EntitySystem]
    public class FirstGroupUpdateEntitySystem : UpdateSystem<FirstGroupUpdateEntity>
    {
        /// <inheritdoc />
        public override ESystemUpdateGroup GetUpdateGroup() =>
            (ESystemUpdateGroup)SystemUpdateGroupRange.FIRST_UPDATE;

        protected override void Update(FirstGroupUpdateEntity entity)
        {
            ExecutionLog.Add("rootFirstUpdate");
        }
    }
}
