using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bliss;
using Bliss.CharacterControllers;
using Bliss.CharacterMovement;
using Bliss.Core;
using Bliss.Core.EventSystem;
using Bliss.Core.Network;
using Bliss.Gameplay.GameplayAbilitySystem;
using Bliss.Physics;
using Bliss.Server;
using Bliss.Timer;
using ET;
using MagicPhysX;
using MemoryPack;
using NUnit.Framework;
using Unity.Mathematics;
using static MagicPhysX.NativeMethods;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises Mover simulation through actual Root, World and LevelScene lifecycles.</summary>
[NonParallelizable]
public class MoverIntegrationTests
{
    private const int ROOT_ID = 101;
    private const int ROOT_ZONE = 1;
    private const long WORLD_ID = 202;
    private const long WORLD_INSTANCE_ID = 10001;
    private const int LEVEL_ID = 303;
    private const int DESTINATION_LEVEL_ID = 304;
    private const int NESTED_LEVEL_ID = 305;
    private const int MOVER_CONFIG_ID = 1;
    private const int UNIT_CONFIG_ID = 1;
    private const long TEST_UNIT_ID = 12001;
    private const long TEST_SCENE_ACTOR_ID = 12002;
    private const long TEST_SECOND_UNIT_ID = 12003;
    private const long TEST_THIRD_UNIT_ID = 12004;
    private const long FIRST_SHOOT_TIME = 11000;
    private const long SECOND_SHOOT_TIME = 21000;
    private const long THIRD_SHOOT_TIME = 31000;
    private const long BEFORE_FIRST_SHOOT_TIME = 10999;
    private const long UNUPDATED_VIEW_TIME = -1;
    private const int BULLET_CONFIG_ID = 1;
    private const long BULLET_ID = 404;
    private const long INITIAL_TIME = 1000;
    private const long AFTER_JUMP_GRACE_TIME = 1200;
    private const long FIRST_TICK_TIME = 1050;
    private const long DELAYED_TICK_TIME = 1500;
    private const long NO_SERVER_TIME_OFFSET = 0;
    private const float UNIT_AXIS = 1f;
    private const float ZERO_AXIS = 0f;
    private const float EXPECTED_FIRST_POSITION = 0.5f;
    private const float EXPECTED_SECOND_POSITION = 1f;
    private const float INITIAL_POSITION = 0f;
    private const float UNOBSERVED_POSITION = -1f;
    private const float POSITION_TOLERANCE = 0.0001f;
    private const float EXPECTED_DELTA_SECONDS = 0.05f;
    private const float NETWORK_MOVE_TIME = 0.1f;
    private const float RESIZED_CAPSULE_RADIUS = 0.75f;
    private const float RESIZED_CAPSULE_HEIGHT = 3f;
    private const float INITIAL_CAPSULE_HEIGHT = 2f;
    private const float RAYCAST_DISTANCE = 10f;
    private const float RAYCAST_ORIGIN_X = -5f;
    private const float BULLET_QUERY_RADIUS = 0.5f;
    private const float IGNORED_UNIT_POSITION = 0.5f;
    private const float TARGET_UNIT_POSITION = 3f;
    private const float PATH_COLLISION_TARGET_POSITION = 1.25f;
    private const float BULLET_QUERY_DISTANCE = 4f;
    private const long EXPIRED_LIFETIME_MILLISECONDS = 0;
    private const int ALL_PHYSICS_LAYERS = -1;
    private const int FIRST_SIMULATION_COUNT = 1;
    private const int FIRST_INDEX = 0;
    private const int SECOND_SIMULATION_COUNT = 2;
    private const int NO_REGISTRATIONS = 0;
    private const int SINGLE_REGISTRATION = 1;
    private const int TWO_REGISTRATIONS = 2;
    private const long ELAPSED_INTERPOLATION_MILLISECONDS = 1000;
    private const float PHYSICS_INITIAL_HEIGHT = 10f;
    private const float PHYSICS_IDENTITY_W = 1f;
    private const float PHYSICS_FIRST_TICK_VELOCITY = -0.49f;
    private const float PHYSICS_SECOND_TICK_VELOCITY = -0.98f;
    private const long NEXT_DELAYED_TICK_TIME = 1550;
    private const int FIRST_MANAGED_ROOT_ID = 501;
    private const int SECOND_MANAGED_ROOT_ID = 502;
    private const int CHILD_ROOT_ID = 503;
    private const int FIRST_GENERATED_ROOT_ID = 10000001;
    private const long HEALTHY_WORLD_ID = 504;
    private const long HEALTHY_WORLD_INSTANCE_ID = 10002;
    private const int SUPPRESS_INFO_LOG_LEVEL = 4;
    private const long FAULTED_WORLD_TIMER_INTERVAL = 200;
    private const int MESSAGE_TEST_TIMEOUT_SECONDS = 3;
    private const int GATEWAY_TEST_TIMEOUT_SECONDS = 4;
    private const int MAX_MESSAGES_PER_FETCH = 1000;
    private const int MESSAGE_TEST_RPC_TIMEOUT_MILLISECONDS = 3000;
    private const int MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS = 1;
    private const int FATAL_PUBLICATION_LOCK_TEST_WAIT_MILLISECONDS = 50;
    private const int FATAL_CANCELLATION_GRACE_TEST_MARGIN_MILLISECONDS = 50;
    private static readonly float3 moveDirection = new float3(UNIT_AXIS, ZERO_AXIS, ZERO_AXIS);
    private static readonly Action<Entity, float> recordLogicCallback = recordLogicUpdate;
    private static readonly ConstructorInfo rootConstructor =
        typeof(Root).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(int), typeof(int), typeof(ELogicSceneType), typeof(string) }, null)
        ?? throw new InvalidOperationException("Root constructor was not found.");
    private static readonly MethodInfo registerSingleton =
        typeof(ASingleton).GetMethod("Register", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Singleton registration method was not found.");
    private static readonly PropertyInfo frameTime =
        typeof(TimeInfo).GetProperty(nameof(TimeInfo.FrameTime))
        ?? throw new InvalidOperationException("TimeInfo.FrameTime was not found.");
    private static readonly Action<Root> earlyUpdate =
        (typeof(Root).GetMethod("EarlyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.EarlyUpdate was not found."))
        .CreateDelegate<Action<Root>>();
    private static readonly Action<Root> update =
        (typeof(Root).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.Update was not found."))
        .CreateDelegate<Action<Root>>();
    private static readonly Action<Root> lateUpdate =
        (typeof(Root).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.LateUpdate was not found."))
        .CreateDelegate<Action<Root>>();
    private static readonly Action<RootManager> rootManagerEarlyUpdate =
        (typeof(RootManager).GetMethod("EarlyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager.EarlyUpdate was not found."))
        .CreateDelegate<Action<RootManager>>();
    private static readonly Action<RootManager> rootManagerUpdate =
        (typeof(RootManager).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager.Update was not found."))
        .CreateDelegate<Action<RootManager>>();

    private TypeManager typeManager = null!;
    private EntitySystemManager entitySystemManager = null!;
    private EventSystem eventSystem = null!;
    private ConfigManager configManager = null!;
    private MoverHandlerManager handlerManager = null!;
    private Root root = null!;
    private GameplayWorld world = null!;
    private LogicScene level = null!;
    private string previousDirectory = null!;

    /// <summary>Creates production registries and a LevelScene without external physics resources.</summary>
    [SetUp]
    public void SetUp()
    {
        this.previousDirectory = Directory.GetCurrentDirectory();
        string directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "ServerRes", "Configs")))
        {
            directory = Directory.GetParent(directory)?.FullName
                ?? throw new InvalidOperationException("ServerRes/Configs was not found.");
        }

        Directory.SetCurrentDirectory(Path.Combine(directory, "Server"));
        this.typeManager = new TypeManager();
        this.typeManager.Init(new List<Assembly>
        {
            typeof(Entity).Assembly,
            typeof(GameplayWorld).Assembly,
            typeof(MoverComponentSystem).Assembly,
            typeof(MoverIntegrationTests).Assembly,
        });
        // The server handlers require external physics assets; the fixture supplies empty Level resource handlers.
        this.typeManager.GetTypes(typeof(EventAttribute)).Remove(typeof(EventHandler_AfterCreateLevelScene_Server));
        this.typeManager.GetTypes(typeof(EventAttribute)).Remove(typeof(EventHandler_EnableLevelScene_Server));
        this.typeManager.GetTypes(typeof(EventAttribute)).Remove(typeof(GameplayEventHandler_ShootBullet_Server));
        registerSingleton.Invoke(this.typeManager, null);
        MongoRegister.Init();
        this.entitySystemManager = new EntitySystemManager();
        this.entitySystemManager.Init();
        registerSingleton.Invoke(this.entitySystemManager, null);
        this.eventSystem = new EventSystem();
        this.eventSystem.Init();
        registerSingleton.Invoke(this.eventSystem, null);
        RecordShot.Count = 0;
        this.configManager = new ConfigManager();
        this.configManager.Init();
        registerSingleton.Invoke(this.configManager, null);
        this.handlerManager = new MoverHandlerManager();
        this.handlerManager.Init();
        registerSingleton.Invoke(this.handlerManager, null);
        setServerTime(INITIAL_TIME);
        this.root = (Root)rootConstructor.Invoke(new object[]
            { ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(MoverIntegrationTests) });
        this.root.Scene.AddComponent<TimerComponent>();
        this.world = GameplayWorldFactory.Create(
            this.root.Scene, WORLD_ID, WORLD_INSTANCE_ID, nameof(GameplayWorld));
        this.level = LevelSceneFactory.Create(
            this.world, this.world, LEVEL_ID, LEVEL_ID, nameof(LEVEL_ID)).GetAwaiter().GetResult();
    }

    /// <summary>Releases production registries and restores the working directory.</summary>
    [TearDown]
    public void TearDown()
    {
        this.root?.Dispose();
        this.handlerManager?.Dispose();
        this.configManager?.Dispose();
        this.eventSystem?.Dispose();
        this.entitySystemManager?.Dispose();
        this.typeManager?.Dispose();
        TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
        Directory.SetCurrentDirectory(this.previousDirectory);
    }

    /// <summary>A minimally created Unit and its dedicated layer belong to the owning World.</summary>
    [Test]
    public void MinimalLevelUnitUsesGameplayWorldOwnership()
    {
        UnitManager manager = this.world.AddComponent<UnitManager>();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        GameplayLayer layer = unit.GetComponent<GameplayLayer>();
        Assert.That(typeof(GamePlayEntity).IsInstanceOfType(unit), Is.True);
        Assert.That(typeof(GamePlayEntity).IsInstanceOfType(layer), Is.True);
        Assert.That(unit.GetLevelGameplayWorld(), Is.SameAs(this.world));
        Assert.That(layer.GetLevelGameplayWorld(), Is.SameAs(this.world));
        Assert.That(manager.DicEntityId2Unit.ContainsKey(TEST_UNIT_ID), Is.True);
        Assert.That(typeof(GamePlayEntity).IsInstanceOfType(unit.GetComponent<TransformComponent>()), Is.False);
        Assert.That(typeof(GamePlayEntity).IsInstanceOfType(unit.GetComponent<NetRoleComponent>()), Is.False);
        unit.Dispose();
        Assert.That(unit.IsDisposed, Is.True);
        Assert.That(layer.IsDisposed, Is.True);
        Assert.That(manager.DicEntityId2Unit, Is.Empty);
    }

    /// <summary>Realm preserves Gate token errors instead of returning an unusable successful login.</summary>
    [TestCase(ErrorCode.ERR_ROOT_NOT_READY)]
    [TestCase(ErrorCode.ERR_TASK_ABORTED)]
    [TestCase(ErrorCode.ERR_Success)]
    public void RealmLoginPreservesGateTokenResult(int error)
    {
        MethodInfo copyGateResult = typeof(MessageHandler_C2R_Login).GetMethod(
            "copyGateResult", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Realm login response mapping was not found.");
        G2R_LoginTokenResponse gateResponse = new G2R_LoginTokenResponse
        {
            Error = error,
            Message = "gate-result",
            Token = 123,
        };
        R2C_Login response = new R2C_Login();
        copyGateResult.Invoke(null, new object[] { gateResponse, response, "127.0.0.1:30301" });
        Assert.That(response.Error, Is.EqualTo(error));
        Assert.That(response.Message, Is.EqualTo("gate-result"));
        Assert.That(response.GateToken, Is.EqualTo(error == ErrorCode.ERR_Success ? 123 : 0));
        Assert.That(response.GateAddress, error == ErrorCode.ERR_Success
            ? Is.EqualTo("127.0.0.1:30301") : Is.Null.Or.Empty);
    }

    /// <summary>Gate preflight accepts only an explicit successful Map Root response.</summary>
    [TestCase(ErrorCode.ERR_Success, true)]
    [TestCase(ErrorCode.ERR_ROOT_NOT_READY, false)]
    [TestCase(ErrorCode.ERR_NOT_FOUND_MAP, false)]
    [TestCase(ErrorCode.ERR_RPC_FAIL, false)]
    public void MapPreflightClassificationPreservesExternalError(int preflightError, bool succeeds)
    {
        G2M_MapRootPreflightResponse preflight = new G2M_MapRootPreflightResponse
        {
            Error = preflightError,
        };

        bool success = MapTransferHelper.TryGetSuccessfulPreflight(preflight, out int error);

        Assert.That(success, Is.EqualTo(succeeds));
        Assert.That(error, Is.EqualTo(preflightError));
    }

    /// <summary>Missing or mismatched Map preflight responses are protocol failures, not retries.</summary>
    [Test]
    public void UnexpectedMapPreflightResponseIsNotRootNotReady()
    {
        IResponse unexpected = new ObjectAddResponse();

        bool success = MapTransferHelper.TryGetSuccessfulPreflight(unexpected, out int error);

        Assert.That(success, Is.False);
        Assert.That(error, Is.EqualTo(ErrorCode.ERR_RPC_FAIL));
    }

    /// <summary>Core's server assembly has no runtime references to Model or Logic.</summary>
    [Test]
    public void CoreAssemblyDoesNotReferenceGameplayAssemblies()
    {
        string modelName = typeof(GameplayWorld).Assembly.GetName().Name!;
        string logicName = typeof(GameplaySubtreeMigration).Assembly.GetName().Name!;
        foreach (AssemblyName reference in typeof(Entity).Assembly.GetReferencedAssemblies())
        {
            Assert.That(reference.Name, Is.Not.EqualTo(modelName).And.Not.EqualTo(logicName));
        }
    }

    /// <summary>A live gameplay subtree can move to another LevelScene without changing its GameplayWorld.</summary>
    [Test]
    public void GameplaySubtreeMigratesBetweenLevelScenes()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        GameplayLayer layer = unit.GetComponent<GameplayLayer>();

        GameplaySubtreeMigration.MigrateAsync(unit, destination).GetAwaiter().GetResult();

        Assert.That(unit.Parent, Is.SameAs(destination));
        Assert.That(unit.Scene(), Is.SameAs(destination));
        Assert.That(layer.Scene(), Is.SameAs(destination));
        Assert.That(unit.GetLevelGameplayWorld(), Is.SameAs(this.world));
        Assert.That(this.level.GetChild<Unit>(TEST_UNIT_ID), Is.Null);
        Assert.That(destination.GetChild<Unit>(TEST_UNIT_ID), Is.SameAs(unit));
    }

    /// <summary>A request made during a fixed tick takes effect only after that tick finishes.</summary>
    [Test]
    public void GameplaySubtreeMigrationWaitsUntilAfterLogicUpdate()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationWaitsUntilAfterLogicUpdate),
            GameplayWorldLogicPriority.MOVEMENT, observer.Request);
        this.world.LogicUpdate.Register(unit, nameof(MigrationTickObserver.Observe),
            GameplayWorldLogicPriority.PHYSICS, observer.Observe);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.That(observer.PendingDuringRequest, Is.True);
        Assert.That(observer.SceneDuringLaterCallback, Is.SameAs(this.level));
        Assert.That(observer.Task.IsCompleted, Is.True);
        observer.Task.GetResult();
        Assert.That(unit.Scene(), Is.SameAs(destination));
    }

    /// <summary>A second request for an overlapping subtree fails while the first is queued.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsOverlappingRequests()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationRejectsOverlappingRequests),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestTwice);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        observer.Task.GetResult();
        Assert.Throws<InvalidOperationException>(observer.SecondTask.GetResult);
        Assert.That(unit.Scene(), Is.SameAs(destination));
    }

    /// <summary>A pending ancestor migration prevents a simultaneous request for its child.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsOverlappingDescendant()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        TestCargo child = unit.AddChild<TestCargo>();
        MigrationTickObserver observer = new MigrationTickObserver(destination, child);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationRejectsOverlappingDescendant),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestOverlappingDescendant);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        observer.Task.GetResult();
        Assert.Throws<InvalidOperationException>(observer.SecondTask.GetResult);
        Assert.That(child.Parent, Is.SameAs(unit));
        Assert.That(child.Scene(), Is.SameAs(destination));
    }

    /// <summary>Requests that become overlapping before execution both fail without moving either subtree.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsRequestsThatBecomeOverlapping()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit first = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        Unit second = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_SECOND_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination, second);
        this.world.LogicUpdate.Register(first, nameof(GameplaySubtreeMigrationRejectsRequestsThatBecomeOverlapping),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenOverlap);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.Throws<InvalidOperationException>(observer.Task.GetResult);
        Assert.Throws<InvalidOperationException>(observer.SecondTask.GetResult);
        Assert.That(first.Scene(), Is.SameAs(this.level));
        Assert.That(second.Scene(), Is.SameAs(this.level));
        Assert.That(second.Parent, Is.SameAs(first));
    }

    /// <summary>A completion callback cannot make later queued subtrees overlap and migrate together.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsOverlapCreatedByCompletionCallback()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        TestCargo first = this.level.AddChildWithId<TestCargo>(TEST_UNIT_ID);
        TestCargo second = this.level.AddChildWithId<TestCargo>(TEST_SECOND_UNIT_ID);
        TestCargo third = this.level.AddChildWithId<TestCargo>(TEST_THIRD_UNIT_ID);
        MigrationTickObserver observer = new MigrationTickObserver(destination, second, third);
        this.world.LogicUpdate.Register(first, nameof(GameplaySubtreeMigrationRejectsOverlapCreatedByCompletionCallback),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenOverlapFromCompletion);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        observer.Task.GetResult();
        Assert.Throws<InvalidOperationException>(observer.SecondTask.GetResult);
        Assert.Throws<InvalidOperationException>(observer.ThirdTask.GetResult);
        Assert.That(first.Scene(), Is.SameAs(destination));
        Assert.That(second.Scene(), Is.SameAs(this.level));
        Assert.That(third.Scene(), Is.SameAs(this.level));
        Assert.That(second.Parent, Is.SameAs(third));
    }

    /// <summary>A same-scene reparent cannot create a cycle that would make migration traversal unsafe.</summary>
    [Test]
    public void GameplaySubtreeRejectsReparentingUnderItsDescendant()
    {
        TestCargo parent = this.level.AddChild<TestCargo>();
        TestCargo child = parent.AddChild<TestCargo>();
        try
        {
            Assert.Throws<InvalidOperationException>(() => parent.Parent = child);
            Assert.That(parent.Parent, Is.SameAs(this.level));
            Assert.That(child.Parent, Is.SameAs(parent));
        }
        finally
        {
            if (ReferenceEquals(parent.Parent, child))
            {
                parent.Parent = this.level;
            }
        }
    }

    /// <summary>A destroy callback cannot migrate a sibling out of an ancestor being disposed.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsDisposingAncestor()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        TestCargo parent = this.level.AddChild<TestCargo>();
        MigrationOnDestroy trigger = parent.AddChildWithId<MigrationOnDestroy>(TEST_UNIT_ID);
        TestCargo sibling = parent.AddChildWithId<TestCargo>(TEST_SECOND_UNIT_ID);
        trigger.Sibling = sibling;
        trigger.Destination = destination;

        Assert.DoesNotThrow(parent.Dispose);

        Assert.That(trigger.Task, Is.Not.Null);
        Assert.Throws<InvalidOperationException>(trigger.Task!.GetResult);
        Assert.That(sibling.IsDisposed, Is.True);
        Assert.That(destination.GetChild<TestCargo>(TEST_SECOND_UNIT_ID), Is.Null);
    }

    /// <summary>A subtree cannot migrate when its child collection disagrees with the child's parent.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsInconsistentDescendant()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        TestCargo subtree = this.level.AddChildWithId<TestCargo>(TEST_UNIT_ID);
        TestCargo sibling = this.level.AddChildWithId<TestCargo>(TEST_SECOND_UNIT_ID);
        subtree.Children.Add(sibling.Id, sibling);

        try
        {
            Assert.Throws<InvalidOperationException>(
                () => GameplaySubtreeMigration.MigrateAsync(subtree, destination).GetAwaiter().GetResult());
            Assert.That(subtree.Scene(), Is.SameAs(this.level));
            Assert.That(sibling.Scene(), Is.SameAs(this.level));
        }
        finally
        {
            subtree.Children.Remove(sibling.Id);
        }
    }

    /// <summary>A completion callback cannot migrate another subtree while its earlier request is queued.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsOverlapFromCompletionCallback()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit first = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        Unit second = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_SECOND_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination, second);
        this.world.LogicUpdate.Register(first, nameof(GameplaySubtreeMigrationRejectsOverlapFromCompletionCallback),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestWithCompletionOverlap);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        observer.Task.GetResult();
        observer.SecondTask.GetResult();
        Assert.Throws<InvalidOperationException>(observer.ThirdTask.GetResult);
        Assert.That(second.Scene(), Is.SameAs(destination));
    }

    /// <summary>A throwing completion callback cannot leave later queued requests unresolved.</summary>
    [Test]
    public void GameplaySubtreeMigrationCompletesRemainingRequestsWhenCallbackThrows()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit first = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        Unit second = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_SECOND_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination, second);
        this.world.LogicUpdate.Register(first, nameof(GameplaySubtreeMigrationCompletesRemainingRequestsWhenCallbackThrows),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestWithThrowingContinuation);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        Exception exception = Assert.Throws<Exception>(() => update(this.root));

        Assert.That(observer.SecondTask.IsCompleted, Is.True);
        Assert.That(exception.InnerException, Is.TypeOf<InvalidOperationException>());
        Assert.Throws<OperationCanceledException>(observer.SecondTask.GetResult);
        Assert.That(second.Scene(), Is.SameAs(this.level));
    }

    /// <summary>A queued request fails without moving its subtree if the target LevelScene is destroyed.</summary>
    [Test]
    public void GameplaySubtreeMigrationFailsWhenTargetIsDestroyed()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationFailsWhenTargetIsDestroyed),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenDestroyTarget);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.Throws<InvalidOperationException>(observer.Task.GetResult);
        Assert.That(unit.Parent, Is.SameAs(this.level));
        Assert.That(unit.Scene(), Is.SameAs(this.level));
    }

    /// <summary>A queued request is canceled if its source LevelScene is destroyed during the tick.</summary>
    [Test]
    public void GameplaySubtreeMigrationCancelsWhenSourceIsDestroyed()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationCancelsWhenSourceIsDestroyed),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenDestroySource);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.Throws<OperationCanceledException>(observer.Task.GetResult);
        Assert.That(destination.GetChild<Unit>(TEST_UNIT_ID), Is.Null);
    }

    /// <summary>Destroying the World cancels a migration queued during its fixed tick.</summary>
    [Test]
    public void GameplaySubtreeMigrationCancelsWhenWorldIsDestroyed()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationCancelsWhenWorldIsDestroyed),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenDestroyWorld);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.Throws<OperationCanceledException>(observer.Task.GetResult);
    }

    /// <summary>A throwing cancellation continuation cannot prevent World and scene disposal.</summary>
    [Test]
    public void GameplayWorldDisposesWhenMigrationCancellationContinuationThrows()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit,
            nameof(GameplayWorldDisposesWhenMigrationCancellationContinuationThrows),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenDestroyWorldWithThrowingContinuation);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        Assert.Throws<Exception>(() => update(this.root));

        Assert.Throws<OperationCanceledException>(observer.Task.GetResult);
        Assert.That(this.world.IsDisposed, Is.True);
        Assert.That(this.level.IsDisposed, Is.True);
        Assert.That(destination.IsDisposed, Is.True);
    }

    /// <summary>A failed fixed tick cancels queued migration without moving the subtree.</summary>
    [Test]
    public void GameplaySubtreeMigrationCancelsWhenLogicUpdateFails()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationTickObserver observer = new MigrationTickObserver(destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationCancelsWhenLogicUpdateFails),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenFailTick);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        Assert.Throws<Exception>(() => update(this.root));

        Assert.Throws<OperationCanceledException>(observer.Task.GetResult);
        Assert.That(unit.Parent, Is.SameAs(this.level));
        Assert.That(unit.Scene(), Is.SameAs(this.level));
    }

    /// <summary>A character's PhysX body and collider move to the destination LevelScene with the Unit.</summary>
    [Test]
    public void GameplaySubtreeMigrationMovesCharacterPhysics()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalScene sourcePhysics = this.createBulletTestServices();
            LogicScene destination = LevelSceneFactory.Create(
                this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
                .GetAwaiter().GetResult();
            PhysicalScene destinationPhysics = destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
                this.root.Scene.GetComponent<PhysicalWorldComponent>());
            Unit unit = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);

            GameplaySubtreeMigration.MigrateAsync(unit, destination).GetAwaiter().GetResult();

            float3 origin = new float3(RAYCAST_ORIGIN_X, UNIT_AXIS, ZERO_AXIS);
            Assert.That(sourcePhysics.Raycast(origin, moveDirection, RAYCAST_DISTANCE,
                GameplayLayerMask.UnitMask, out _), Is.False);
            Assert.That(destinationPhysics.Raycast(origin, moveDirection, RAYCAST_DISTANCE,
                GameplayLayerMask.UnitMask, out GameplayRaycastHit hit), Is.True);
            Assert.That(((GameplayCollider)hit.Collider).AttachedRigidbody.Parent, Is.SameAs(unit));
            unit.Dispose();
            Assert.That(destinationPhysics.Raycast(origin, moveDirection, RAYCAST_DISTANCE,
                GameplayLayerMask.UnitMask, out _), Is.False);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A missing destination physical scene rejects migration and leaves the original body queryable.</summary>
    [Test]
    public void GameplaySubtreeMigrationKeepsPhysicsWhenTargetResourcesAreMissing()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalScene sourcePhysics = this.createBulletTestServices();
            LogicScene destination = LevelSceneFactory.Create(
                this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
                .GetAwaiter().GetResult();
            Unit unit = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);

            Assert.Throws<InvalidOperationException>(
                () => GameplaySubtreeMigration.MigrateAsync(unit, destination).GetAwaiter().GetResult());

            Assert.That(unit.Parent, Is.SameAs(this.level));
            Assert.That(unit.Scene(), Is.SameAs(this.level));
            Assert.That(sourcePhysics.Raycast(new float3(RAYCAST_ORIGIN_X, UNIT_AXIS, ZERO_AXIS),
                moveDirection, RAYCAST_DISTANCE, GameplayLayerMask.UnitMask, out GameplayRaycastHit hit), Is.True);
            Assert.That(((GameplayCollider)hit.Collider).AttachedRigidbody.Parent, Is.SameAs(unit));
            Assert.That(destination.GetChild<Unit>(TEST_UNIT_ID), Is.Null);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A collider cannot migrate without its attached body, and remains queryable in the source.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsPartialRigidbody()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalScene sourcePhysics = this.createBulletTestServices();
            LogicScene destination = LevelSceneFactory.Create(
                this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
                .GetAwaiter().GetResult();
            destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
                this.root.Scene.GetComponent<PhysicalWorldComponent>());
            Unit unit = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            GameplayCapsuleCollider capsule =
                unit.GetComponent<CharacterController>().KinematicCharacterComponent.Capsule;

            Assert.Throws<InvalidOperationException>(
                () => GameplaySubtreeMigration.MigrateAsync(capsule, destination).GetAwaiter().GetResult());

            Assert.That(capsule.Parent, Is.SameAs(unit));
            Assert.That(capsule.Scene(), Is.SameAs(this.level));
            Assert.That(sourcePhysics.Raycast(new float3(RAYCAST_ORIGIN_X, UNIT_AXIS, ZERO_AXIS),
                moveDirection, RAYCAST_DISTANCE, GameplayLayerMask.UnitMask, out GameplayRaycastHit hit), Is.True);
            Assert.That((GameplayCollider)hit.Collider, Is.SameAs(capsule));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A duplicate destination identifier leaves both original Units in their respective scenes.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsDuplicateDestinationChild()
    {
        this.createBulletTestServices();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit sourceUnit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        TestCargo existing = destination.AddChildWithId<TestCargo>(TEST_UNIT_ID);

        Assert.Throws<InvalidOperationException>(
            () => GameplaySubtreeMigration.MigrateAsync(sourceUnit, destination).GetAwaiter().GetResult());

        Assert.That(sourceUnit.Parent, Is.SameAs(this.level));
        Assert.That(sourceUnit.Scene(), Is.SameAs(this.level));
        Assert.That(destination.GetChild<TestCargo>(TEST_UNIT_ID), Is.SameAs(existing));
    }

    /// <summary>A subtree cannot migrate into a LevelScene belonging to another GameplayWorld.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsAnotherWorld()
    {
        this.createBulletTestServices();
        GameplayWorld otherWorld = GameplayWorldFactory.Create(
            this.root.Scene, HEALTHY_WORLD_ID, HEALTHY_WORLD_INSTANCE_ID, nameof(HEALTHY_WORLD_ID));
        LogicScene destination = LevelSceneFactory.Create(
            otherWorld, otherWorld, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);

        Assert.Throws<InvalidOperationException>(
            () => GameplaySubtreeMigration.MigrateAsync(unit, destination).GetAwaiter().GetResult());
        Assert.That(unit.Parent, Is.SameAs(this.level));
        Assert.That(unit.GetLevelGameplayWorld(), Is.SameAs(this.world));
        Assert.That(destination.GetChild<Unit>(TEST_UNIT_ID), Is.Null);
    }

    /// <summary>A queued request cannot apply after its scenes change their associated World.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsWorldChangedWhileQueued()
    {
        this.createBulletTestServices();
        GameplayWorld otherWorld = GameplayWorldFactory.Create(
            this.root.Scene, HEALTHY_WORLD_ID, HEALTHY_WORLD_INSTANCE_ID, nameof(HEALTHY_WORLD_ID));
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        MigrationWorldMutationObserver observer = new MigrationWorldMutationObserver(
            this.world, otherWorld, this.level, destination);
        this.world.LogicUpdate.Register(unit, nameof(GameplaySubtreeMigrationRejectsWorldChangedWhileQueued),
            GameplayWorldLogicPriority.MOVEMENT, observer.RequestThenChangeWorld);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.Throws<InvalidOperationException>(observer.Task.GetResult);
        Assert.That(unit.Parent, Is.SameAs(this.level));
        Assert.That(unit.Scene(), Is.SameAs(this.level));
    }

    /// <summary>A mounted nested LevelScene cannot bypass the migration boundary through Parent.</summary>
    [Test]
    public void DirectNestedLevelSceneReparentIsRejected()
    {
        LogicScene nested = LevelSceneFactory.Create(
            this.level, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();

        Assert.Throws<InvalidOperationException>(() => nested.Parent = this.world);
        Assert.That(nested.Parent, Is.SameAs(this.level));
    }

    /// <summary>Reattaching a mounted gameplay component cannot bypass the migration entry point.</summary>
    [Test]
    public void DirectGameplayComponentReparentIsRejected()
    {
        this.createBulletTestServices();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        GameplayLayer layer = unit.GetComponent<GameplayLayer>();
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        TestCargo target = destination.AddChild<TestCargo>();

        Assert.Throws<InvalidOperationException>(() => target.AddComponent(layer));
        Assert.That(layer.Parent, Is.SameAs(unit));
        Assert.That(layer.Scene(), Is.SameAs(this.level));
        Assert.That(unit.GetComponent<GameplayLayer>(), Is.SameAs(layer));
    }

    /// <summary>A destination inside the subtree is rejected without creating a hierarchy cycle.</summary>
    [Test]
    public void GameplaySubtreeMigrationRejectsDescendantDestination()
    {
        this.createBulletTestServices();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        LogicScene nested = LevelSceneFactory.Create(
            unit, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        nested.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());

        Assert.Throws<InvalidOperationException>(
            () => GameplaySubtreeMigration.MigrateAsync(unit, nested).GetAwaiter().GetResult());
        Assert.That(unit.Parent, Is.SameAs(this.level));
        Assert.That(nested.Parent, Is.SameAs(unit));
    }

    /// <summary>Migrating an outer subtree preserves nested LevelScene ownership and its entities.</summary>
    [Test]
    public void GameplaySubtreeMigrationStopsAtNestedLevelScene()
    {
        this.createBulletTestServices();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        LogicScene nested = LevelSceneFactory.Create(
            unit, this.world, NESTED_LEVEL_ID, NESTED_LEVEL_ID, nameof(NESTED_LEVEL_ID))
            .GetAwaiter().GetResult();
        Unit nestedUnit = UnitHelper.CreateMinimalUnit(nested, UNIT_CONFIG_ID, TEST_SECOND_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        LogicScene destination = LevelSceneFactory.Create(
            this.world, this.world, DESTINATION_LEVEL_ID, DESTINATION_LEVEL_ID, nameof(DESTINATION_LEVEL_ID))
            .GetAwaiter().GetResult();
        destination.AddComponent<PhysicalScene, PhysicalWorldComponent>(
            this.root.Scene.GetComponent<PhysicalWorldComponent>());

        GameplaySubtreeMigration.MigrateAsync(unit, destination).GetAwaiter().GetResult();

        Assert.That(unit.Scene(), Is.SameAs(destination));
        Assert.That(nested.Parent, Is.SameAs(unit));
        Assert.That(nested.Scene(), Is.SameAs(nested));
        Assert.That(nestedUnit.Scene(), Is.SameAs(nested));
        Assert.That(nested.GetComponent<LevelGameWorldComponent>().GameplayWorld, Is.SameAs(this.world));
    }

    /// <summary>A dedicated movement component advances once per World tick without a Controller update.</summary>
    [Test]
    public void CharacterMovementUsesWorldFixedTicks()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.SimulatedProxy, ENetRole.Authority, float3.zero, quaternion.identity);
        CharacterMovementComponent movement = unit.AddComponent<CharacterMovementComponent>();
        Assert.That(typeof(GamePlayEntity).IsInstanceOfType(movement), Is.True);

        earlyUpdate(this.root);
        update(this.root);
        Assert.That(movement.LogicTimeStamp, Is.Zero);

        setServerTime(FIRST_TICK_TIME);
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(movement.LogicTimeStamp, Is.EqualTo(GameplayWorldLogicUpdate.STEP_MILLISECONDS));

        update(this.root);
        Assert.That(movement.LogicTimeStamp, Is.EqualTo(GameplayWorldLogicUpdate.STEP_MILLISECONDS));
        unit.Dispose();
        setServerTime(DELAYED_TICK_TIME);
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(movement.IsDisposed, Is.True);
    }

    /// <summary>Input is collected independently each frame and retains a buffered jump until the tick.</summary>
    [Test]
    public void InputPipelineSamplesEachEarlyUpdateAndRetainsJump()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.AutonomousProxy, ENetRole.Authority, float3.zero, quaternion.identity);
        InputIntentProcessPipeline input = unit.AddComponent<InputIntentProcessPipeline>();
        CharacterRuntimeData runtimeData = new CharacterRuntimeData();
        TestInputSource inputSource = new TestInputSource();
        input.SetRuntimeData(runtimeData);
        input.SetInputSource(inputSource);

        earlyUpdate(this.root);
        inputSource.PressJump = false;
        earlyUpdate(this.root);
        Assert.That(inputSource.MovementReadCount, Is.EqualTo(SECOND_SIMULATION_COUNT));
        Assert.That(runtimeData.IntentMovement.x, Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
        Assert.That(runtimeData.WantsToJump, Is.True);

        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(runtimeData.WantsToJump, Is.True);
    }

    /// <summary>A jump edge survives elapsed grace time until the next due World tick.</summary>
    [Test]
    public void JumpInputSurvivesUntilNextWorldTick()
    {
        long previousFrameTime = TimeInfo.Instance.FrameTime;
        try
        {
            frameTime.SetValue(TimeInfo.Instance, INITIAL_TIME);
            setServerTime(INITIAL_TIME);
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.AutonomousProxy, ENetRole.Authority, float3.zero, quaternion.identity);
            InputIntentProcessPipeline input = unit.AddComponent<InputIntentProcessPipeline>();
            CharacterRuntimeData runtimeData = new CharacterRuntimeData();
            TestInputSource inputSource = new TestInputSource();
            input.SetRuntimeData(runtimeData);
            input.SetInputSource(inputSource);
            earlyUpdate(this.root);

            inputSource.PressJump = false;
            frameTime.SetValue(TimeInfo.Instance, AFTER_JUMP_GRACE_TIME);
            earlyUpdate(this.root);
            Assert.That(runtimeData.WantsToJump, Is.True);
            update(this.root);
            Assert.That(runtimeData.WantsToJump, Is.True);
            earlyUpdate(this.root);
            Assert.That(runtimeData.WantsToJump, Is.False);
        }
        finally
        {
            frameTime.SetValue(TimeInfo.Instance, previousFrameTime);
        }
    }

    /// <summary>A jump down followed by cancellation in one sample is retained for the next tick.</summary>
    [Test]
    public void JumpEdgeIsRetainedWhenLaterInputRecordCancelsIt()
    {
        long previousFrameTime = TimeInfo.Instance.FrameTime;
        try
        {
            frameTime.SetValue(TimeInfo.Instance, INITIAL_TIME);
            setServerTime(INITIAL_TIME);
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.AutonomousProxy, ENetRole.Authority, float3.zero, quaternion.identity);
            InputIntentProcessPipeline input = unit.AddComponent<InputIntentProcessPipeline>();
            CharacterRuntimeData data = new CharacterRuntimeData { JumpConsumed = true };
            TestInputSource source = new TestInputSource { CancelAfterJump = true };
            input.SetRuntimeData(data);
            input.SetInputSource(source);
            earlyUpdate(this.root);
            Assert.That(data.JumpConsumed, Is.False);
            source.PressJump = false;
            frameTime.SetValue(TimeInfo.Instance, AFTER_JUMP_GRACE_TIME);
            earlyUpdate(this.root);
            Assert.That(data.WantsToJump, Is.True);
            update(this.root);
            Assert.That(data.WantsToJump, Is.True);
        }
        finally
        {
            frameTime.SetValue(TimeInfo.Instance, previousFrameTime);
        }
    }

    /// <summary>The server message handler applies an accepted move immediately, without a World tick.</summary>
    [Test]
    public void ServerMoveMessageAppliesBeforeNextWorldTick()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
            this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.Authority, ENetRole.AutonomousProxy, float3.zero, quaternion.identity);
            KinematicCharacterComponent motor = unit.AddComponent<KinematicCharacterComponent>();
            CharacterMovementComponent movement = unit.AddComponent<CharacterMovementComponent>();
            movement.KinematicCharacterCmp = motor;
            CharacterNetworkMoveData move = new CharacterNetworkMoveData { TimeStamp = NETWORK_MOVE_TIME };
            move.Location.Value = moveDirection;
            C2M_CharacterMoveData message = C2M_CharacterMoveData.Create();
            message.MoveData.Add(move);

            invokeServerMove(unit, message);

            Assert.That(unit.GetComponent<TransformComponent>().Transform.Location.x,
                Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
            Assert.That(motor.TransientPosition.x, Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
            Assert.That(movement.LogicTimeStamp, Is.Zero);
            Assert.That(movement.ServerData.CurrentClientTimeStamp,
                Is.EqualTo(NETWORK_MOVE_TIME).Within(POSITION_TOLERANCE));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>The real DemoScene loads its triangle mesh as a non-convex gameplay collider.</summary>
    [Test]
    public void DemoScenePhysicalDataCreatesTriangleMeshCollider()
    {
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        ILogger previousLogger = Log.Logger;

        try
        {
            Log.Logger = new RecordingLogger();
            physicalScene.LoadActorFromMemoryPackFile("DemoScene");

            Assert.That(physicalScene.ColliderDict.Values.OfType<GameplayMeshCollider>()
                .Any(collider => !collider.Convex), Is.True);
        }
        finally
        {
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A scene without a physical data file continues without loading actors.</summary>
    [Test]
    public void MissingPhysicalDataFileRemainsOptional()
    {
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        string sceneName = $"MissingPhysicalData-{Guid.NewGuid():N}";
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            Assert.DoesNotThrow(() => physicalScene.LoadActorFromMemoryPackFile(sceneName));
            Assert.That(physicalScene.ColliderDict.Values, Is.Empty);
        }
        finally
        {
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Each supported PhysX geometry creates exactly one matching gameplay collider.</summary>
    [Test]
    public unsafe void PhysicalSceneCreatesMatchingCollidersForSupportedGeometries()
    {
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        float3[] vertices =
        {
            new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1),
        };
        int[] triangles = { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 };
        List<PhysicalShapeConfig> shapes = new()
        {
            new BoxColliderConfig { HalfExtents = new float3(1) },
            new SphereColliderConfig { Radius = 1 },
            new CapsuleColliderConfig { Radius = 1, Height = 2 },
            new MeshColliderConfig { IsConvex = true, Vertices = vertices, Triangles = triangles },
            new MeshColliderConfig { IsConvex = false, Vertices = vertices, Triangles = triangles },
            new HeightFieldConfig { Width = 2, Height = 2, Heights = new short[4] },
        };
        foreach (PhysicalShapeConfig shape in shapes)
        {
            shape.Name = shape.GetType().Name;
            shape.Tag = string.Empty;
            shape.Rotation = quaternion.identity;
            shape.Scale = new float3(1);
            shape.ContactOffset = 0.02f;
            shape.MaterialId = 1;
        }

        PhysicalSceneConfig config = new()
        {
            Materials = new List<PhysicMaterialConfig>
            {
                new() { InstanceId = 1, StaticFriction = 0.5f, DynamicFriction = 0.5f },
            },
            Actors = new List<PhysicalRigidActorConfig>
            {
                new() { Name = "GeometryTest", Rotation = quaternion.identity, IsStatic = true, Shapes = shapes },
            },
        };
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"BlissGeometryTest-{Guid.NewGuid():N}");
        string serverDirectory = Path.Combine(temporaryRoot, "Server");
        string sceneDirectory = Path.Combine(temporaryRoot, "ServerRes", "ScenePhysicals");
        string previousWorkingDirectory = Directory.GetCurrentDirectory();
        ILogger previousLogger = Log.Logger;
        Exception? failure = null;
        bool temporaryRootCreated = false;
        try
        {
            Directory.CreateDirectory(temporaryRoot);
            temporaryRootCreated = true;
            Directory.CreateDirectory(serverDirectory);
            Directory.CreateDirectory(sceneDirectory);
            File.WriteAllBytes(Path.Combine(sceneDirectory, "GeometryTest.dat"), MemoryPackSerializer.Serialize(config));
            Directory.SetCurrentDirectory(serverDirectory);
            Log.Logger = new RecordingLogger();
            physicalScene.LoadActorFromMemoryPackFile("GeometryTest");
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            Log.Logger = previousLogger;
            try
            {
                Directory.SetCurrentDirectory(previousWorkingDirectory);
            }
            catch (Exception exception)
            {
                failure = failure == null ? exception : new AggregateException(failure, exception);
            }

            if (temporaryRootCreated)
            {
                try
                {
                    Directory.Delete(temporaryRoot, true);
                }
                catch (Exception exception)
                {
                    failure = failure == null ? exception : new AggregateException(failure, exception);
                }
            }
        }

        if (failure != null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        List<GameplayCollider> colliders = physicalScene.ColliderDict.Values;
        Assert.That(colliders.Select(collider => collider.GetType()), Is.EquivalentTo(new[]
        {
            typeof(GameplayBoxCollider), typeof(GameplaySphereCollider), typeof(GameplayCapsuleCollider),
            typeof(GameplayMeshCollider), typeof(GameplayMeshCollider), typeof(GameplayHeightFieldCollider),
        }));
        Assert.That(colliders[0].Parent.Children.Values.OfType<GameplayCollider>().Count(), Is.EqualTo(shapes.Count));
        Assert.That(colliders.OfType<GameplayMeshCollider>().Count(collider => collider.Convex), Is.EqualTo(1));
        Assert.That(colliders.OfType<GameplayMeshCollider>().Count(collider => !collider.Convex), Is.EqualTo(1));
        foreach (GameplayCollider collider in colliders)
        {
            PxGeometryType geometryType = PxGeometry_getType(collider.ShapePtr->GetGeometry());
            Type expectedType = geometryType switch
            {
                PxGeometryType.Box => typeof(GameplayBoxCollider),
                PxGeometryType.Sphere => typeof(GameplaySphereCollider),
                PxGeometryType.Capsule => typeof(GameplayCapsuleCollider),
                PxGeometryType.Convexmesh => typeof(GameplayMeshCollider),
                PxGeometryType.Trianglemesh => typeof(GameplayMeshCollider),
                PxGeometryType.Heightfield => typeof(GameplayHeightFieldCollider),
                _ => throw new AssertionException($"Unexpected geometry type: {geometryType}"),
            };
            Assert.That(collider, Is.TypeOf(expectedType));
            if (collider is GameplayMeshCollider meshCollider)
            {
                Assert.That(meshCollider.Convex, Is.EqualTo(geometryType == PxGeometryType.Convexmesh));
            }
        }
    }

    /// <summary>A Level character owns real PhysX resources that are unregistered when the Unit is destroyed.</summary>
    [Test]
    public unsafe void ServerLevelCharacterOwnsNativePhysics()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
            PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.Authority, ENetRole.AutonomousProxy, float3.zero, quaternion.identity);
            CharacterController controller = unit.AddComponent<CharacterController>();
            GameplayRigidbody body = unit.GetComponent<GameplayRigidbody>();
            GameplayCapsuleCollider capsule = controller.KinematicCharacterComponent.Capsule;
            Assert.That((IntPtr)body.RigidBodyPtr, Is.Not.EqualTo(IntPtr.Zero));
            Assert.That((IntPtr)capsule.ShapePtr, Is.Not.EqualTo(IntPtr.Zero));
            Assert.That(capsule.AttachedRigidbody, Is.SameAs(body));
            Assert.That(physicalScene.RigidbodyDict.GetValueByKey((IntPtr)body.RigidBodyPtr), Is.SameAs(body));
            Assert.That(physicalScene.ColliderDict.GetValueByKey((IntPtr)capsule.ShapePtr), Is.SameAs(capsule));
            Assert.That(((PxRigidActor*)body.RigidBodyPtr)->GetNbShapes(), Is.EqualTo(SINGLE_REGISTRATION));
            Assert.That((PxRigidBody_getRigidBodyFlags(body.RigidBodyPtr) & PxRigidBodyFlags.Kinematic),
                Is.EqualTo(PxRigidBodyFlags.Kinematic));
            float3 capsuleAxis = math.mul(PxShape_getLocalPose(capsule.ShapePtr).q.ToQuaternion(),
                new float3(UNIT_AXIS, ZERO_AXIS, ZERO_AXIS));
            Assert.That(math.abs(capsuleAxis.y), Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
            Assert.That(physicalScene.Raycast(new float3(RAYCAST_ORIGIN_X, UNIT_AXIS, ZERO_AXIS),
                moveDirection, RAYCAST_DISTANCE, GameplayLayerMask.UnitMask, out GameplayRaycastHit hit), Is.True);
            Assert.That((GameplayCollider)hit.Collider, Is.SameAs(capsule));

            capsule.Radius = RESIZED_CAPSULE_RADIUS;
            PxCapsuleGeometry radiusGeometry = *capsule.CapsuleGeometry;
            Assert.That(radiusGeometry.radius, Is.EqualTo(RESIZED_CAPSULE_RADIUS).Within(POSITION_TOLERANCE));
            Assert.That(PxTypeHelper.GetUnitCapsuleHeight(radiusGeometry.halfHeight, radiusGeometry.radius),
                Is.EqualTo(INITIAL_CAPSULE_HEIGHT).Within(POSITION_TOLERANCE));
            capsule.Height = RESIZED_CAPSULE_HEIGHT;
            PxCapsuleGeometry heightGeometry = *capsule.CapsuleGeometry;
            Assert.That(PxTypeHelper.GetUnitCapsuleHeight(heightGeometry.halfHeight, heightGeometry.radius),
                Is.EqualTo(RESIZED_CAPSULE_HEIGHT).Within(POSITION_TOLERANCE));

            CharacterNetworkMoveData move = new CharacterNetworkMoveData { TimeStamp = NETWORK_MOVE_TIME };
            move.Location.Value = moveDirection;
            C2M_CharacterMoveData message = C2M_CharacterMoveData.Create();
            message.MoveData.Add(move);
            invokeServerMove(unit, message);
            Assert.That(PxRigidActor_getGlobalPose((PxRigidActor*)body.RigidBodyPtr).p.x,
                Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));

            IntPtr bodyPointer = (IntPtr)body.RigidBodyPtr;
            IntPtr shapePointer = (IntPtr)capsule.ShapePtr;
            unit.Dispose();
            Assert.That(physicalScene.RigidbodyDict.ContainsKey(bodyPointer), Is.False);
            Assert.That(physicalScene.ColliderDict.ContainsKey(shapePointer), Is.False);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A missing physical scene leaves no partially initialized controller or scheduled input.</summary>
    [Test]
    public void MissingPhysicalSceneRollsBackCharacterInitialization()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.AutonomousProxy, float3.zero, quaternion.identity);
        Assert.Throws<InvalidOperationException>(() => unit.AddComponent<CharacterController>());
        Assert.That(unit.GetComponent<CharacterController>(), Is.Null);
        Assert.That(unit.GetComponent<InputIntentProcessPipeline>(), Is.Null);
        Assert.That(unit.GetComponent<GameplayRigidbody>(), Is.Null);
        Assert.That(unit.GetComponent<KinematicCharacterComponent>(), Is.Null);
        Assert.That(unit.GetComponent<CharacterMovementComponent>(), Is.Null);
    }

    /// <summary>A failure after native creation releases new resources without removing an existing motor.</summary>
    [Test]
    public void CharacterInitializationFailurePreservesExistingMotorAndReleasesPhysics()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
            PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.Authority, ENetRole.AutonomousProxy, float3.zero, quaternion.identity);
            KinematicCharacterComponent existingMotor = unit.AddComponent<KinematicCharacterComponent>();

            Assert.Throws<Exception>(() => unit.AddComponent<CharacterController>());
            Assert.That(unit.GetComponent<CharacterController>(), Is.Null);
            Assert.That(unit.GetComponent<InputIntentProcessPipeline>(), Is.Null);
            Assert.That(unit.GetComponent<GameplayRigidbody>(), Is.Null);
            Assert.That(unit.GetComponent<KinematicCharacterComponent>(), Is.SameAs(existingMotor));
            Assert.That(physicalScene.RigidbodyDict.Keys, Is.Empty);
            Assert.That(physicalScene.ColliderDict.Keys, Is.Empty);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A World-driven server motor keeps its real PhysX body at its simulated position.</summary>
    [Test]
    public unsafe void ServerWorldMotorSynchronizesNativeBody()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
            this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
            KinematicMoverManager manager = this.world.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
                new KinematicMoverManagerSettings { AutoSimulation = true });
            manager.Enable = true;
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.Authority, ENetRole.Authority, float3.zero, quaternion.identity);
            CharacterController controller = unit.AddComponent<CharacterController>();
            KinematicCharacterComponent motor = controller.KinematicCharacterComponent;
            motor._solveMovementCollisions = false;
            motor._solveGrounding = false;
            motor.InteractiveRigidbodyHandling = false;
            controller.InputIntentProcessPipeline.SetInputSource(new TestInputSource());

            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);

            float3 position = unit.GetComponent<TransformComponent>().Transform.Location;
            Assert.That(math.lengthsq(position), Is.GreaterThan(POSITION_TOLERANCE));
            PxVec3 nativePosition = PxRigidActor_getGlobalPose(
                (PxRigidActor*)unit.GetComponent<GameplayRigidbody>().RigidBodyPtr).p;
            Assert.That(nativePosition.x, Is.EqualTo(position.x).Within(POSITION_TOLERANCE));
            Assert.That(nativePosition.y, Is.EqualTo(position.y).Within(POSITION_TOLERANCE));
            Assert.That(nativePosition.z, Is.EqualTo(position.z).Within(POSITION_TOLERANCE));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>Production Map initialization installs an active World manager before any character is created.</summary>
    [Test]
    public void ServerMapInitializationCreatesKinematicManager()
    {
        int mapId = ConfigManager.Instance.Tables.TbLevelConfig.DicSceneId2Level.Keys.First();
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        ProcessMessageManager messageManager = new ProcessMessageManager();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        try
        {
            Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
            Log.Logger = logger;
            registerSingleton.Invoke(messageManager, null);
            registerSingleton.Invoke(rootManager, null);
            rootManager.Create(mapId, ROOT_ZONE, ELogicSceneType.Map,
                nameof(ServerMapInitializationCreatesKinematicManager), useInitializationGate: true)
                .GetAwaiter().GetResult();
            Root mapRoot = rootManager.Get(mapId);
            Assert.That(mapRoot.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(mapRoot.Scene.GetComponent<RootInitializationGateComponent>(), Is.Null);
            GameplayWorld mapWorld = (GameplayWorld)mapRoot.Scene.GetChild<LogicScene>(GameplayWorldFactory.DEFAULT_WORLD_ID);
            KinematicMoverManager manager = mapWorld.GetComponent<KinematicMoverManager>();
            Assert.That(manager, Is.Not.Null);
            Assert.That(manager.Enable, Is.True);
            Assert.That(manager.Settings.AutoSimulation, Is.True);
            TestCargo platform = mapWorld.AddChild<TestCargo>();
            TransformComponent transform = platform.AddComponent<TransformComponent>();
            platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
            KinematicRigidbodyMover mover = platform.AddComponent<KinematicRigidbodyMover>();
            ObservingMoverController controller = new ObservingMoverController(transform);
            mover.MoverController = controller;
            earlyUpdate(mapRoot);
            setServerTime(FIRST_TICK_TIME);
            update(mapRoot);
            Assert.That(controller.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        }
        finally
        {
            rootManager.Dispose();
            messageManager.Dispose();
            Log.LogLevel = previousLogLevel;
            Log.Logger = previousLogger;
        }
        Assert.That(logger.Errors, Is.Empty);
    }

    /// <summary>Invalid physical data fails Map initialization without opening its update gate.</summary>
    [Test]
    public void ServerMapInitializationFailsWhenPhysicalDataIsNull()
    {
        int mapId = ConfigManager.Instance.Tables.TbLevelConfig.DicSceneId2Level.Keys.First();
        string levelName = ConfigManager.Instance.Tables.TbLevelConfig.DicSceneId2Level[mapId][0].Name;
        string temporaryRoot = Directory.CreateTempSubdirectory("BlissInvalidPhysicalData-").FullName;
        string serverDirectory = Path.Combine(temporaryRoot, "Server");
        string resourceDirectory = Path.Combine(temporaryRoot, "ServerRes");
        string sceneDirectory = Path.Combine(resourceDirectory, "ScenePhysicals");
        string sceneFile = Path.Combine(sceneDirectory, $"{levelName}.dat");
        string previousWorkingDirectory = Directory.GetCurrentDirectory();
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        ProcessMessageManager messageManager = new ProcessMessageManager();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        try
        {
            Directory.CreateDirectory(serverDirectory);
            Directory.CreateDirectory(sceneDirectory);
            File.WriteAllBytes(sceneFile, MemoryPackSerializer.Serialize<PhysicalSceneConfig>(null));
            Directory.SetCurrentDirectory(serverDirectory);
            Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
            Log.Logger = new RecordingLogger();
            this.eventSystem.Dispose();
            this.typeManager.GetTypes(typeof(EventAttribute)).Add(typeof(EventHandler_AfterCreateLevelScene_Server));
            this.eventSystem = new EventSystem();
            this.eventSystem.Init();
            registerSingleton.Invoke(this.eventSystem, null);
            registerSingleton.Invoke(messageManager, null);
            registerSingleton.Invoke(rootManager, null);

            ETTask<int> create = rootManager.Create(mapId, ROOT_ZONE, ELogicSceneType.Map,
                nameof(ServerMapInitializationFailsWhenPhysicalDataIsNull), useInitializationGate: true);
            InvalidDataException failure = Assert.Throws<InvalidDataException>(() => create.GetAwaiter().GetResult())!;
            Assert.That(failure.Message, Does.Contain(levelName));
            Root mapRoot = rootManager.Get(mapId);
            Assert.That(mapRoot.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(mapRoot.Scene.GetComponent<RootInitializationGateComponent>(), Is.Not.Null);
            TestRootUpdateProbe probe = mapRoot.Scene.AddChild<TestRootUpdateProbe>();
            earlyUpdate(mapRoot);
            update(mapRoot);
            Assert.That(probe.UpdateCount, Is.Zero);
        }
        finally
        {
            rootManager.Dispose();
            messageManager.Dispose();
            Log.LogLevel = previousLogLevel;
            Log.Logger = previousLogger;
            Directory.SetCurrentDirectory(previousWorkingDirectory);
            File.Delete(sceneFile);
            if (Directory.Exists(sceneDirectory))
            {
                Directory.Delete(sceneDirectory);
            }

            if (Directory.Exists(resourceDirectory))
            {
                Directory.Delete(resourceDirectory);
            }

            if (Directory.Exists(serverDirectory))
            {
                Directory.Delete(serverDirectory);
            }

            Directory.Delete(temporaryRoot);
        }
    }

    /// <summary>Negative and non-finite client timestamps cannot be accepted as server moves.</summary>
    [TestCase(-NETWORK_MOVE_TIME)]
    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    [TestCase(float.NegativeInfinity)]
    public void ServerRejectsInvalidMovementTimestamps(float timestamp)
    {
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.AutonomousProxy, float3.zero, quaternion.identity);
        CharacterMovementComponent movement = unit.AddComponent<CharacterMovementComponent>();
        NetworkPredictionData_Server_CharacterMovement serverData = new NetworkPredictionData_Server_CharacterMovement();
        Assert.That(movement.VerifyClientTimeStamp(timestamp, serverData), Is.False);
        Assert.That(serverData.CurrentClientTimeStamp, Is.Zero);
    }

    private static void invokeServerMove(Unit unit, C2M_CharacterMoveData message)
    {
        Type handlerType = typeof(CharacterMovementComponentSystems).Assembly.GetType(
            "Bliss.MessageHandler_C2M_CharacterMoveData")
            ?? throw new InvalidOperationException("The server movement handler was not found.");
        MethodInfo handler = handlerType.GetMethod("HandleMessage", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("The server movement handler entry was not found.");
        ETTask task = (ETTask)handler.Invoke(null, new object[] { unit, message })!;
        task.GetAwaiter().GetResult();
    }

    /// <summary>Reusable and management entities do not opt into gameplay scheduling.</summary>
    [Test]
    public void OrdinaryManagersAndComponentsRetainEntityOwnership()
    {
        Type[] ordinaryTypes =
        {
            typeof(UnitManager), typeof(BulletManager), typeof(SceneActorManager),
            typeof(AoiManagerComponent), typeof(LevelPlayerSpawnPointMgr),
            typeof(LevelPlayerMgrComponent), typeof(LevelNetworkObjectCollectionComponent),
            typeof(NetRoleComponent), typeof(TransformComponent), typeof(RemoteGhost),
            typeof(ReplicationGraph), typeof(DemoGameMode), typeof(LevelGameWorldComponent),
        };
        foreach (Type type in ordinaryTypes)
        {
            Assert.That(typeof(GamePlayEntity).IsAssignableFrom(type), Is.False, type.FullName);
        }

        Assert.That(typeof(GamePlayEntity).IsAssignableFrom(typeof(AbilitySystemComponent)), Is.True);
    }

    /// <summary>A login transit Unit survives the production BSON transfer and mounts in the destination World.</summary>
    [Test]
    public void TransitUnitRoundTripsAndMountsInMapWorld()
    {
        GameplayWorld transit = GameplayWorldFactory.Create(this.root.Scene, HEALTHY_WORLD_ID,
            HEALTHY_WORLD_INSTANCE_ID, "Transit");
        Unit source = UnitHelper.CreateMinimalUnit(transit, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.AutonomousProxy, moveDirection, quaternion.identity);
        byte[] payload = MongoHelper.Serialize(source);
        source.Dispose();

        Unit received = (Unit)MongoHelper.Deserialize<Entity>(payload);
        UnitHelper.MountTransferredUnit(this.world, received);

        Assert.That(received.GetLevelGameplayWorld(), Is.SameAs(this.world));
        Assert.That(received.Id, Is.EqualTo(TEST_UNIT_ID));
        Assert.That(received.UnitConfigId, Is.EqualTo(UNIT_CONFIG_ID));
        Assert.That(received.GetComponent<TransformComponent>().Transform.Location.x, Is.EqualTo(UNIT_AXIS));
        Assert.That(received.GetComponent<NetRoleComponent>(), Is.Not.Null);
        Assert.That(received.GetComponent<GameplayLayer>(), Is.InstanceOf<GamePlayEntity>());
        Assert.That(received.GetComponent<GameplayLayer>().Layer, Is.EqualTo(GameplayLayerDefine.Unit));
        received.Dispose();
    }

    /// <summary>A transferred player mounts in its enabled destination Level before character initialization.</summary>
    [Test]
    public void TransitUnitMountsInDestinationLevelAndInitializesCharacter()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
            this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            UnitManager manager = this.world.AddComponent<UnitManager>();
            GameplayWorld transit = GameplayWorldFactory.Create(this.root.Scene, HEALTHY_WORLD_ID,
                HEALTHY_WORLD_INSTANCE_ID, "Transit");
            Unit source = UnitHelper.CreateMinimalUnit(transit, UNIT_CONFIG_ID, TEST_UNIT_ID,
                ENetRole.Authority, ENetRole.AutonomousProxy, moveDirection, quaternion.identity);
            byte[] payload = MongoHelper.Serialize(source);
            source.Dispose();
            Unit received = (Unit)MongoHelper.Deserialize<Entity>(payload);
            UnitHelper.MountTransferredUnit(this.level, received);
            received.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.OrderedMessage);
            CharacterController controller = received.AddComponent<CharacterController>();

            Assert.That(received.Scene(), Is.SameAs(this.level));
            Assert.That(received.GetLevelGameplayWorld(), Is.SameAs(this.world));
            Assert.That(manager.DicEntityId2Unit.ContainsKey(TEST_UNIT_ID), Is.True);
            Assert.That(controller.KinematicCharacterComponent.Capsule, Is.Not.Null);
            Assert.That(received.GetComponent<MailBoxComponent>(), Is.Not.Null);
            received.Dispose();
            Assert.That(manager.DicEntityId2Unit, Is.Empty);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A transferred Unit cannot be mounted into a prepared but disabled LevelScene.</summary>
    [Test]
    public void TransferRejectsDisabledDestinationLevel()
    {
        GameplayWorld transit = GameplayWorldFactory.Create(this.root.Scene, HEALTHY_WORLD_ID,
            HEALTHY_WORLD_INSTANCE_ID, "Transit");
        Unit source = UnitHelper.CreateMinimalUnit(transit, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.AutonomousProxy, moveDirection, quaternion.identity);
        byte[] payload = MongoHelper.Serialize(source);
        source.Dispose();
        Unit received = (Unit)MongoHelper.Deserialize<Entity>(payload);
        Assert.Throws<InvalidOperationException>(() => UnitHelper.MountTransferredUnit(this.level, received));
        Assert.That(received.Parent, Is.Null);
        Assert.That(received.LogicScene, Is.Null);
    }

    /// <summary>Transferred players remain routable to the offline handler in both supported scene types.</summary>
    [Test]
    public void PlayerOfflineHandlerSupportsLevelAndWorld()
    {
        MessageHandlerAttribute attribute = typeof(MassageHandler_G2M_PlayerOfflineMessage)
            .GetCustomAttribute<MessageHandlerAttribute>()
            ?? throw new InvalidOperationException("The offline handler has no scene routing attribute.");
        Assert.That(attribute.LogicSceneType.HasSameFlag(ELogicSceneType.GameplayWorld), Is.True);
        Assert.That(attribute.LogicSceneType.HasSameFlag(ELogicSceneType.Level), Is.True);
    }

    /// <summary>Smoothing is dispatched by its World and stops when the World faults.</summary>
    [Test]
    public void SmoothingUpdatesThroughWorldAndStopsOnFailure()
    {
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, TEST_UNIT_ID,
            ENetRole.Authority, ENetRole.SimulatedProxy, float3.zero, quaternion.identity);
        SmoothTransformComponent smoothing = unit.AddComponent<SmoothTransformComponent, SmoothTransformComponentInitParam>(
            new SmoothTransformComponentInitParam(ENetworkSmoothingMode.Linear));
        smoothing.ViewTimeStamp = UNUPDATED_VIEW_TIME;
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(smoothing.ViewTimeStamp, Is.Not.EqualTo(UNUPDATED_VIEW_TIME));

        this.world.StopWithFailure(new InvalidOperationException("test failure"));
        smoothing.ViewTimeStamp = UNUPDATED_VIEW_TIME;
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(smoothing.ViewTimeStamp, Is.EqualTo(UNUPDATED_VIEW_TIME));
    }

    /// <summary>The ShooterGear timer follows World updates, Level activation and entity disposal.</summary>
    [Test]
    public void ShooterGearTimerRunsOnlyForEnabledLiveWorld()
    {
        this.root.Scene.RemoveComponent<TimerComponent>();
        AoiManagerComponent aoiManager = this.world.AddComponent<AoiManagerComponent>();
        SceneActorManager actorManager = this.world.AddComponent<SceneActorManager>();
        SceneActorDataTypeManager typeRegistry = new SceneActorDataTypeManager();
        int previousLogLevel = Log.LogLevel;
        try
        {
            Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
            typeRegistry.Init();
            registerSingleton.Invoke(typeRegistry, null);
            ShooterGearConfig config = new ShooterGearConfig
            {
                BulletConfigId = BULLET_CONFIG_ID,
                Rotation = quaternion.identity,
            };
            List<Entity> actors = new List<Entity>();
            LogicSceneFactory.CreateSceneActor(this.level, new List<SceneActorData>
            {
                new SceneActorData
                {
                    NetworkIdentity = TEST_SCENE_ACTOR_ID,
                    TypeIdentifier = typeof(ShooterGearConfig).FullName!.GetStableHashCode(),
                    Data = Serializer.Serialize(config),
                },
            }, ENetRole.Authority, ENetRole.SimulatedProxy, actors);
            SceneActor actor = (SceneActor)actors.Single();
            ShooterGear gear = actor.GetComponent<ShooterGear>();
            AOIEntityCmp aoi = actor.GetComponent<AOIEntityCmp>();
            Assert.That(actor, Is.InstanceOf<GamePlayEntity>());
            Assert.That(gear, Is.InstanceOf<GamePlayEntity>());
            Assert.That(aoi, Is.InstanceOf<GamePlayEntity>());
            Assert.That(actorManager.DicEntityId2SceneActor.ContainsKey(TEST_SCENE_ACTOR_ID), Is.True);
            Assert.That(aoiManager.Entries.Count, Is.EqualTo(TWO_REGISTRATIONS));
            Assert.That(gear.UpdateTimer, Is.Not.Zero);

            earlyUpdate(this.root);
            setServerTime(BEFORE_FIRST_SHOOT_TIME);
            update(this.root);
            Assert.That(RecordShot.Count, Is.Zero);
            setServerTime(FIRST_SHOOT_TIME);
            update(this.root);
            Assert.That(RecordShot.Count, Is.Zero);

            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            setServerTime(SECOND_SHOOT_TIME);
            update(this.root);
            Assert.That(RecordShot.Count, Is.EqualTo(FIRST_SIMULATION_COUNT));

            long timerId = gear.UpdateTimer;
            actor.Dispose();
            Assert.That(gear.UpdateTimer, Is.Zero);
            Assert.That(this.world.Timer.Cancel(ref timerId), Is.False);
            Assert.That(timerId, Is.Zero);
            Assert.That(actorManager.DicEntityId2SceneActor, Is.Empty);
            Assert.That(aoiManager.Entries, Is.Empty);
            setServerTime(THIRD_SHOOT_TIME);
            update(this.root);
            Assert.That(RecordShot.Count, Is.EqualTo(FIRST_SIMULATION_COUNT));
        }

        finally
        {
            typeRegistry.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A faulted World does not dispatch its active ShooterGear timer.</summary>
    [Test]
    public void ShooterGearTimerStopsWhenWorldFaults()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        SceneActor actor = this.level.AddChild<SceneActor>();
        actor.AddComponent<TransformComponent>().SetPositionAndRotation(float3.zero, quaternion.identity);
        ShooterGear gear = actor.AddComponent<ShooterGear>();
        gear.SetConfig(new ShooterGearConfig { BulletConfigId = BULLET_CONFIG_ID });
        gear.EndSceneInit();
        Assert.That(gear.UpdateTimer, Is.Not.Zero);

        this.world.StopWithFailure(new InvalidOperationException("test failure"));
        earlyUpdate(this.root);
        setServerTime(FIRST_SHOOT_TIME);
        update(this.root);
        Assert.That(RecordShot.Count, Is.Zero);
        actor.Dispose();
    }

    /// <summary>Delayed Root updates advance a LevelScene Mover once with a 50 ms step.</summary>
    [Test]
    public void LevelMoverAdvancesByOneFixedStepPerDueTick()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent transform = cargo.AddComponent<TransformComponent>();
        MoverComponent component = cargo.AddComponent<MoverComponent>();
        long moverId = component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo
        {
            TargetDir = moveDirection,
        });
        Assert.That(component.GetChild<Mover>(moverId), Is.Not.Null);
        earlyUpdate(this.root);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.Zero.Within(POSITION_TOLERANCE));

        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));

        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_SECOND_POSITION).Within(POSITION_TOLERANCE));
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_SECOND_POSITION).Within(POSITION_TOLERANCE));
    }

    /// <summary>A prepared but disabled LevelScene does not advance its Movers.</summary>
    [Test]
    public void PreparedLevelMoverWaitsUntilLevelIsEnabled()
    {
        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent transform = cargo.AddComponent<TransformComponent>();
        MoverComponent component = cargo.AddComponent<MoverComponent>();
        component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo
        {
            TargetDir = moveDirection,
        });
        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.Zero.Within(POSITION_TOLERANCE));

        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));
    }

    /// <summary>A Mover shares its movement priority in registration order.</summary>
    [TestCase(true, EXPECTED_FIRST_POSITION)]
    [TestCase(false, INITIAL_POSITION)]
    public void MovementPriorityRespectsRegistrationOrder(bool moverFirst, float observedPosition)
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent transform = cargo.AddComponent<TransformComponent>();
        float observation = UNOBSERVED_POSITION;
        if (!moverFirst)
        {
            this.world.LogicUpdate.Register(cargo, nameof(observation), GameplayWorldLogicPriority.MOVEMENT,
                _ => observation = transform.Transform.Location.x);
        }

        MoverComponent component = cargo.AddComponent<MoverComponent>();
        component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo
        {
            TargetDir = moveDirection,
        });
        if (moverFirst)
        {
            this.world.LogicUpdate.Register(cargo, nameof(observation), GameplayWorldLogicPriority.MOVEMENT,
                _ => observation = transform.Transform.Location.x);
        }

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.That(observation, Is.EqualTo(observedPosition).Within(POSITION_TOLERANCE));
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));
    }

    /// <summary>Disposing and replacing a Mover during dispatch skips the old entry until the next tick.</summary>
    [Test]
    public void DestroyedMoverIsSkippedAndReplacementStartsOnNextTick()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent transform = cargo.AddComponent<TransformComponent>();
        MoverComponent? component = null;
        Mover? oldMover = null;
        MoverStageRuntime? oldStage = null;
        bool replaced = false;
        this.world.LogicUpdate.Register(cargo, nameof(replaced), GameplayWorldLogicPriority.MOVEMENT, _ =>
        {
            if (replaced)
            {
                return;
            }

            replaced = true;
            component!.Dispose();
            component = cargo.AddComponent<MoverComponent>();
            component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo
            {
                TargetDir = moveDirection,
            });
        });
        component = cargo.AddComponent<MoverComponent>();
        long moverId = component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo
        {
            TargetDir = moveDirection,
        });
        oldMover = component.GetChild<Mover>(moverId);
        oldStage = oldMover.CurrentStage;

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(oldMover.IsDisposed, Is.True);
        Assert.That(oldStage.IsDisposed, Is.True);
        Assert.That(transform.Transform.Location.x, Is.Zero.Within(POSITION_TOLERANCE));

        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));
    }

    /// <summary>The Bullet factory uses real World scheduling and excludes its Shooter during the first movement tick.</summary>
    [Test]
    public void BulletFactoryCreatesWorldOwnedBulletWithShooterAndPhysicalScene()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            PhysicalScene physicalScene = this.createBulletTestServices();
            Unit shooterHost = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            ShooterGear shooter = shooterHost.AddComponent<ShooterGear>();
            Bullet bullet = BulletHelper.CreateBullet(
                this.level, BULLET_CONFIG_ID, BULLET_ID, ENetRole.Authority, ENetRole.SimulatedProxy,
                float3.zero, quaternion.identity, new GameplayTargetInfo { TargetDir = moveDirection },
                shooter, isRaiseEvent: false);

            Assert.That(bullet, Is.InstanceOf<GamePlayEntity>());
            Assert.That(bullet.Parent, Is.SameAs(this.world));
            Assert.That(bullet.GetComponent<AOIEntityCmp>(), Is.InstanceOf<GamePlayEntity>());
            Assert.That((Entity)bullet.ShooterHost, Is.SameAs(shooterHost));
            Assert.That((PhysicalScene)bullet.PhysicalScene, Is.SameAs(physicalScene));
            MoverComponent component = bullet.GetComponent<MoverComponent>();
            Mover mover = (Mover)component.Children.Values.Single();
            MoverStageRuntime stage = mover.CurrentStage;
            Assert.That(component.GetLevelGameplayWorld(), Is.SameAs(this.world));
            Assert.That(mover.GetLevelGameplayWorld(), Is.SameAs(this.world));
            Assert.That(stage.GetLevelGameplayWorld(), Is.SameAs(this.world));

            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);
            Assert.That(bullet.IsDisposed, Is.False);
            Assert.That(bullet.GetComponent<TransformComponent>().Transform.Location.x,
                Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A firing-point overlap with a non-Shooter entity destroys the Bullet before it can move.</summary>
    [Test]
    public void BulletSpawnCollisionDestroysBeforeMovement()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            this.createBulletTestServices();
            Unit shooterHost = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            ShooterGear shooter = shooterHost.AddComponent<ShooterGear>();
            this.createPhysicalUnit(TEST_SECOND_UNIT_ID, float3.zero);
            Bullet bullet = BulletHelper.CreateBullet(
                this.level, BULLET_CONFIG_ID, BULLET_ID, ENetRole.Authority, ENetRole.SimulatedProxy,
                float3.zero, quaternion.identity, new GameplayTargetInfo { TargetDir = moveDirection },
                shooter, isRaiseEvent: false);

            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);

            Assert.That(bullet.IsDisposed, Is.True);
            Assert.That(this.world.GetComponent<BulletManager>().DicEntityId2Bullet, Does.Not.ContainKey(BULLET_ID));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>The first movement step occurs before the swept path detects a collision.</summary>
    [Test]
    public void BulletPathCollisionRunsAfterMovement()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            this.createBulletTestServices();
            Unit shooterHost = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            ShooterGear shooter = shooterHost.AddComponent<ShooterGear>();
            this.createPhysicalUnit(TEST_SECOND_UNIT_ID,
                new float3(PATH_COLLISION_TARGET_POSITION, ZERO_AXIS, ZERO_AXIS));
            Bullet bullet = BulletHelper.CreateBullet(
                this.level, BULLET_CONFIG_ID, BULLET_ID, ENetRole.Authority, ENetRole.SimulatedProxy,
                float3.zero, quaternion.identity, new GameplayTargetInfo { TargetDir = moveDirection },
                shooter, isRaiseEvent: false);

            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);

            Assert.That(bullet.IsDisposed, Is.True);
            Assert.That(this.world.GetComponent<BulletManager>().DicEntityId2Bullet, Does.Not.ContainKey(BULLET_ID));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>PhysX prefilters exclude both ignored entities and still report the next valid hit.</summary>
    [Test]
    public void BulletCollisionQueriesExcludeBulletAndShooterBeforeReturningOtherHits()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            PhysicalScene physicalScene = this.createBulletTestServices();
            Unit shooterHost = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            Unit bulletHost = this.createPhysicalUnit(TEST_SECOND_UNIT_ID,
                new float3(IGNORED_UNIT_POSITION, ZERO_AXIS, ZERO_AXIS));
            Unit target = this.createPhysicalUnit(TEST_THIRD_UNIT_ID,
                new float3(TARGET_UNIT_POSITION, ZERO_AXIS, ZERO_AXIS));

            Assert.That(physicalScene.OverlapSpere(float3.zero, BULLET_QUERY_RADIUS, ALL_PHYSICS_LAYERS,
                shooterHost, bulletHost, out _), Is.False);
            Assert.That(physicalScene.SpereCast(float3.zero, BULLET_QUERY_RADIUS, moveDirection,
                BULLET_QUERY_DISTANCE, ALL_PHYSICS_LAYERS, shooterHost, bulletHost, out GameplayRaycastHit hit),
                Is.True);
            Assert.That(((GameplayCollider)hit.Collider).AttachedRigidbody.Parent, Is.SameAs(target));
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>Empty PhysX queries safely return no hit without converting uninitialized hit data.</summary>
    [Test]
    public void EmptyPhysXQueriesReturnNoHit()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            PhysicalScene physicalScene = this.createBulletTestServices();

            Assert.That(physicalScene.OverlapSpere(float3.zero, BULLET_QUERY_RADIUS, ALL_PHYSICS_LAYERS, out _),
                Is.False);
            Assert.That(physicalScene.SpereCast(float3.zero, BULLET_QUERY_RADIUS, moveDirection,
                BULLET_QUERY_DISTANCE, ALL_PHYSICS_LAYERS, out _), Is.False);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A finite Bullet DTO round-trips its remaining lifetime and Shooter host through the game serializer.</summary>
    [Test]
    public void BulletProtocolCarriesRemainingLifetimeAndShooterHost()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            this.createBulletTestServices();
            Unit shooterHost = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            ShooterGear shooter = shooterHost.AddComponent<ShooterGear>();
            Bullet bullet = BulletHelper.CreateBullet(
                this.level, BULLET_CONFIG_ID, BULLET_ID, ENetRole.Authority, ENetRole.SimulatedProxy,
                float3.zero, quaternion.identity, new GameplayTargetInfo { TargetDir = moveDirection },
                shooter, isRaiseEvent: false);
            M2C_CreateBullets message = M2C_CreateBullets.Create();
            message.Bullets.Add(bullet.CreateDTOBulletInfo());

            byte[] serialized = MessageSerializer.Serialize(message);
            M2C_CreateBullets roundTripped = (M2C_CreateBullets)MessageSerializer.Deserialize(
                typeof(M2C_CreateBullets), serialized, 0, serialized.Length);

            Assert.That(roundTripped.Bullets, Has.Count.EqualTo(SINGLE_REGISTRATION));
            Assert.That(roundTripped.Bullets[FIRST_INDEX].ShooterEntityId, Is.EqualTo(TEST_UNIT_ID));
            Assert.That(roundTripped.Bullets[FIRST_INDEX].RemainingLifetimeMS, Is.GreaterThan(NO_REGISTRATIONS));
            roundTripped.Dispose();
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>An expired finite Bullet DTO is ignored before a missing Shooter can be resolved.</summary>
    [Test]
    public void ExpiredFiniteBulletDtoIsNotCreated()
    {
        DTOBulletInfo dtoBulletInfo = DTOBulletInfo.Create();
        dtoBulletInfo.ConfigId = BULLET_CONFIG_ID;
        dtoBulletInfo.RemainingLifetimeMS = EXPIRED_LIFETIME_MILLISECONDS;

        bool created = dtoBulletInfo.TryCreateBullet(this.level, out Bullet bullet);

        Assert.That(created, Is.False);
        Assert.That(bullet, Is.Null);
    }

    /// <summary>The World timer expires a finite Bullet and removes its network and manager registrations.</summary>
    [Test]
    public void BulletLifetimeExpiresThroughGameplayWorldTimer()
    {
        IGameplayPhysicsHandler previousPhysics = GameplayPhysics.GameplayPhysicsHandler;
        try
        {
            GameplayPhysics.GameplayPhysicsHandler = new GameplayPhysicsHandler_Server();
            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            this.createBulletTestServices();
            Unit shooterHost = this.createPhysicalUnit(TEST_UNIT_ID, float3.zero);
            ShooterGear shooter = shooterHost.AddComponent<ShooterGear>();
            Bullet bullet = BulletHelper.CreateBullet(
                this.level, BULLET_CONFIG_ID, BULLET_ID, ENetRole.Authority, ENetRole.SimulatedProxy,
                float3.zero, quaternion.identity, new GameplayTargetInfo { TargetDir = moveDirection },
                shooter, isRaiseEvent: false);
            long expirationTimeMS = bullet.ExpirationTimeMS;

            earlyUpdate(this.root);
            setServerTime(expirationTimeMS);
            update(this.root);

            Assert.That(bullet.IsDisposed, Is.True);
            Assert.That(bullet.TimeoutTimerId, Is.Zero);
            Assert.That(this.world.GetComponent<BulletManager>().DicEntityId2Bullet, Does.Not.ContainKey(BULLET_ID));
            Assert.That((Entity)this.root.Scene.GetComponent<NetworkEntityManagerComponent>().GetEntity(BULLET_ID),
                Is.Null);
        }
        finally
        {
            GameplayPhysics.GameplayPhysicsHandler = previousPhysics;
        }
    }

    /// <summary>A World-owned Mover runs without a Root Timer component.</summary>
    [Test]
    public void WorldMoverDoesNotRequireRootTimer()
    {
        this.root.Scene.RemoveComponent<TimerComponent>();
        TestCargo cargo = this.world.AddChild<TestCargo>();
        TransformComponent transform = cargo.AddComponent<TransformComponent>();
        MoverComponent component = cargo.AddComponent<MoverComponent>();
        component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo { TargetDir = moveDirection });

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(transform.Transform.Location.x, Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));
    }

    /// <summary>Destroying the World during dispatch stops its remaining Mover callbacks.</summary>
    [Test]
    public void WorldDestructionStopsPendingMovers()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent transform = cargo.AddComponent<TransformComponent>();
        this.world.LogicUpdate.Register(cargo, nameof(WorldDestructionStopsPendingMovers),
            GameplayWorldLogicPriority.MOVEMENT, _ => this.world.Dispose());
        MoverComponent component = cargo.AddComponent<MoverComponent>();
        component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo { TargetDir = moveDirection });

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(component.IsDisposed, Is.True);
        Assert.That(transform.Transform.Location.x, Is.Zero.Within(POSITION_TOLERANCE));
    }

    /// <summary>Physics runs at its World priority before later same-priority participants.</summary>
    [Test]
    public unsafe void PhysicalSimulationRunsAtWorldFinalPriority()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        PxVec3 position = new PxVec3 { y = PHYSICS_INITIAL_HEIGHT };
        PxQuat rotation = new PxQuat { w = PHYSICS_IDENTITY_W };
        PxTransform transform = PxTransform_new_5(&position, &rotation);
        PxRigidDynamic* actor = PxPhysics_createRigidDynamic_mut(physicalWorld.Physics, &transform);
        Assert.That((nint)actor, Is.Not.EqualTo(IntPtr.Zero));
        try
        {
            PxScene_addActor_mut(physicalScene.PxScene, (PxActor*)actor, null);
            physicalScene.StartUpdates();
            physicalScene.StartUpdates();
            TestCargo observerOwner = this.level.AddChild<TestCargo>();
            PhysicalObserver gameplayObserver = new PhysicalObserver((nint)actor);
            PhysicalObserver observer = new PhysicalObserver((nint)actor);
            this.world.LogicUpdate.Register(observerOwner, nameof(gameplayObserver),
                GameplayWorldLogicPriority.MOVEMENT, gameplayObserver.Observe);
            this.world.LogicUpdate.Register(observerOwner, nameof(PhysicalSimulationRunsAtWorldFinalPriority),
                GameplayWorldLogicPriority.PHYSICS, observer.Observe);

            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);
            Assert.That(gameplayObserver.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
            Assert.That(gameplayObserver.Height, Is.EqualTo(PHYSICS_INITIAL_HEIGHT));
            Assert.That(observer.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
            Assert.That(observer.Height, Is.LessThan(PHYSICS_INITIAL_HEIGHT));
            Assert.That(PxRigidBody_getLinearVelocity((PxRigidBody*)actor).y,
                Is.EqualTo(PHYSICS_FIRST_TICK_VELOCITY).Within(POSITION_TOLERANCE));
        }
        finally
        {
            PxRigidActor_release_mut((PxRigidActor*)actor);
        }
    }

    /// <summary>A missing native scene fails the World tick explicitly instead of being silently skipped.</summary>
    [Test]
    public unsafe void MissingNativePhysicalSceneFailsWorldTick()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        this.root.Scene.RemoveComponent<TimerComponent>();
        physicalScene.StartUpdates();
        PxScene* nativeScene = physicalScene.PxScene;
        try
        {
            physicalScene.PxScene = null;
            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            Exception exception = Assert.Catch(() => update(this.root))!;
            Assert.That(exception.ToString(), Does.Contain("The physical scene has no native PhysX scene."));
        }
        finally
        {
            physicalScene.PxScene = nativeScene;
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

    /// <summary>Original RootManager creation signatures remain available to already-compiled clients.</summary>
    [Test]
    public void RootManagerRetainsOriginalCreateSignatures()
    {
        MethodInfo? explicitId = typeof(RootManager).GetMethod(nameof(RootManager.Create),
            new[] { typeof(int), typeof(int), typeof(ELogicSceneType), typeof(string) });
        MethodInfo? generatedId = typeof(RootManager).GetMethod(nameof(RootManager.Create),
            new[] { typeof(int), typeof(ELogicSceneType), typeof(string) });

        Assert.That(explicitId?.ReturnType, Is.EqualTo(typeof(ETTask<int>)));
        Assert.That(generatedId?.ReturnType, Is.EqualTo(typeof(ETTask<int>)));
    }

    /// <summary>Verifies that missing or unsupported ServerScene scheduling modes are rejected.</summary>
    [Test]
    public void ServerSceneSchedulingModeIsRequiredAndRejectsUnknownValues()
    {
        const string missingSchedulingModeJson =
            "{\"id\":1,\"Process\":1,\"Zone\":1,\"SceneType\":\"None\",\"Name\":\"Missing\",\"OuterPort\":0}";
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
        Assert.That(sceneConfigs, Is.Not.Empty);
        foreach (ServerScene sceneConfig in sceneConfigs)
        {
            Assert.That(sceneConfig.RootSchedulingMode, Is.EqualTo(EServerRootSchedulingMode.MainThread));
        }
    }

    /// <summary>Verifies that invalid scheduling input does not consume a generated Root identifier.</summary>
    [Test]
    public void InvalidSchedulingModeDoesNotConsumeGeneratedRootId()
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
                    (ERootSchedulingMode)999));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                rootManager.Create(ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "invalid",
                    (ERootSchedulingMode)999, true));

            int rootId = rootManager.Create(ROOT_ZONE, ELogicSceneType.None, "valid")
                .GetAwaiter().GetResult();
            Assert.That(rootId, Is.EqualTo(FIRST_GENERATED_ROOT_ID));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies legacy scheduling fallback, per-Root precedence, and child owner inheritance.</summary>
    [Test]
    public async Task LegacySchedulingConfigurationYieldsToPerRootModeAndIsInheritedByChildren()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            rootManager.ConfigureRootScheduling(ELogicSceneType.None, ERootSchedulingMode.DedicatedThread);
            await rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(LegacySchedulingConfigurationYieldsToPerRootModeAndIsInheritedByChildren));
            await rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(LegacySchedulingConfigurationYieldsToPerRootModeAndIsInheritedByChildren),
                ERootSchedulingMode.MainThread);
            Root dedicatedRoot = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Root mainThreadRoot = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Root child = dedicatedRoot.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None,
                nameof(LegacySchedulingConfigurationYieldsToPerRootModeAndIsInheritedByChildren));

            Assert.That(dedicatedRoot.SchedulingMode, Is.EqualTo(ERootSchedulingMode.DedicatedThread));
            Assert.That(mainThreadRoot.SchedulingMode, Is.EqualTo(ERootSchedulingMode.MainThread));
            Assert.That(dedicatedRoot.OwnerThreadId, Is.EqualTo(dedicatedRoot.ActualOwnerThreadId));
            Assert.That(child.SchedulingMode, Is.EqualTo(ERootSchedulingMode.DedicatedThread));
            Assert.That(child.OwnerThreadId, Is.EqualTo(dedicatedRoot.OwnerThreadId));
            Assert.That(child.ActualOwnerThreadId, Is.EqualTo(dedicatedRoot.ActualOwnerThreadId));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Verifies per-row scheduling independence and the default for callers without an explicit mode.</summary>
    [Test]
    public async Task ServerSceneRowsSelectSchedulingPerRootAndDefaultCallersStayOnMainThread()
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
            await rootManager.Create(mainThreadScene.Id, mainThreadScene.Zone, mainThreadScene.LogicSceneType,
                mainThreadScene.Name, mainThreadScene.RootOwnerSchedulingMode);
            await rootManager.Create(dedicatedThreadScene.Id, dedicatedThreadScene.Zone,
                dedicatedThreadScene.LogicSceneType, dedicatedThreadScene.Name,
                dedicatedThreadScene.RootOwnerSchedulingMode);
            await rootManager.Create(CHILD_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ServerSceneRowsSelectSchedulingPerRootAndDefaultCallersStayOnMainThread));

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

    private static ServerScene createServerScene(int id, int schedulingMode)
    {
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id,
            Process = ROOT_ZONE,
            Zone = ROOT_ZONE,
            SceneType = nameof(ELogicSceneType.None),
            Name = nameof(ServerSceneRowsSelectSchedulingPerRootAndDefaultCallersStayOnMainThread),
            OuterPort = 0,
            RootSchedulingMode = schedulingMode,
        }));

        ServerScene scene = ServerScene.DeserializeServerScene(document.RootElement);
        scene.EndInit();
        return scene;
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

    /// <summary>Internal RPCs to an initializing Root receive a RootNotReady response.</summary>
    [Test]
    public void InitializingInternalRootRejectsRpc()
    {
        const int EXPECTED_ROOT_NOT_READY = 200004;
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        MessageDispatcher dispatcher = new MessageDispatcher();
        Options options = new Options { Process = ROOT_ZONE };
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Root? target = null;
        try
        {
            registerSingleton.Invoke(options, null);
            Log.Logger = logger;
            registerSingleton.Invoke(messages, null);
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            InternalPingHandler.Count = 0;
            InternalLocationHandler.Count = 0;
            InternalRequestHandler.Count = 0;
            this.root.Scene.AddComponent<NetworkEntityManagerComponent>();
            ProcessInnerMessageProxy sender = this.root.Scene.AddComponent<ProcessInnerMessageProxy>();
            target = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Map, "internal-test" });
            target.BeginInitialization();
            target.Scene.AddComponent<NetworkEntityManagerComponent>();
            target.Scene.AddComponent<TimerComponent>();
            ProcessInnerMessageProxy targetProxy = target.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);

            ETTask<IResponse> call = sender.Call(new ActorAddress(target.RootAddress), new ObjectAddRequest());
            earlyUpdate(target);
            update(target);
            earlyUpdate(this.root);
            update(this.root);

            Assert.That(call.IsCompleted, Is.True, "An initializing Root must respond without waiting for Ready.");
            Assert.That(call.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));

            sender.Send(new ActorAddress(target.RootAddress), new PingMessage());
            Assert.That(logger.Warnings.Any(warning => warning.Contains(nameof(PingMessage))
                && warning.Contains(target.RootAddress.ToString())
                && warning.Contains(this.root.RootAddress.ToString())), Is.True,
                "A rejected one-way message must be diagnosed without entering the target queue.");
            List<ProcessMessageInfo> pendingMessages = new List<ProcessMessageInfo>();
            messages.Fetch(target.Id, pendingMessages, 1000);
            Assert.That(pendingMessages, Is.Empty, "A rejected one-way message must not enter the target queue.");
            earlyUpdate(target);
            update(target);
            Assert.That(logger.Warnings.Any(warning => warning.Contains(nameof(PingMessage))
                && warning.Contains(target.RootAddress.ToString())
                && warning.Contains(this.root.RootAddress.ToString())), Is.True,
                "A rejected one-way message must identify the target, type and sender.");
            Assert.That(InternalPingHandler.Count, Is.Zero);
            RootInitializationGateComponent gate = target.Scene.GetComponent<RootInitializationGateComponent>();
            gate.AllowMessage(typeof(ObjectAddRequest), ERootMessageIngress.Internal);
            ETTask<IResponse> allowlistedCall = sender.Call(new ActorAddress(target.RootAddress),
                new ObjectAddRequest(), false);
            earlyUpdate(target);
            update(target);
            earlyUpdate(this.root);
            update(this.root);
            Assert.That(allowlistedCall.IsCompleted, Is.True,
                "An allowlisted RPC must be rejected during initialization.");
            Assert.That(allowlistedCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));
            Assert.That(InternalRequestHandler.Count, Is.Zero,
                "An initialization allowlist must not dispatch ordinary RPC requests.");
            gate.AllowMessage(typeof(PingMessage), ERootMessageIngress.External);
            sender.Send(new ActorAddress(target.RootAddress), new PingMessage());
            earlyUpdate(target);
            update(target);
            Assert.That(InternalPingHandler.Count, Is.Zero, "External permission must not admit internal messages.");
            gate.AllowMessage(typeof(PingMessage), ERootMessageIngress.Internal);
            sender.Send(new ActorAddress(target.RootAddress), new PingMessage());
            earlyUpdate(target);
            update(target);
            Assert.That(InternalPingHandler.Count, Is.EqualTo(1), "Explicit internal permission must admit the message.");

            ObjectAddRequest outbound = new ObjectAddRequest();
            ETTask<IResponse> pending = targetProxy.Call(new ActorAddress(this.root.RootAddress), outbound);
            ActorAddress responseAddress = new ActorAddress(target.RootAddress, 0);
            messages.Enqueue(this.root.RootAddress, responseAddress, new ObjectRemoveResponse { RpcId = outbound.RpcId });
            earlyUpdate(target);
            update(target);
            Assert.That(pending.IsCompleted, Is.False, "A response of the wrong type must not complete the RPC.");
            messages.Enqueue(new RootAddress(ROOT_ZONE, CHILD_ROOT_ID), responseAddress,
                new ObjectAddResponse { RpcId = outbound.RpcId });
            earlyUpdate(target);
            update(target);
            Assert.That(pending.IsCompleted, Is.False, "A response from a different Root must not complete the RPC.");
            messages.Enqueue(this.root.RootAddress, responseAddress, new ObjectAddResponse { RpcId = outbound.RpcId });
            earlyUpdate(target);
            update(target);
            Assert.That(pending.IsCompleted, Is.True, "A matching response must complete the outstanding RPC.");
            Assert.That(pending.GetAwaiter().GetResult(), Is.InstanceOf<ObjectAddResponse>());

            ETTask<IResponse> queuedCall = sender.Call(new ActorAddress(target.RootAddress), new ObjectAddRequest(), false);
            sender.Send(new ActorAddress(target.RootAddress), new C2M_CharacterMoveData());
            MethodInfo completeInitialization = typeof(Root).GetMethod("CompleteInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.CompleteInitialization was not found.");
            completeInitialization.Invoke(target, null);
            earlyUpdate(target);
            update(target);
            earlyUpdate(this.root);
            update(this.root);
            Assert.That(queuedCall.IsCompleted, Is.True);
            Assert.That(queuedCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY),
                "A request received before Ready must not be replayed after initialization.");
            Assert.That(InternalLocationHandler.Count, Is.Zero, "One-way messages received before Ready must not be replayed.");
            sender.Send(new ActorAddress(target.RootAddress), new PingMessage());
            earlyUpdate(target);
            update(target);
            Assert.That(InternalPingHandler.Count, Is.EqualTo(2), "Ready Roots must route internal messages normally.");
        }
        finally
        {
            target?.Dispose();
            this.root.Scene.RemoveComponent<ProcessInnerMessageProxy>();
            this.root.Scene.RemoveComponent<NetworkEntityManagerComponent>();
            dispatcher.Dispose();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A failed Root rejects requests while processing only matching RPC responses.</summary>
    [Test]
    public void FailedInternalRootRejectsRpcWithoutUpdating()
    {
        const int EXPECTED_ROOT_NOT_READY = ErrorCode.ERR_ROOT_NOT_READY;
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        Options options = new Options { Process = ROOT_ZONE };
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Root? target = null;
        Root? requestDestination = null;
        try
        {
            Log.Logger = logger;
            InternalPingHandler.Count = 0;
            registerSingleton.Invoke(options, null);
            registerSingleton.Invoke(messages, null);
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            ProcessInnerMessageProxy sender = this.root.Scene.AddComponent<ProcessInnerMessageProxy>();
            target = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Map, "failed-internal-test" });
            target.BeginInitialization();
            ETTask<IResponse> preRouteCall = sender.Call(new ActorAddress(target.RootAddress), new ObjectAddRequest(), false);
            earlyUpdate(this.root);
            update(this.root);
            Assert.That(preRouteCall.IsCompleted, Is.True);
            Assert.That(preRouteCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY),
                "A known initializing Root without a route must reject RPCs as not ready.");
            target.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(ObjectAddRequest), ERootMessageIngress.Internal);
            target.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(PingMessage), ERootMessageIngress.Internal);
            ETTask<IResponse> queuedCall = sender.Call(new ActorAddress(target.RootAddress), new ObjectAddRequest(), false);
            sender.Send(new ActorAddress(target.RootAddress), new PingMessage());
            requestDestination = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID, ROOT_ZONE, ELogicSceneType.Map, "failed-rpc-destination-test" });
            ProcessInnerMessageProxy requestDestinationProxy =
                requestDestination.Scene.AddComponent<ProcessInnerMessageProxy>();
            ProcessInnerMessageProxy failedProxy = target.Scene.GetComponent<ProcessInnerMessageProxy>();
            ObjectAddRequest initializingRequest = new ObjectAddRequest();
            ETTask<IResponse> initializingCall = failedProxy.Call(
                new ActorAddress(requestDestination.RootAddress), initializingRequest, 0, false);
            IResponse initializingUnmatchedResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectAddRequest), initializingRequest.RpcId + 100, ErrorCode.ERR_Success);
            requestDestinationProxy.Reply(target.RootAddress, initializingUnmatchedResponse);
            IResponse initializingMatchingResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectAddRequest), initializingRequest.RpcId, ErrorCode.ERR_Success);
            requestDestinationProxy.Reply(target.RootAddress, initializingMatchingResponse);

            MethodInfo failInitialization = typeof(Root).GetMethod("FailInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.FailInitialization was not found.");
            failInitialization.Invoke(target, null);

            ETTask<IResponse> call = sender.Call(new ActorAddress(target.RootAddress), new ObjectAddRequest(), false);
            earlyUpdate(this.root);
            update(this.root);

            ObjectAddRequest outstandingRequest = new ObjectAddRequest();
            ETTask<IResponse> outstandingCall = failedProxy.Call(
                new ActorAddress(this.root.RootAddress), outstandingRequest, 0, false);
            IResponse unmatchedResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectAddRequest), outstandingRequest.RpcId + 1, ErrorCode.ERR_Success);
            sender.Reply(target.RootAddress, unmatchedResponse);
            earlyUpdate(target);
            update(target);
            Assert.That(outstandingCall.IsCompleted, Is.False,
                "A failed Root must ignore responses that do not match an outstanding RPC.");
            IResponse matchingResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectAddRequest), outstandingRequest.RpcId, ErrorCode.ERR_Success);
            sender.Reply(target.RootAddress, matchingResponse);
            earlyUpdate(target);
            update(target);

            Assert.That(outstandingCall.IsCompleted, Is.True,
                "A failed Root must still complete an outstanding RPC from a matching response.");
            Assert.That(outstandingCall.GetAwaiter().GetResult().RpcId, Is.EqualTo(outstandingRequest.RpcId));
            Assert.That(initializingCall.IsCompleted, Is.True,
                "A response queued before failure must remain available to an outstanding RPC.");
            Assert.That(initializingCall.GetAwaiter().GetResult().RpcId, Is.EqualTo(initializingRequest.RpcId));
            Assert.That(queuedCall.IsCompleted, Is.True, "A failed Root must reject requests queued before failure.");
            Assert.That(queuedCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));
            Assert.That(call.IsCompleted, Is.True, "A failed Root cannot rely on its own message pump to reject RPCs.");
            Assert.That(call.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));
            Assert.That(logger.Warnings.Any(warning => warning.Contains(nameof(PingMessage))
                && warning.Contains(target.RootAddress.ToString())
                && warning.Contains(this.root.RootAddress.ToString())), Is.True,
                "A one-way message queued before failure must be discarded and diagnosed.");
            Assert.That(InternalPingHandler.Count, Is.Zero,
                "A failed Root must not run ordinary internal message handlers.");
        }
        finally
        {
            requestDestination?.Dispose();
            target?.Dispose();
            this.root.Scene.RemoveComponent<ProcessInnerMessageProxy>();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A cross-process MessageSender call passes through the local Main and returns the payload response.</summary>
    [Test]
    public void MessageSenderCallRoutesThroughMainGateway()
    {
        const int REMOTE_PROCESS = 2;
        const int REMOTE_ROOT = 900;
        const int EXPECTED_ERROR = 0;
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        MessageDispatcher dispatcher = new MessageDispatcher();
        Options options = new Options
        {
            Process = ROOT_ZONE,
            InternalMessageForwardTimeoutMS = 3000,
        };
        Root? main = null;
        Root? caller = null;
        UdpNetDriver? peer = new UdpNetDriver();
        bool oneWayReceived = false;
        int expectedRpcId = 0;
        try
        {
            registerSingleton.Invoke(options, null);
            registerSingleton.Invoke(messages, null);
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            MemoryPackSerializerRegister.Init();
            TimeInfo.Instance.Init();
            TimeInfo.Instance.Update();

            int peerPort = getAvailableUdpPort();
            int mainPort = getAvailableUdpPort();
            peer.InitServer(new IPEndPoint(IPAddress.Loopback, peerPort));
            peer.OnConnectionReceive += (connectionId, buffer) =>
            {
                try
                {
                    ActorAddress returnAddress = MessageSerializer.ReadInternalAddress(buffer);
                    MessageObject received = MessageSerializer.NetStreamToMessage(buffer).Item2;
                    if (received is InternalMessageCallEnvelope callEnvelope)
                    {
                        Assert.That(callEnvelope.TargetAddress, Is.EqualTo(new ActorAddress(
                            REMOTE_PROCESS, REMOTE_ROOT, ActorAddress.CFirstInstanceId)));
                        Assert.That(callEnvelope.OriginRoot,
                            Is.EqualTo(new RootAddress(options.Process, SECOND_MANAGED_ROOT_ID)));
                        Assert.That(callEnvelope.OriginRpcId, Is.GreaterThan(0));
                        expectedRpcId = callEnvelope.OriginRpcId;
                        MessageObject request = MessageSerializer.DeserializePayload(
                            callEnvelope.PayloadOpcode, callEnvelope.Payload);
                        Assert.That(request, Is.InstanceOf<ObjectAddRequest>());

                        InternalMessageCallResponse response = new()
                        {
                            RpcId = callEnvelope.RpcId,
                            Payload = MessageSerializer.SerializePayload(new ObjectAddResponse
                            {
                                Error = EXPECTED_ERROR,
                                RpcId = expectedRpcId,
                            }, out ushort responseOpcode),
                            PayloadOpcode = responseOpcode,
                        };
                        peer.Send(connectionId, MessageSerializer.MessageToNetStream(peer, returnAddress, response), true);
                    }
                    else
                    {
                        Assert.That(received, Is.InstanceOf<InternalMessageSendEnvelope>());
                        InternalMessageSendEnvelope sendEnvelope = (InternalMessageSendEnvelope)received;
                        Assert.That(sendEnvelope.TargetAddress, Is.EqualTo(new ActorAddress(
                            REMOTE_PROCESS, REMOTE_ROOT, ActorAddress.CFirstInstanceId)));
                        Assert.That(MessageSerializer.DeserializePayload(sendEnvelope.PayloadOpcode,
                            sendEnvelope.Payload), Is.InstanceOf<PingMessage>());
                        oneWayReceived = true;
                    }
                }
                finally
                {
                    buffer.Dispose();
                }
            };

            configManager.Tables.TbServerProcess.DataMap.Add(REMOTE_PROCESS,
                new ServerProcess(JsonDocument.Parse($$"""{"id":{{REMOTE_PROCESS}},"MachineId":1,"Port":{{peerPort}}}""")
                    .RootElement));

            main = (Root)rootConstructor.Invoke(new object[]
                { InternalMessageGateway.ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, "gateway-main-test" });
            main.BeginInitialization();
            main.Scene.AddComponent<NetworkEntityManagerComponent>();
            main.Scene.AddComponent<TimerComponent>();
            main.Scene.AddComponent<ProcessInnerMessageProxy>();
            main.Scene.AddComponent<MessageSender>();
            main.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            main.Scene.AddComponent<NetworkComponent, NetworkServerParam>(new NetworkServerParam
            {
                BindEndPoint = new IPEndPoint(IPAddress.Loopback, mainPort),
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            MethodInfo completeInitialization = typeof(Root).GetMethod("CompleteInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.CompleteInitialization was not found.");
            completeInitialization.Invoke(main, null);

            caller = (Root)rootConstructor.Invoke(new object[]
                { SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Gate, "gateway-caller-test" });
            caller.Scene.AddComponent<TimerComponent>();
            caller.Scene.AddComponent<ProcessInnerMessageProxy>();
            MessageSender sender = caller.Scene.AddComponent<MessageSender>();
            ObjectAddRequest request = new ObjectAddRequest();
            ETTask<IResponse> call = sender.Call(new ActorAddress(REMOTE_PROCESS, REMOTE_ROOT),
                request, MESSAGE_TEST_RPC_TIMEOUT_MILLISECONDS, needException: false);
            Stopwatch deadline = Stopwatch.StartNew();
            while (!call.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(GATEWAY_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                peer.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }

            Assert.That(call.IsCompleted, Is.True, "The gateway did not complete the cross-process RPC.");
            IResponse response = call.GetAwaiter().GetResult();
            Assert.That(response, Is.InstanceOf<ObjectAddResponse>());
            Assert.That(response.Error, Is.EqualTo(EXPECTED_ERROR));
            Assert.That(expectedRpcId, Is.GreaterThan(0));
            Assert.That(request.RpcId, Is.EqualTo(expectedRpcId));
            Assert.That(response.RpcId, Is.EqualTo(expectedRpcId));

            sender.Send(new ActorAddress(REMOTE_PROCESS, REMOTE_ROOT), new PingMessage());
            deadline.Restart();
            while (!oneWayReceived && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                peer.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(oneWayReceived, Is.True, "One-way traffic must also be forwarded by Main.");
        }
        finally
        {
            caller?.Dispose();
            main?.Dispose();
            peer?.Dispose();
            dispatcher.Dispose();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
        }
    }

    /// <summary>An initializing Main responds to a routed internal RPC over UDP.</summary>
    [Test]
    public void InitializingMainRejectsInternalRpcOverUdp()
    {
        const int EXPECTED_ROOT_NOT_READY = 200004;
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        Options options = new Options { Process = ROOT_ZONE };
        MessageDispatcher dispatcher = new MessageDispatcher();
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Root? main = null;
        Root? caller = null;
        Root? target = null;
        Root? failedTarget = null;
        Root? preRouteTarget = null;
        Root? replacementTarget = null;
        try
        {
            Log.Logger = logger;
            registerSingleton.Invoke(options, null);
            registerSingleton.Invoke(messages, null);
            MemoryPackSerializerRegister.Init();
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            InternalPingHandler.Count = 0;
            InternalLocationHandler.Count = 0;
            InternalRequestHandler.Count = 0;
            TimeInfo.Instance.Init();
            TimeInfo.Instance.Update();
            int port;
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            }

            main = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, "internal-main-test" });
            main.BeginInitialization();
            main.Scene.AddComponent<NetworkEntityManagerComponent>();
            main.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            main.Scene.AddComponent<TimerComponent>();
            ProcessInnerMessageProxy mainProxy = main.Scene.AddComponent<ProcessInnerMessageProxy>();
            main.Scene.AddComponent<NetworkComponent, NetworkServerParam>(new NetworkServerParam
            {
                BindEndPoint = new IPEndPoint(IPAddress.Loopback, port),
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            caller = (Root)rootConstructor.Invoke(new object[]
                { SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Gate, "internal-caller-test" });
            caller.Scene.AddComponent<TimerComponent>();
            NetworkComponent client = caller.Scene.AddComponent<NetworkComponent, NetworkClientParam>(new NetworkClientParam
            {
                AddressFamily = AddressFamily.InterNetwork,
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            Session session = client.CreateConnection(new IPEndPoint(IPAddress.Loopback, port));
            session.IsInternal = true;
            ActorAddress address = new ActorAddress(main.RootAddress);
            NetworkComponent mainNetwork = main.Scene.GetComponent<NetworkComponent>();
            ETCancellationToken cancellation = new ETCancellationToken();
            ETTask<IResponse> canceledCall = session.Call(
                address, new ObjectAddRequest(), MESSAGE_TEST_RPC_TIMEOUT_MILLISECONDS, cancellation);
            cancellation.Cancel();
            Assert.That(canceledCall.IsCompleted, Is.True, "Canceling a timed RPC must complete its waiter.");
            Bliss.TaskAbortedException canceled = Assert.Throws<Bliss.TaskAbortedException>(
                () => canceledCall.GetAwaiter().GetResult())!;
            Assert.That(canceled.ETCancellationToken, Is.SameAs(cancellation));
            ETTask<IResponse> alreadyCanceledCall = session.Call(
                address, new ObjectAddRequest(), MESSAGE_TEST_RPC_TIMEOUT_MILLISECONDS, cancellation);
            Assert.That(alreadyCanceledCall.IsCompleted, Is.True);
            Bliss.TaskAbortedException alreadyCanceled = Assert.Throws<Bliss.TaskAbortedException>(
                () => alreadyCanceledCall.GetAwaiter().GetResult())!;
            Assert.That(alreadyCanceled.ETCancellationToken, Is.SameAs(cancellation));
            ETTask<IResponse> alreadyCanceledWithoutExceptions = session.Call(
                address, new ObjectAddRequest(), MESSAGE_TEST_RPC_TIMEOUT_MILLISECONDS, cancellation, needException: false);
            Assert.That(alreadyCanceledWithoutExceptions.GetAwaiter().GetResult().Error,
                Is.EqualTo(ErrorCode.ERR_TASK_ABORTED));

            ETTask<IResponse> call = session.Call(address, new ObjectAddRequest(), 0);
            Stopwatch deadline = Stopwatch.StartNew();
            while (!call.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }

            Assert.That(call.IsCompleted, Is.True, "Main must reject the RPC while initializing.");
            Assert.That(call.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));

            main.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(ObjectAddRequest), ERootMessageIngress.Internal);
            ETTask<IResponse> allowlistedMainCall = session.Call(address, new ObjectAddRequest(), 0, needException: false);
            deadline.Restart();
            while (!allowlistedMainCall.IsCompleted
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(allowlistedMainCall.IsCompleted, Is.True,
                "Main must reject an allowlisted RPC while initializing.");
            Assert.That(allowlistedMainCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));

            target = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID, ROOT_ZONE, ELogicSceneType.Map, "internal-destination-test" });
            target.BeginInitialization();
            target.Scene.AddComponent<NetworkEntityManagerComponent>();
            target.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            InternalMessageSendEnvelope mainRejectedEnvelope = new InternalMessageSendEnvelope
            {
                OriginRoot = caller.RootAddress,
                TargetAddress = new ActorAddress(target.RootAddress),
                Payload = MessageSerializer.SerializePayload(new PingMessage(), out ushort mainPingOpcode),
                PayloadOpcode = mainPingOpcode,
            };
            int warningCountBeforeMainReject = logger.Warnings.Count;
            session.Send(address, mainRejectedEnvelope);
            deadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "The one-way envelope must reach the unready Main over UDP.");
            earlyUpdate(main);
            update(main);
            Assert.That(logger.Warnings.Skip(warningCountBeforeMainReject).Any(warning =>
                warning.Contains(target.RootAddress.ToString())
                && warning.Contains(nameof(PingMessage))
                && warning.Contains(caller.RootAddress.ToString())), Is.True,
                $"Main must diagnose an unready gateway envelope with its target, business type and original sender. Warnings: {string.Join("; ", logger.Warnings.Skip(warningCountBeforeMainReject))}");

            MethodInfo completeInitialization = typeof(Root).GetMethod("CompleteInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.CompleteInitialization was not found.");
            completeInitialization.Invoke(main, null);
            preRouteTarget = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID + 2, ROOT_ZONE, ELogicSceneType.Map, "pre-route-test" });
            preRouteTarget.BeginInitialization();
            ETTask<IResponse> preRouteCall = session.Call(new ActorAddress(preRouteTarget.RootAddress),
                new ObjectAddRequest(), 0, needException: false);
            deadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "The RPC must arrive before the target route is registered.");
            preRouteTarget.Scene.AddComponent<NetworkEntityManagerComponent>();
            preRouteTarget.Scene.AddComponent<ProcessInnerMessageProxy>();
            preRouteTarget.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            completeInitialization.Invoke(preRouteTarget, null);
            deadline.Restart();
            while (!preRouteCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(preRouteTarget);
                update(preRouteTarget);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(preRouteCall.IsCompleted, Is.True);
            Assert.That(preRouteCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY),
                "A message received before route registration must not execute after Ready.");
            Assert.That(InternalRequestHandler.Count, Is.Zero);
            ActorAddress targetAddress = new ActorAddress(target.RootAddress);
            ETTask<IResponse> targetCall = session.Call(targetAddress, new ObjectAddRequest(), 0);
            deadline.Restart();
            while (!targetCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(target);
                update(target);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(targetCall.IsCompleted, Is.True, "Main must forward to the target Root.");
            Assert.That(targetCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));
            Assert.That(InternalRequestHandler.Count, Is.Zero, "A rejected RPC must not execute its handler.");

            session.Send(targetAddress, new PingMessage());
            deadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "The message must arrive before the target becomes Ready.");
            completeInitialization.Invoke(target, null);
            earlyUpdate(main);
            update(main);
            earlyUpdate(target);
            update(target);
            Assert.That(InternalPingHandler.Count, Is.Zero, "A message received before target Ready must not be replayed.");
            session.Send(targetAddress, new PingMessage());
            deadline.Restart();
            while (InternalPingHandler.Count == 0 && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(target);
                update(target);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(InternalPingHandler.Count, Is.EqualTo(1), "Ready Main must route one-way traffic to the target.");
            session.Send(targetAddress, new C2M_CharacterMoveData());
            deadline.Restart();
            while (InternalLocationHandler.Count == 0 && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(target);
                update(target);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(InternalLocationHandler.Count, Is.EqualTo(1), "Location messages must remain one-way.");
            Assert.That(mainProxy.RpcInfos, Is.Empty, "One-way messages must not leave an outstanding internal RPC.");

            ETTask<IResponse> readyCall = session.Call(targetAddress, new ObjectAddRequest(), 0);
            deadline.Restart();
            while (!readyCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(target);
                update(target);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(readyCall.IsCompleted, Is.True, "Ready target must reply to the forwarded RPC.");
            Assert.That(readyCall.GetAwaiter().GetResult().Error, Is.Zero);
            Assert.That(InternalRequestHandler.Count, Is.EqualTo(1));

            ActorAddress missingActor = new ActorAddress(target.RootAddress, long.MaxValue);
            ETTask<IResponse> missingCall = session.Call(missingActor, new ObjectAddRequest(), 0, needException: false);
            deadline.Restart();
            while (!missingCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(target);
                update(target);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(missingCall.IsCompleted, Is.True, "Main must relay an actor-not-found response.");
            Assert.That(missingCall.GetAwaiter().GetResult().Error, Is.EqualTo(ErrorCode.ERR_ACTOR_NOT_FOUND));

            failedTarget = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID + 1, ROOT_ZONE, ELogicSceneType.Map, "failed-destination-test" });
            failedTarget.BeginInitialization();
            failedTarget.Scene.AddComponent<ProcessInnerMessageProxy>();
            failedTarget.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(ObjectAddRequest), ERootMessageIngress.Internal);
            ETTask<IResponse> failedCall = session.Call(new ActorAddress(failedTarget.RootAddress),
                new ObjectAddRequest(), 0, needException: false);
            deadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "The RPC must arrive while the target allows it.");
            MethodInfo failInitialization = typeof(Root).GetMethod("FailInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.FailInitialization was not found.");
            failInitialization.Invoke(failedTarget, null);
            deadline.Restart();
            while (!failedCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(failedCall.IsCompleted, Is.True, "Main must relay a target's failure rejection.");
            Assert.That(failedCall.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));

            InternalMessageSendEnvelope sendEnvelope = new InternalMessageSendEnvelope
            {
                OriginRoot = caller.RootAddress,
                TargetAddress = new ActorAddress(failedTarget.RootAddress),
                Payload = MessageSerializer.SerializePayload(new PingMessage(), out ushort pingOpcode),
                PayloadOpcode = pingOpcode,
            };
            session.Send(new ActorAddress(main.RootAddress), sendEnvelope);
            deadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "The one-way envelope must reach Main over UDP.");
            earlyUpdate(main);
            update(main);
            Assert.That(logger.Warnings.Any(warning => warning.Contains(failedTarget.RootAddress.ToString())
                && warning.Contains(nameof(PingMessage))
                && warning.Contains(caller.RootAddress.ToString())), Is.True,
                $"A gateway rejection must identify the original Root sender. Warnings: {string.Join("; ", logger.Warnings)}");

            replacementTarget = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID + 3, ROOT_ZONE, ELogicSceneType.Map, "old-destination-test" });
            replacementTarget.Scene.AddComponent<NetworkEntityManagerComponent>();
            replacementTarget.Scene.AddComponent<ProcessInnerMessageProxy>();
            replacementTarget.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            ETTask<IResponse> replacedCall = session.Call(new ActorAddress(replacementTarget.RootAddress),
                new ObjectAddRequest(), 0, needException: false);
            deadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "The RPC must arrive before the target is replaced.");
            replacementTarget.Dispose();
            replacementTarget = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID + 3, ROOT_ZONE, ELogicSceneType.Map, "new-destination-test" });
            replacementTarget.Scene.AddComponent<NetworkEntityManagerComponent>();
            replacementTarget.Scene.AddComponent<ProcessInnerMessageProxy>();
            replacementTarget.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            deadline.Restart();
            while (!replacedCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(replacementTarget);
                update(replacementTarget);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(replacedCall.IsCompleted, Is.True);
            Assert.That(replacedCall.GetAwaiter().GetResult().Error, Is.EqualTo(ErrorCode.ERR_ACTOR_NOT_FOUND),
                "A message must not be replayed into a replacement Root with the same ID.");
            Assert.That(InternalRequestHandler.Count, Is.EqualTo(1));

            ETTask<IResponse> queuedBeforeReplacement = session.Call(new ActorAddress(replacementTarget.RootAddress),
                new ObjectAddRequest(), 0, needException: false);
            deadline.Restart();
            while (mainProxy.RpcInfos.Count == 0 && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainProxy.RpcInfos, Is.Not.Empty, "Main must have forwarded the RPC to the old Root.");
            replacementTarget.Dispose();
            replacementTarget = (Root)rootConstructor.Invoke(new object[]
                { CHILD_ROOT_ID + 3, ROOT_ZONE, ELogicSceneType.Map, "next-destination-test" });
            replacementTarget.Scene.AddComponent<NetworkEntityManagerComponent>();
            replacementTarget.Scene.AddComponent<ProcessInnerMessageProxy>();
            replacementTarget.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            deadline.Restart();
            while (!queuedBeforeReplacement.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(replacementTarget);
                update(replacementTarget);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(queuedBeforeReplacement.IsCompleted, Is.True,
                "A request queued for a destroyed Root must not remain pending.");
            Assert.That(queuedBeforeReplacement.GetAwaiter().GetResult().Error, Is.EqualTo(ErrorCode.ERR_ACTOR_NOT_FOUND));
            Assert.That(InternalRequestHandler.Count, Is.EqualTo(1));
        }
        finally
        {
            caller?.Dispose();
            replacementTarget?.Dispose();
            preRouteTarget?.Dispose();
            failedTarget?.Dispose();
            target?.Dispose();
            main?.Dispose();
            dispatcher.Dispose();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A failed Main rejects internal RPCs received over UDP.</summary>
    [Test]
    public void FailedMainRejectsInternalRpcOverUdp()
    {
        const int EXPECTED_ROOT_NOT_READY = ErrorCode.ERR_ROOT_NOT_READY;
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        MessageDispatcher dispatcher = new MessageDispatcher();
        Options options = new Options { Process = ROOT_ZONE };
        ILogger previousLogger = Log.Logger;
        Root? main = null;
        Root? caller = null;
        try
        {
            Log.Logger = new RecordingLogger();
            registerSingleton.Invoke(options, null);
            registerSingleton.Invoke(messages, null);
            MemoryPackSerializerRegister.Init();
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            TimeInfo.Instance.Init();
            TimeInfo.Instance.Update();

            int port;
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            }

            main = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, "failed-internal-main-test" });
            main.BeginInitialization();
            main.Scene.AddComponent<ProcessInnerMessageProxy>();
            main.Scene.AddComponent<NetworkComponent, NetworkServerParam>(new NetworkServerParam
            {
                BindEndPoint = new IPEndPoint(IPAddress.Loopback, port),
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            MethodInfo failInitialization = typeof(Root).GetMethod("FailInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.FailInitialization was not found.");
            failInitialization.Invoke(main, null);

            caller = (Root)rootConstructor.Invoke(new object[]
                { SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Gate, "failed-internal-caller-test" });
            NetworkComponent client = caller.Scene.AddComponent<NetworkComponent, NetworkClientParam>(new NetworkClientParam
            {
                AddressFamily = AddressFamily.InterNetwork,
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            Session session = client.CreateConnection(new IPEndPoint(IPAddress.Loopback, port));
            session.IsInternal = true;
            ETTask<IResponse> call = session.Call(new ActorAddress(main.RootAddress),
                new ObjectAddRequest(), 0, needException: false);
            Stopwatch deadline = Stopwatch.StartNew();
            while (!call.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                earlyUpdate(main);
                update(main);
                earlyUpdate(caller);
                update(caller);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }

            Assert.That(call.IsCompleted, Is.True, "A failed Main must process the internal ingress rejection.");
            Assert.That(call.GetAwaiter().GetResult().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));

            NetworkComponent mainNetwork = main.Scene.GetComponent<NetworkComponent>();
            Session mainSession = mainNetwork.Children.Values.OfType<Session>().Single();
            ObjectAddRequest pendingRequest = new ObjectAddRequest();
            ETTask<IResponse> pendingCall = mainSession.Call(
                new ActorAddress(caller.RootAddress), pendingRequest, 0, needException: false);
            IResponse unmatchedResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectAddRequest), pendingRequest.RpcId + 100, ErrorCode.ERR_Success);
            session.Send(new ActorAddress(main.RootAddress), (MessageObject)unmatchedResponse);
            Stopwatch responseDeadline = Stopwatch.StartNew();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && responseDeadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "Main must receive the unmatched response over UDP.");
            earlyUpdate(main);
            update(main);
            Assert.That(pendingCall.IsCompleted, Is.False, "Main must ignore responses with an unmatched RPC ID.");

            IResponse wrongTypeResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectRemoveRequest), pendingRequest.RpcId, ErrorCode.ERR_Success);
            session.Send(new ActorAddress(main.RootAddress), (MessageObject)wrongTypeResponse);
            responseDeadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && responseDeadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "Main must receive the wrong-type response over UDP.");
            earlyUpdate(main);
            update(main);
            Assert.That(pendingCall.IsCompleted, Is.False, "Main must ignore responses with the wrong response type.");

            IResponse matchingResponse = MessageOpcodeManager.Instance.CreateResponseBy(
                typeof(ObjectAddRequest), pendingRequest.RpcId, ErrorCode.ERR_Success);
            session.Send(new ActorAddress(main.RootAddress), (MessageObject)matchingResponse);
            responseDeadline.Restart();
            while (!mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage)
                && responseDeadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(mainNetwork.MainThreadOpQueue.Any(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.True, "Main must receive the matching response over UDP.");
            earlyUpdate(main);
            update(main);
            Assert.That(pendingCall.IsCompleted, Is.True, "Main must complete matching responses while failed.");
            Assert.That(pendingCall.GetAwaiter().GetResult().RpcId, Is.EqualTo(pendingRequest.RpcId));

            mainSession.FailPendingCallsOnDestroy = true;
            ObjectAddRequest disconnectedRequest = new ObjectAddRequest();
            ETTask<IResponse> disconnectedCall = mainSession.Call(
                new ActorAddress(caller.RootAddress), disconnectedRequest, 0, needException: false);
            mainSession.Dispose();
            Assert.That(disconnectedCall.IsCompleted, Is.True);
            IResponse disconnectedResponse = disconnectedCall.GetAwaiter().GetResult();
            Assert.That(disconnectedResponse.Error, Is.EqualTo(ConnectionError.ERR_RpcFail));
            Assert.That(disconnectedResponse.RpcId, Is.EqualTo(disconnectedRequest.RpcId));
        }
        finally
        {
            caller?.Dispose();
            main?.Dispose();
            dispatcher.Dispose();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Initializing external Roots respond to ordinary RPCs without running their handlers.</summary>
    [TestCase(ELogicSceneType.Gate)]
    [TestCase(ELogicSceneType.Realm)]
    public void InitializingExternalRootRejectsRpcOverUdp(ELogicSceneType sceneType)
    {
        const int EXPECTED_ROOT_NOT_READY = 200004;
        const int REQUEST_ID = 42;
        ILogger previousLogger = Log.Logger;
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        SessionMessageDispatcher dispatcher = new SessionMessageDispatcher();
        Root? externalRoot = null;
        using UdpNetDriver client = new UdpNetDriver();
        try
        {
            Log.Logger = new RecordingLogger();
            MemoryPackSerializerRegister.Init();
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            TimeInfo.Instance.Init();
            TimeInfo.Instance.Update();

            int port;
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            }

            externalRoot = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, sceneType, "external-test" });
            externalRoot.BeginInitialization();
            externalRoot.Scene.AddComponent<NetworkComponent, NetworkServerParam>(new NetworkServerParam
            {
                BindEndPoint = new IPEndPoint(IPAddress.Loopback, port),
                DriverType = ENetDriverType.Udp,
                UseNetThread = true,
            });
            client.InitClient(AddressFamily.InterNetwork);
            uint connectionId = client.CreateLocalConnectionId();
            client.CreateRemoteConnection(connectionId, new IPEndPoint(IPAddress.Loopback, port));
            MessageObject? received = null;
            List<MessageObject> receivedMessages = new List<MessageObject>();
            client.OnConnectionReceive += (_, buffer) =>
            {
                try
                {
                    received = MessageSerializer.NetStreamToMessage(buffer).Item2;
                    receivedMessages.Add(received);
                }
                finally
                {
                    buffer.Dispose();
                }
            };
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new C2G_EnterLevel { RpcId = REQUEST_ID }), true);
            Stopwatch deadline = Stopwatch.StartNew();
            while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }

            Assert.That(received, Is.InstanceOf<G2C_EnterLevel>(), "The initializing Root did not reject the RPC.");
            G2C_EnterLevel response = (G2C_EnterLevel)received!;
            Assert.That(response.RpcId, Is.EqualTo(REQUEST_ID));
            Assert.That(response.Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));

            if (sceneType == ELogicSceneType.Realm)
            {
                received = null;
                client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                    new C2R_Login { RpcId = REQUEST_ID, Account = "test", Password = "test" }), true);
                deadline.Restart();
                while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
                {
                    TimeInfo.Instance.Update();
                    client.Update();
                    earlyUpdate(externalRoot);
                    Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
                }
                Assert.That(received, Is.InstanceOf<R2C_Login>());
                Assert.That(((R2C_Login)received!).Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));
                Assert.That(((R2C_Login)received!).Message, Is.Null.Or.Empty);
            }

            NetworkComponent network = externalRoot.Scene.GetComponent<NetworkComponent>();
            Session serverSession = network.Children.Values.OfType<Session>().Single();
            received = null;
            ETTask<IResponse> outboundCall = serverSession.Call(new C2G_EnterLevel(), null);
            deadline.Restart();
            while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(received, Is.InstanceOf<C2G_EnterLevel>());
            int outboundId = ((C2G_EnterLevel)received!).RpcId;
            received = null;
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new G2C_Login { RpcId = outboundId }), true);
            deadline.Restart();
            while (deadline.Elapsed < TimeSpan.FromMilliseconds(200))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(outboundCall.IsCompleted, Is.False, "A response of the wrong type must not complete an RPC.");
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new G2C_EnterLevel { RpcId = outboundId }), true);
            deadline.Restart();
            while (!outboundCall.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(outboundCall.IsCompleted, Is.True, "A matching response must complete the outstanding RPC.");
            Assert.That(outboundCall.GetAwaiter().GetResult(), Is.InstanceOf<G2C_EnterLevel>());

            externalRoot.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(PingMessage), ERootMessageIngress.Internal);
            received = null;
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client, new PingMessage()), true);
            deadline.Restart();
            while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }

            Assert.That(received, Is.InstanceOf<S2C_RootNotReady>());
            S2C_RootNotReady notification = (S2C_RootNotReady)received!;
            Assert.That(notification.Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY));
            Assert.That(notification.RejectedOpcode, Is.EqualTo(OuterMessageOpcode.PingMessage));
            Assert.That(client.TryGetConnection(connectionId, out _), Is.True);

            received = null;
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client, new C2M_CharacterMoveData()), true);
            deadline.Restart();
            while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(received, Is.InstanceOf<S2C_RootNotReady>());
            Assert.That(((S2C_RootNotReady)received!).RejectedOpcode,
                Is.EqualTo(OuterMessageOpcode.C2M_CharacterMoveData));

            externalRoot.Scene.GetComponent<RootInitializationGateComponent>()
                .AllowMessage(typeof(PingMessage), ERootMessageIngress.External);
            received = null;
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new PingMessage { PacketId = REQUEST_ID }), true);
            deadline.Restart();
            while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(received, Is.InstanceOf<PongMessage>(), "An explicitly allowed message must reach its handler.");
            Assert.That(((PongMessage)received!).PacketId, Is.EqualTo(REQUEST_ID));

            received = null;
            receivedMessages.Clear();
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new C2G_EnterLevel { RpcId = REQUEST_ID + 1 }), true);
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new PingMessage { PacketId = REQUEST_ID + 2 }), true);
            deadline.Restart();
            while (network.MainThreadOpQueue.Count(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage) < 2
                && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(network.MainThreadOpQueue.Count(operation => operation.OpType == EMainTreadOpType.OnReceiveMessage),
                Is.EqualTo(2), "The messages were not received during initialization.");
            MethodInfo completeInitialization = typeof(Root).GetMethod("CompleteInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.CompleteInitialization was not found.");
            completeInitialization.Invoke(externalRoot, null);
            deadline.Restart();
            while (receivedMessages.Count < 2 && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }

            Assert.That(receivedMessages.OfType<G2C_EnterLevel>().Single().Error, Is.EqualTo(EXPECTED_ROOT_NOT_READY),
                "A request received before Ready must not be replayed as a business request.");
            Assert.That(receivedMessages.OfType<PongMessage>().Single().PacketId, Is.EqualTo(REQUEST_ID + 2),
                "An allowed message received before Ready must retain its captured policy.");

            received = null;
            client.Send(connectionId, MessageSerializer.MessageToNetStream(client,
                new PingMessage { PacketId = REQUEST_ID + 1 }), true);
            deadline.Restart();
            while (received == null && deadline.Elapsed < TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS))
            {
                TimeInfo.Instance.Update();
                client.Update();
                earlyUpdate(externalRoot);
                Thread.Sleep(MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS);
            }
            Assert.That(received, Is.InstanceOf<PongMessage>(), "Ready Roots must retain their normal routing.");
            Assert.That(((PongMessage)received!).PacketId, Is.EqualTo(REQUEST_ID + 1));
        }
        finally
        {
            externalRoot?.Dispose();
            dispatcher.Dispose();
            opcodes.Dispose();
            logMessages.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Callers can distinguish cooperative cancellation from a timeout.</summary>
    [Test]
    public void CancellationAndTimeoutHaveDistinctExceptionSemantics()
    {
        ETCancellationToken token = new ETCancellationToken();
        Bliss.TaskAbortedException cancellation = new Bliss.TaskAbortedException("Initialization canceled.", token);
        Bliss.TaskTimeoutException timeout = new Bliss.TaskTimeoutException("Initialization timed out.");

        Assert.That(RootManager.ROOT_INITIALIZATION_TIMEOUT_MILLISECONDS, Is.EqualTo(60000));
        Assert.That(RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS, Is.EqualTo(1000));
        Assert.That(RootManager.FATAL_CLEANUP_DEADLINE_MILLISECONDS, Is.EqualTo(5000));
        Assert.That(cancellation, Is.InstanceOf<OperationCanceledException>());
        Assert.That(cancellation.ETCancellationToken, Is.SameAs(token));
        Assert.That(timeout, Is.InstanceOf<TimeoutException>());
        Assert.That(timeout, Is.Not.InstanceOf<OperationCanceledException>());
        Assert.DoesNotThrow(() => new Invoke_RootInit().ThrowIfCancellationRequested());
    }

    /// <summary>A fatal transition cannot race past an in-progress startup success publication.</summary>
    [Test]
    public void FatalTransitionWaitsForStartupSuccessPublication()
    {
        RootManager manager = new RootManager();
        manager.Init();
        ManualResetEventSlim publicationStarted = new ManualResetEventSlim();
        ManualResetEventSlim finishPublication = new ManualResetEventSlim();
        ManualResetEventSlim fatalReportStarted = new ManualResetEventSlim();
        Task<bool> publication = null!;
        Task fatalReport = null!;
        try
        {
            publication = Task.Run(() => manager.TryRunIfNotStopping(() =>
            {
                publicationStarted.Set();
                finishPublication.Wait();
            }));
            Assert.That(publicationStarted.Wait(TimeSpan.FromMilliseconds(
                RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS)), Is.True);

            fatalReport = Task.Run(() =>
            {
                fatalReportStarted.Set();
                manager.ReportFatal(new InvalidOperationException("fatal during startup publication."));
            });
            Assert.That(fatalReportStarted.Wait(TimeSpan.FromMilliseconds(
                RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS)), Is.True);
            Assert.That(fatalReport.Wait(TimeSpan.FromMilliseconds(
                FATAL_PUBLICATION_LOCK_TEST_WAIT_MILLISECONDS)), Is.False);
            Assert.That(manager.IsStopping, Is.False);

            finishPublication.Set();
            Task.WaitAll(publication, fatalReport);

            Assert.That(publication.Result, Is.True);
            Assert.That(manager.IsStopping, Is.True);
        }
        finally
        {
            finishPublication.Set();
            if (publication != null && fatalReport != null)
            {
                Task.WaitAll(publication, fatalReport);
            }

            publicationStarted.Dispose();
            finishPublication.Dispose();
            fatalReportStarted.Dispose();
            manager.Dispose();
        }
    }

    /// <summary>An initialization exceeding the fatal grace period remains alive until it cooperatively stops.</summary>
    [Test]
    public void FatalCleanupWaitsForActiveInitializationAfterGracePeriod()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ETTask initialization = ETTask.Create();
        manager.ConfigureFatalLifecycle(_ => { }, () => { });
        try
        {
            TestRootInit.IgnoreCancellation = true;
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "grace-period", useInitializationGate: true);
            Root root = TestRootInit.LastCreatedRoot!;
            manager.ReportFatal(new InvalidOperationException("stop while initialization is active."));

            rootManagerEarlyUpdate(manager);
            Assert.That(manager.FatalCancellationGraceExpired, Is.False);
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(manager.FatalCleanupCompleted, Is.False);

            Thread.Sleep(RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS
                + FATAL_CANCELLATION_GRACE_TEST_MARGIN_MILLISECONDS);
            rootManagerEarlyUpdate(manager);
            Assert.That(manager.FatalCancellationGraceExpired, Is.True);
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(manager.FatalCleanupCompleted, Is.False);

            initialization.SetResult();
            Assert.Throws<Bliss.TaskAbortedException>(() => create.GetAwaiter().GetResult());
            rootManagerEarlyUpdate(manager);

            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
        }
        finally
        {
            if (!initialization.IsCompleted)
            {
                initialization.SetResult();
            }

            TestRootInit.IgnoreCancellation = false;
            TestRootInit.PendingInitialization = null;
            if (manager.IsStopping)
            {
                rootManagerEarlyUpdate(manager);
            }

            manager.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A fatal initialization failure stops Root updates and cleans up on the next owner-thread pulse.</summary>
    [Test]
    public void FatalInitializationFailureStopsAndCleansUpRoots()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        manager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "fatal", useInitializationGate: true);
            Root root = TestRootInit.LastCreatedRoot!;
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            InvalidOperationException failure = new InvalidOperationException("initialization failed.");
            int ownerThreadId = Environment.CurrentManagedThreadId;
            manager.ReportFatal(failure);

            Assert.That(manager.IsStopping, Is.True);
            Assert.That(manager.FatalException, Is.SameAs(failure));
            Assert.That(reportedFailure, Is.SameAs(failure));
            rootManagerEarlyUpdate(manager);

            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => create.GetAwaiter().GetResult()), Is.Not.Null);
            Assert.That(TestRootInit.CancellationThreadId, Is.EqualTo(ownerThreadId));
            Assert.That(probe.UpdateCount, Is.Zero);
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>An unhandled update failure in a Ready Root enters the same fatal lifecycle.</summary>
    [Test]
    public void ReadyRootUpdateFailureEntersFatalLifecycle()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        manager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        try
        {
            manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "update-failure",
                useInitializationGate: true).GetAwaiter().GetResult();
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe failingProbe = root.Scene.AddChild<TestRootUpdateProbe>();
            failingProbe.Failure = new InvalidOperationException("unhandled update failure.");

            rootManagerEarlyUpdate(manager);
            rootManagerEarlyUpdate(manager);
            Assert.Catch(() => rootManagerUpdate(manager));

            Assert.That(manager.IsStopping, Is.True);
            Assert.That(manager.FatalException, Is.Not.Null);
            Assert.That(reportedFailure, Is.SameAs(manager.FatalException));

            rootManagerEarlyUpdate(manager);
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A handled business RPC error does not enter the fatal lifecycle.</summary>
    [Test]
    public void HandledBusinessErrorDoesNotEnterFatalLifecycle()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        try
        {
            TestRootInit.PendingInitialization = null;
            manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "handled-business-error",
                useInitializationGate: true).GetAwaiter().GetResult();
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            probe.HandledBusinessError = new RpcException(
                ErrorCode.ERR_NOT_FOUND_MAP, "The requested map was not available.");

            rootManagerEarlyUpdate(manager);
            rootManagerEarlyUpdate(manager);
            rootManagerUpdate(manager);

            Assert.That(probe.HandledBusinessErrorCount, Is.EqualTo(1));
            Assert.That(manager.IsStopping, Is.False);
            Assert.That(manager.FatalException, Is.Null);
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A timeout remains the first fatal cause while cooperative cancellation completes initialization.</summary>
    [Test]
    public void RootInitializationTimeoutRemainsFatalCauseDuringCancellation()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ETTask initialization = ETTask.Create();
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        manager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        try
        {
            TestRootInit.CancellationThreadId = 0;
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "timeout", useInitializationGate: true);
            Root root = TestRootInit.LastCreatedRoot!;
            // Invoke the registered timer callback without waiting a full minute in the suite.
            FieldInfo activeInitializationsField = typeof(RootManager).GetField("_activeInitializations",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("RootManager active initializations were not found.");
            System.Collections.IDictionary activeInitializations =
                (System.Collections.IDictionary)activeInitializationsField.GetValue(manager)!;
            object initializationOperation = activeInitializations[root]
                ?? throw new InvalidOperationException("Root initialization timeout operation was not found.");
            MethodInfo timeoutCallback = initializationOperation.GetType().GetMethod("onTimeout",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root initialization timeout callback was not found.");
            Task.Run(() => timeoutCallback.Invoke(null, new[] { initializationOperation })).GetAwaiter().GetResult();

            rootManagerEarlyUpdate(manager);

            Assert.That(manager.FatalException, Is.InstanceOf<Bliss.TaskTimeoutException>());
            Assert.That(reportedFailure, Is.SameAs(manager.FatalException));
            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => create.GetAwaiter().GetResult()), Is.Not.Null);
            Assert.That(TestRootInit.CancellationThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Stopping drops newly routed internal messages and owner cleanup unregisters the Root.</summary>
    [Test]
    public void StoppingRejectsInternalMessagesAndUnregistersRoots()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        try
        {
            manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "stopping",
                useInitializationGate: false).GetAwaiter().GetResult();
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            root.Scene.AddComponent<ProcessInnerMessageProxy>();

            manager.ReportFatal(new InvalidOperationException("stop dispatch."));
            EProcessMessageEnqueueResult enqueueResult = messages.Enqueue(new RootAddress(ROOT_ZONE, ROOT_ID),
                new ActorAddress(root.RootAddress), new PingMessage());
            List<ProcessMessageInfo> pendingMessages = new List<ProcessMessageInfo>();
            messages.Fetch(root.Id, pendingMessages, MAX_MESSAGES_PER_FETCH);

            Assert.That(enqueueResult, Is.EqualTo(EProcessMessageEnqueueResult.RejectedWhileStopping));
            Assert.That(pendingMessages, Is.Empty);

            rootManagerEarlyUpdate(manager);

            Assert.That(root.IsDisposed, Is.True);
            Assert.That(messages.CaptureAdmission(root.Id), Is.Null);
        }
        finally
        {
            manager.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Enqueue reports queued, lifecycle-rejected, and unavailable-route outcomes distinctly.</summary>
    [Test]
    public void EnqueueReportsDistinctAdmissionOutcomes()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        Options options = new Options { Process = ROOT_ZONE };
        Root? target = null;
        try
        {
            registerSingleton.Invoke(options, null);
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);

            ActorAddress targetAddress = new ActorAddress(
                new RootAddress(ROOT_ZONE, FIRST_MANAGED_ROOT_ID));
            Assert.That(messages.Enqueue(this.root.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.TargetRootNotFound));

            target = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Map, "enqueue-outcomes" });
            target.BeginInitialization();
            target.Scene.AddComponent<ProcessInnerMessageProxy>();
            targetAddress = new ActorAddress(target.RootAddress);

            Assert.That(messages.Enqueue(target.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.RejectedByInitializationPolicy));
            Assert.That(messages.Enqueue(target.RootAddress, targetAddress, new ObjectAddRequest()),
                Is.EqualTo(EProcessMessageEnqueueResult.RejectedRootNotReady));

            MethodInfo completeInitialization = typeof(Root).GetMethod("CompleteInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.CompleteInitialization was not found.");
            completeInitialization.Invoke(target, null);
            Assert.That(messages.Enqueue(target.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.Enqueued));

            target.Scene.RemoveComponent<ProcessInnerMessageProxy>();
            Assert.That(messages.Enqueue(target.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.TargetRouteUnavailable));

            target.Dispose();
            target = null;
            Assert.That(messages.Enqueue(this.root.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.TargetRootNotFound));

            manager.ReportFatal(new InvalidOperationException("Reject enqueues after fatal stopping."));
            Assert.That(messages.Enqueue(this.root.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.RejectedWhileStopping));
        }
        finally
        {
            target?.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A fatal message handler prevents later messages in the fetched batch from being dispatched.</summary>
    [Test]
    public void FatalFailureStopsRemainingFetchedInternalMessages()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        MessageDispatcher dispatcher = new MessageDispatcher();
        Options options = new Options { Process = ROOT_ZONE };
        Root? target = null;
        try
        {
            registerSingleton.Invoke(options, null);
            registerSingleton.Invoke(messages, null);
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            manager.ConfigureFatalLifecycle(_ => { }, () => { });
            InternalPingHandler.Count = 0;
            InternalPingHandler.OnMessage = () => manager.ReportFatal(
                new InvalidOperationException("fatal failure during message dispatch."));

            target = (Root)rootConstructor.Invoke(new object[]
                { FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Map, "fatal-message-dispatch" });
            target.BeginInitialization();
            target.Scene.AddComponent<NetworkEntityManagerComponent>();
            target.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
            MethodInfo completeInitialization = typeof(Root).GetMethod("CompleteInitialization",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root.CompleteInitialization was not found.");
            completeInitialization.Invoke(target, null);

            ActorAddress targetAddress = new ActorAddress(target.RootAddress);
            Assert.That(messages.Enqueue(this.root.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.Enqueued));
            Assert.That(messages.Enqueue(this.root.RootAddress, targetAddress, new PingMessage()),
                Is.EqualTo(EProcessMessageEnqueueResult.Enqueued));

            earlyUpdate(target);
            update(target);

            Assert.That(manager.IsStopping, Is.True);
            Assert.That(InternalPingHandler.Count, Is.EqualTo(1));
        }
        finally
        {
            InternalPingHandler.OnMessage = null;
            target?.Dispose();
            dispatcher.Dispose();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Each managed Root becomes ready only after its own initialization completes.</summary>
    [Test]
    public void ManagedRootsBecomeReadyIndependently()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask firstInitialization = ETTask.Create();
        ETTask secondInitialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = firstInitialization;
            ETTask<int> firstCreate = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "first", useInitializationGate: true);
            Root first = TestRootInit.LastCreatedRoot!;
            TestRootUpdateProbe firstProbe = first.Scene.AddChild<TestRootUpdateProbe>();
            TestRootInit.PendingInitialization = secondInitialization;
            ETTask<int> secondCreate = manager.Create(
                SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "second", useInitializationGate: true);
            Root second = TestRootInit.LastCreatedRoot!;
            TestRootUpdateProbe secondProbe = second.Scene.AddChild<TestRootUpdateProbe>();

            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            firstInitialization.SetResult();
            Assert.That(firstCreate.GetAwaiter().GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));

            earlyUpdate(first);
            update(first);
            earlyUpdate(second);
            update(second);
            Assert.That(firstProbe.UpdateCount, Is.EqualTo(1));
            Assert.That(secondProbe.UpdateCount, Is.Zero);
            secondInitialization.SetResult();
            Assert.That(secondCreate.GetAwaiter().GetResult(), Is.EqualTo(SECOND_MANAGED_ROOT_ID));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            earlyUpdate(second);
            update(second);
            Assert.That(secondProbe.UpdateCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Configured Roots initialize serially after Main is ready, without blocking its updates.</summary>
    /// <param name="initializationSucceeds">Whether the second configured Root succeeds.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void ConfiguredRootsInitializeAfterMainIsReady(bool initializationSucceeds)
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        List<ServerScene> configuredScenes = ConfigManager.Instance.Tables.TbServerScene.DataList;
        ServerScene[] originalScenes = configuredScenes.ToArray();
        ETTask firstInitialization = ETTask.Create();
        ETTask secondInitialization = ETTask.Create();
        try
        {
            using System.Text.Json.JsonDocument firstConfig = System.Text.Json.JsonDocument.Parse(
                $"{{\"id\":{FIRST_MANAGED_ROOT_ID},\"Process\":{Options.Instance.Process},\"Zone\":{ROOT_ZONE},\"SceneType\":\"None\",\"Name\":\"first\",\"OuterPort\":0,\"RootSchedulingMode\":0}}");
            using System.Text.Json.JsonDocument secondConfig = System.Text.Json.JsonDocument.Parse(
                $"{{\"id\":{SECOND_MANAGED_ROOT_ID},\"Process\":{Options.Instance.Process},\"Zone\":{ROOT_ZONE},\"SceneType\":\"None\",\"Name\":\"second\",\"OuterPort\":0,\"RootSchedulingMode\":0}}");
            configuredScenes.Clear();
            configuredScenes.Add(new ServerScene(firstConfig.RootElement));
            configuredScenes.Add(new ServerScene(secondConfig.RootElement));
            manager.Create(ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "main", useInitializationGate: true)
                .GetAwaiter().GetResult();
            Root main = manager.Get(ROOT_ID);
            TestRootUpdateProbe mainProbe = main.Scene.AddChild<TestRootUpdateProbe>();

            TestRootInit.PendingInitialization = firstInitialization;
            ETTask startup = EventSystem.Instance.Invoke<Invoke_CreateConfiguredServerRoots, ETTask>(
                (long)ELogicSceneType.Main, new Invoke_CreateConfiguredServerRoots());
            Root first = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(main.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(manager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
            Assert.That(startup.IsCompleted, Is.False);
            TestRootUpdateProbe firstProbe = first.Scene.AddChild<TestRootUpdateProbe>();
            earlyUpdate(main);
            update(main);
            earlyUpdate(first);
            update(first);
            Assert.That(mainProbe.UpdateCount, Is.EqualTo(1));
            Assert.That(firstProbe.UpdateCount, Is.Zero);

            TestRootInit.PendingInitialization = secondInitialization;
            firstInitialization.SetResult();
            Root second = manager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(startup.IsCompleted, Is.False);
            if (initializationSucceeds)
            {
                secondInitialization.SetResult();
                startup.GetAwaiter().GetResult();
                Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            }
            else
            {
                InvalidOperationException failure = new InvalidOperationException("Configured Root initialization failed.");
                secondInitialization.SetException(failure);
                Assert.That(Assert.Throws<InvalidOperationException>(() => startup.GetAwaiter().GetResult()),
                    Is.SameAs(failure));
                Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
                Assert.That(main.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            }
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            configuredScenes.Clear();
            configuredScenes.AddRange(originalScenes);
            manager.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A failed initialization stays closed even to previously allowlisted systems.</summary>
    [Test]
    public void FailedRootInitializationRemainsClosed()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "failed", useInitializationGate: true);
            Root root = TestRootInit.LastCreatedRoot!;
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            root.Scene.GetComponent<RootInitializationGateComponent>().AllowSystem(typeof(TestRootUpdateProbeSystem));
            InvalidOperationException failure = new InvalidOperationException("initialization failed.");
            initialization.SetException(failure);

            Assert.That(Assert.Throws<InvalidOperationException>(() => create.GetAwaiter().GetResult()), Is.SameAs(failure));
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(root.Scene.GetComponent<RootInitializationGateComponent>(), Is.Not.Null);
            earlyUpdate(root);
            update(root);
            Assert.That(probe.UpdateCount, Is.Zero);
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A missing Server initialization handler leaves its Root failed and closed.</summary>
    [Test]
    public void MissingServerRootInitializerFailsClosed()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        try
        {
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Client, "missing", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.Catch(() => create.GetAwaiter().GetResult());
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(root.Scene.GetComponent<RootInitializationGateComponent>(), Is.Not.Null);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            earlyUpdate(root);
            update(root);
            Assert.That(probe.UpdateCount, Is.Zero);
        }
        finally
        {
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A failure during an allowed system stops its remaining entities immediately.</summary>
    [Test]
    public void RootFailureDuringAllowedUpdateStopsRemainingEntities()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "failed", useInitializationGate: true);
            Root root = TestRootInit.LastCreatedRoot!;
            TestRootUpdateProbe first = root.Scene.AddChild<TestRootUpdateProbe>();
            TestRootUpdateProbe second = root.Scene.AddChild<TestRootUpdateProbe>();
            first.InitializationToFail = initialization;
            root.Scene.GetComponent<RootInitializationGateComponent>().AllowSystem(typeof(TestRootUpdateProbeSystem));

            earlyUpdate(root);
            update(root);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(first.UpdateCount, Is.EqualTo(1));
            Assert.That(second.UpdateCount, Is.Zero);
            Assert.Throws<InvalidOperationException>(() => create.GetAwaiter().GetResult());
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Awake and Destroy callbacks are not filtered by the initialization gate.</summary>
    [Test]
    public void RootInitializationGatePreservesMountAndDestroyCallbacks()
    {
        this.root.Scene.AddComponent<RootInitializationGateComponent>();
        TestRootLifecycleProbe probe = this.root.Scene.AddChild<TestRootLifecycleProbe>();
        Assert.That(probe.AwakeCount, Is.EqualTo(1));
        probe.Dispose();
        Assert.That(probe.DestroyCount, Is.EqualTo(1));
    }

    /// <summary>A physical failure stops its World without losing the Root or other Worlds.</summary>
    [Test]
    public unsafe void PhysicalFailureStopsOnlyItsWorld()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        PhysicalScene? physicalScene = null;
        PxScene* nativeScene = null;
        try
        {
            rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, nameof(FIRST_MANAGED_ROOT_ID))
                .GetAwaiter().GetResult();
            Root firstRoot = TestRootInit.LastCreatedRoot!;
            Root child = firstRoot.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, nameof(CHILD_ROOT_ID));
            rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, nameof(SECOND_MANAGED_ROOT_ID))
                .GetAwaiter().GetResult();
            Root secondRoot = TestRootInit.LastCreatedRoot!;

            GameplayWorld failedWorld = GameplayWorldFactory.Create(child.Scene, WORLD_ID, WORLD_INSTANCE_ID, "failed");
            GameplayWorld healthyWorld = GameplayWorldFactory.Create(
                child.Scene, HEALTHY_WORLD_ID, HEALTHY_WORLD_INSTANCE_ID, "healthy");
            GameplayWorld otherRootWorld = GameplayWorldFactory.Create(
                secondRoot.Scene, WORLD_ID, WORLD_INSTANCE_ID, "other");
            LogicScene level = LevelSceneFactory.Create(
                failedWorld, failedWorld, LEVEL_ID, LEVEL_ID, nameof(LEVEL_ID)).GetAwaiter().GetResult();
            LevelSceneFactory.Enable(level).GetAwaiter().GetResult();
            PhysicalWorldComponent physicalWorld = child.Scene.AddComponent<PhysicalWorldComponent>();
            physicalScene = level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
            physicalScene.StartUpdates();
            TestLogicEntity failedParticipant = failedWorld.AddChild<TestLogicEntity>();
            TestLogicEntity healthyParticipant = healthyWorld.AddChild<TestLogicEntity>();
            TestLogicEntity otherRootParticipant = otherRootWorld.AddChild<TestLogicEntity>();
            TestWorldUpdateProbe failedProbe = failedWorld.AddChild<TestWorldUpdateProbe>();
            TestWorldUpdateProbe healthyProbe = healthyWorld.AddChild<TestWorldUpdateProbe>();
            TestTimerCounter timerCounter = new TestTimerCounter();
            failedWorld.Timer.ScheduleRepeated(FAULTED_WORLD_TIMER_INTERVAL, timerCounter.Increment);
            failedParticipant.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);
            healthyParticipant.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);
            otherRootParticipant.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);

            nativeScene = physicalScene.PxScene;
            physicalScene.PxScene = null;
            World.Instance.EarlyUpdate();
            World.Instance.EarlyUpdate();
            World.Instance.EarlyUpdate();
            setServerTime(FIRST_TICK_TIME);
            Exception exception = Assert.Catch(World.Instance.Update)!;
            Assert.That(exception.ToString(), Does.Contain("The physical scene has no native PhysX scene."));
            Assert.That(failedWorld.IsFaulted, Is.True);
            Assert.That(failedWorld.Failure!.Message, Is.EqualTo("The physical scene has no native PhysX scene."));
            Assert.That(failedWorld.IsDisposed, Is.False);
            Assert.That(failedParticipant.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
            int failedEarlyCount = failedProbe.EarlyCount;
            TestTimerRegistration registration = new TestTimerRegistration(failedWorld, timerCounter);
            Assert.Throws<InvalidOperationException>(registration.Schedule);

            World.Instance.EarlyUpdate();
            setServerTime(DELAYED_TICK_TIME);
            Assert.DoesNotThrow(World.Instance.Update);
            World.Instance.LateUpdate();
            Assert.That(failedParticipant.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
            Assert.That(timerCounter.Count, Is.Zero);
            Assert.That(failedProbe.EarlyCount, Is.EqualTo(failedEarlyCount));
            Assert.That(failedProbe.UpdateCount, Is.Zero);
            Assert.That(failedProbe.LateCount, Is.Zero);
            Assert.That(healthyProbe.UpdateCount, Is.GreaterThan(NO_REGISTRATIONS));
            Assert.That(healthyProbe.LateCount, Is.GreaterThan(NO_REGISTRATIONS));
            failedWorld.Updater.EarlyUpdate();
            failedWorld.Updater.Update();
            failedWorld.Updater.LateUpdate();
            Assert.That(failedProbe.EarlyCount, Is.EqualTo(failedEarlyCount));
            Assert.That(failedProbe.UpdateCount, Is.Zero);
            Assert.That(failedProbe.LateCount, Is.Zero);
            Assert.That(healthyParticipant.UpdateCount, Is.GreaterThan(NO_REGISTRATIONS));
            Assert.That(otherRootParticipant.UpdateCount, Is.GreaterThan(NO_REGISTRATIONS));

            physicalScene.PxScene = nativeScene;
            World.Instance.EarlyUpdate();
            setServerTime(NEXT_DELAYED_TICK_TIME);
            Assert.DoesNotThrow(World.Instance.Update);
            Assert.That(failedParticipant.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
            Assert.That(timerCounter.Count, Is.Zero);
            Assert.That(failedWorld.IsFaulted, Is.True);
        }
        finally
        {
            if (physicalScene != null)
            {
                physicalScene.PxScene = nativeScene;
            }

            rootManager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A stopped physical scene does not advance until it is restarted.</summary>
    [Test]
    public unsafe void StoppedPhysicalSceneCanRestart()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        PxVec3 position = new PxVec3 { y = PHYSICS_INITIAL_HEIGHT };
        PxQuat rotation = new PxQuat { w = PHYSICS_IDENTITY_W };
        PxTransform transform = PxTransform_new_5(&position, &rotation);
        PxRigidDynamic* actor = PxPhysics_createRigidDynamic_mut(physicalWorld.Physics, &transform);
        Assert.That((nint)actor, Is.Not.EqualTo(IntPtr.Zero));
        try
        {
            PxScene_addActor_mut(physicalScene.PxScene, (PxActor*)actor, null);
            physicalScene.StartUpdates();
            physicalScene.StopUpdates();
            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);
            Assert.That(PxRigidActor_getGlobalPose((PxRigidActor*)actor).p.y, Is.EqualTo(PHYSICS_INITIAL_HEIGHT));

            physicalScene.StartUpdates();
            setServerTime(DELAYED_TICK_TIME);
            update(this.root);
            Assert.That(PxRigidActor_getGlobalPose((PxRigidActor*)actor).p.y, Is.LessThan(PHYSICS_INITIAL_HEIGHT));
        }
        finally
        {
            PxRigidActor_release_mut((PxRigidActor*)actor);
        }
    }

    /// <summary>Removing the primary entry directly does not prevent physical simulation restarting.</summary>
    [Test]
    public unsafe void UnregisteredPhysicalSceneCanRestart()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        PxVec3 position = new PxVec3 { y = PHYSICS_INITIAL_HEIGHT };
        PxQuat rotation = new PxQuat { w = PHYSICS_IDENTITY_W };
        PxTransform transform = PxTransform_new_5(&position, &rotation);
        PxRigidDynamic* actor = PxPhysics_createRigidDynamic_mut(physicalWorld.Physics, &transform);
        Assert.That((nint)actor, Is.Not.EqualTo(IntPtr.Zero));
        try
        {
            PxScene_addActor_mut(physicalScene.PxScene, (PxActor*)actor, null);
            physicalScene.StartUpdates();
            physicalScene.UnregisterLogicUpdate();
            physicalScene.StartUpdates();
            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);
            Assert.That(PxRigidActor_getGlobalPose((PxRigidActor*)actor).p.y, Is.LessThan(PHYSICS_INITIAL_HEIGHT));
        }
        finally
        {
            PxRigidActor_release_mut((PxRigidActor*)actor);
        }
    }

    /// <summary>A World-level removal of the primary entry does not prevent physical simulation restarting.</summary>
    [Test]
    public unsafe void WorldUnregistrationDoesNotBlockPhysicalRestart()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        PxVec3 position = new PxVec3 { y = PHYSICS_INITIAL_HEIGHT };
        PxQuat rotation = new PxQuat { w = PHYSICS_IDENTITY_W };
        PxTransform transform = PxTransform_new_5(&position, &rotation);
        PxRigidDynamic* actor = PxPhysics_createRigidDynamic_mut(physicalWorld.Physics, &transform);
        Assert.That((nint)actor, Is.Not.EqualTo(IntPtr.Zero));
        try
        {
            PxScene_addActor_mut(physicalScene.PxScene, (PxActor*)actor, null);
            physicalScene.StartUpdates();
            Assert.That(this.world.LogicUpdate.Unregister(physicalScene, physicalScene.GetType().FullName!), Is.True);
            physicalScene.StartUpdates();
            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);
            Assert.That(PxRigidActor_getGlobalPose((PxRigidActor*)actor).p.y, Is.LessThan(PHYSICS_INITIAL_HEIGHT));
        }
        finally
        {
            PxRigidActor_release_mut((PxRigidActor*)actor);
        }
    }

    /// <summary>A different primary callback cannot be mistaken for physical simulation.</summary>
    [Test]
    public void PhysicalSceneRejectsAnotherPrimaryCallback()
    {
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        physicalScene.RegisterLogicUpdate(GameplayWorldLogicPriority.PHYSICS, recordLogicCallback);

        Assert.Throws<InvalidOperationException>(physicalScene.StartUpdates);
        physicalScene.StopUpdates();
        Assert.That(physicalScene.HasLogicUpdate(recordLogicCallback), Is.True);
    }

    /// <summary>A replacement World entry is not removed by stale primary-entry tracking.</summary>
    [Test]
    public void PhysicalSceneDoesNotRemoveReplacedWorldEntry()
    {
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        physicalScene.StartUpdates();
        string entryName = physicalScene.GetType().FullName!;
        Assert.That(this.world.LogicUpdate.Unregister(physicalScene, entryName), Is.True);
        this.world.LogicUpdate.Register(physicalScene, entryName, GameplayWorldLogicPriority.PHYSICS, recordLogicCallback);

        physicalScene.StopUpdates();
        physicalScene.UnregisterLogicUpdate();
        Assert.That(this.world.LogicUpdate.Unregister(physicalScene, entryName), Is.True);
    }

    /// <summary>Prepared levels stay frozen and delayed physics ticks use one fixed 50 ms step.</summary>
    [Test]
    public unsafe void PreparedPhysicalSceneWaitsAndDelayedTicksDoNotCatchUp()
    {
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        PhysicalScene physicalScene = this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
        PxVec3 position = new PxVec3 { y = PHYSICS_INITIAL_HEIGHT };
        PxQuat rotation = new PxQuat { w = PHYSICS_IDENTITY_W };
        PxTransform transform = PxTransform_new_5(&position, &rotation);
        PxRigidDynamic* actor = PxPhysics_createRigidDynamic_mut(physicalWorld.Physics, &transform);
        Assert.That((nint)actor, Is.Not.EqualTo(IntPtr.Zero));
        try
        {
            PxScene_addActor_mut(physicalScene.PxScene, (PxActor*)actor, null);
            physicalScene.StartUpdates();
            earlyUpdate(this.root);
            setServerTime(FIRST_TICK_TIME);
            update(this.root);
            Assert.That(PxRigidBody_getLinearVelocity((PxRigidBody*)actor).y,
                Is.Zero.Within(POSITION_TOLERANCE));

            LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
            setServerTime(DELAYED_TICK_TIME);
            update(this.root);
            update(this.root);
            Assert.That(PxRigidBody_getLinearVelocity((PxRigidBody*)actor).y,
                Is.EqualTo(PHYSICS_FIRST_TICK_VELOCITY).Within(POSITION_TOLERANCE));

            setServerTime(NEXT_DELAYED_TICK_TIME);
            update(this.root);
            Assert.That(PxRigidBody_getLinearVelocity((PxRigidBody*)actor).y,
                Is.EqualTo(PHYSICS_SECOND_TICK_VELOCITY).Within(POSITION_TOLERANCE));
        }
        finally
        {
            PxRigidActor_release_mut((PxRigidActor*)actor);
        }
    }

    /// <summary>The actual Kinematic manager and Mover follow their shared registration order.</summary>
    [TestCase(true, INITIAL_POSITION)]
    [TestCase(false, EXPECTED_FIRST_POSITION)]
    public void KinematicManagerAndMoverRunInRegistrationOrder(bool managerFirst, float observedPosition)
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        if (managerFirst)
        {
            this.createKinematicManager();
        }

        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent cargoTransform = cargo.AddComponent<TransformComponent>();
        MoverComponent component = cargo.AddComponent<MoverComponent>();
        component.LaunchMover(MOVER_CONFIG_ID, new GameplayTargetInfo { TargetDir = moveDirection });

        if (!managerFirst)
        {
            this.createKinematicManager();
        }

        TestCargo platform = this.level.AddChild<TestCargo>();
        TransformComponent platformTransform = platform.AddComponent<TransformComponent>();
        platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover platformMover = platform.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController controller = new ObservingMoverController(cargoTransform);
        platformMover.MoverController = controller;

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.That(controller.ObservedPosition, Is.EqualTo(observedPosition).Within(POSITION_TOLERANCE));
        Assert.That(controller.ObservedDelta, Is.EqualTo(EXPECTED_DELTA_SECONDS).Within(POSITION_TOLERANCE));
        Assert.That(controller.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        Assert.That(platformTransform.Transform.Location.x, Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
        Assert.That(cargoTransform.Transform.Location.x, Is.EqualTo(EXPECTED_FIRST_POSITION).Within(POSITION_TOLERANCE));

        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        update(this.root);
        Assert.That(controller.ObservedDelta, Is.EqualTo(EXPECTED_DELTA_SECONDS).Within(POSITION_TOLERANCE));
        Assert.That(controller.UpdateCount, Is.EqualTo(SECOND_SIMULATION_COUNT));
        Assert.That(cargoTransform.Transform.Location.x, Is.EqualTo(EXPECTED_SECOND_POSITION).Within(POSITION_TOLERANCE));
    }

    /// <summary>Removing a manager during dispatch prevents its pending simulation.</summary>
    [Test]
    public void DestroyedKinematicManagerDoesNotSimulate()
    {
        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        TestCargo cargo = this.level.AddChild<TestCargo>();
        TransformComponent cargoTransform = cargo.AddComponent<TransformComponent>();
        KinematicMoverManager? manager = null;
        this.world.LogicUpdate.Register(cargo, nameof(DestroyedKinematicManagerDoesNotSimulate),
            GameplayWorldLogicPriority.MOVEMENT, _ => manager!.Dispose());
        manager = this.createKinematicManager();
        TestCargo platform = this.level.AddChild<TestCargo>();
        platform.AddComponent<TransformComponent>();
        platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover platformMover = platform.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController controller = new ObservingMoverController(cargoTransform);
        platformMover.MoverController = controller;

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(manager.IsDisposed, Is.True);
        Assert.That(controller.ObservedPosition, Is.EqualTo(UNOBSERVED_POSITION));

        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(controller.ObservedPosition, Is.EqualTo(UNOBSERVED_POSITION));
    }

    /// <summary>Kinematic simulation respects its enable settings without requiring a Root Timer.</summary>
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void KinematicSimulationRespectsEnableSettings(bool autoSimulation, bool enabled)
    {
        this.root.Scene.RemoveComponent<TimerComponent>();
        KinematicMoverManager manager = this.world.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
            new KinematicMoverManagerSettings { AutoSimulation = autoSimulation });
        manager.Enable = enabled;
        TestCargo platform = this.world.AddChild<TestCargo>();
        TransformComponent transform = platform.AddComponent<TransformComponent>();
        platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover platformMover = platform.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController controller = new ObservingMoverController(transform);
        platformMover.MoverController = controller;

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(controller.UpdateCount, Is.Zero);

        manager.Settings.AutoSimulation = true;
        manager.Enable = true;
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(controller.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        Assert.That(controller.ObservedDelta, Is.EqualTo(EXPECTED_DELTA_SECONDS).Within(POSITION_TOLERANCE));
    }

    /// <summary>World LateUpdate continues to interpolate Kinematic movers after a fixed tick.</summary>
    [Test]
    public void WorldLateUpdateRunsKinematicInterpolation()
    {
        KinematicMoverManager manager = this.world.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
            new KinematicMoverManagerSettings
            {
                AutoSimulation = true,
                Interpolate = true,
                InterpolateMover = true,
            });
        manager.Enable = true;
        TestCargo platform = this.world.AddChild<TestCargo>();
        TransformComponent transform = platform.AddComponent<TransformComponent>();
        platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover mover = platform.AddComponent<KinematicRigidbodyMover>();
        mover.MoverController = new ObservingMoverController(transform);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        manager.LastCustomInterpolationStartTime = TimeInfo.Instance.ClientNow() - ELAPSED_INTERPOLATION_MILLISECONDS;
        lateUpdate(this.root);

        Assert.That(mover.LatestInterpolationPosition.x, Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
    }

    /// <summary>Kinematic simulation and interpolation wait for their LevelScene to be enabled.</summary>
    [Test]
    public void PreparedLevelKinematicManagerWaitsUntilEnabled()
    {
        KinematicMoverManager manager = this.level.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
            new KinematicMoverManagerSettings
            {
                AutoSimulation = true,
                Interpolate = true,
                InterpolateMover = true,
            });
        manager.Enable = true;
        TestCargo platform = this.level.AddChild<TestCargo>();
        TransformComponent transform = platform.AddComponent<TransformComponent>();
        platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover mover = platform.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController controller = new ObservingMoverController(transform);
        mover.MoverController = controller;
        mover.TransientPosition = moveDirection;
        manager.RegisterPhysicsMover(mover);
        manager.LastCustomInterpolationStartTime = TimeInfo.Instance.ClientNow() - ELAPSED_INTERPOLATION_MILLISECONDS;
        manager.LastCustomInterpolationDeltaTime = EXPECTED_DELTA_SECONDS;

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        lateUpdate(this.root);
        Assert.That(controller.UpdateCount, Is.Zero);
        Assert.That(mover.LatestInterpolationPosition.x, Is.Zero.Within(POSITION_TOLERANCE));

        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(controller.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
    }

    /// <summary>A World-owned manager does not simulate or interpolate a prepared Level's mover.</summary>
    [Test]
    public void WorldKinematicManagerWaitsForParticipantLevel()
    {
        KinematicMoverManager manager = this.world.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
            new KinematicMoverManagerSettings { AutoSimulation = true, Interpolate = true, InterpolateMover = true });
        manager.Enable = true;
        TestCargo platform = this.level.AddChild<TestCargo>();
        TransformComponent transform = platform.AddComponent<TransformComponent>();
        platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover mover = platform.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController controller = new ObservingMoverController(transform);
        mover.MoverController = controller;
        mover.TransientPosition = moveDirection;
        manager.LastCustomInterpolationStartTime = TimeInfo.Instance.ClientNow() - ELAPSED_INTERPOLATION_MILLISECONDS;
        manager.LastCustomInterpolationDeltaTime = EXPECTED_DELTA_SECONDS;

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        lateUpdate(this.root);
        Assert.That(controller.UpdateCount, Is.Zero);
        Assert.That(transform.Transform.Location.x, Is.Zero.Within(POSITION_TOLERANCE));
        Assert.That(mover.InitialTickPosition.x, Is.Zero.Within(POSITION_TOLERANCE));
        Assert.That(mover.LatestInterpolationPosition.x, Is.Zero.Within(POSITION_TOLERANCE));

        LevelSceneFactory.Enable(this.level).GetAwaiter().GetResult();
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(controller.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
    }

    /// <summary>Disposing one mover unregisters it without disturbing another live mover.</summary>
    [Test]
    public void DestroyedMoverUnregistersAndLeavesOtherMoverActive()
    {
        KinematicMoverManager manager = this.createKinematicManager();
        TestCargo first = this.world.AddChild<TestCargo>();
        TransformComponent firstTransform = first.AddComponent<TransformComponent>();
        first.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover firstMover = first.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController firstController = new ObservingMoverController(firstTransform);
        firstMover.MoverController = firstController;

        TestCargo second = this.world.AddChild<TestCargo>();
        TransformComponent secondTransform = second.AddComponent<TransformComponent>();
        second.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover secondMover = second.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController secondController = new ObservingMoverController(secondTransform);
        secondMover.MoverController = secondController;
        Assert.That(manager.PhysicsMovers.Count, Is.EqualTo(TWO_REGISTRATIONS));

        firstMover.Dispose();
        Assert.That(manager.PhysicsMovers.Count, Is.EqualTo(SINGLE_REGISTRATION));
        Assert.That((KinematicRigidbodyMover)manager.PhysicsMovers[FIRST_INDEX], Is.SameAs(secondMover));
        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(firstController.UpdateCount, Is.Zero);
        Assert.That(secondController.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        secondMover.Dispose();
        Assert.That(manager.PhysicsMovers, Is.Empty);
    }

    /// <summary>Removing a mover during its callback does not skip other live snapshot participants.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void MoverRemovalDuringSimulationKeepsOtherParticipants(bool removeSelf)
    {
        KinematicMoverManager manager = this.createKinematicManager();
        TestCargo first = this.world.AddChild<TestCargo>();
        first.AddComponent<TransformComponent>();
        first.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover firstMover = first.AddComponent<KinematicRigidbodyMover>();
        TestCargo second = this.world.AddChild<TestCargo>();
        TransformComponent secondTransform = second.AddComponent<TransformComponent>();
        second.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover secondMover = second.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController secondController = new ObservingMoverController(secondTransform);
        secondMover.MoverController = secondController;
        TestCargo third = this.world.AddChild<TestCargo>();
        TransformComponent thirdTransform = third.AddComponent<TransformComponent>();
        third.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover thirdMover = third.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController thirdController = new ObservingMoverController(thirdTransform);
        thirdMover.MoverController = thirdController;
        firstMover.MoverController = new DisposingMoverController(removeSelf ? firstMover : secondMover);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.That(manager.PhysicsMovers.Count, Is.EqualTo(TWO_REGISTRATIONS));
        Assert.That(secondController.UpdateCount, Is.EqualTo(removeSelf ? FIRST_SIMULATION_COUNT : NO_REGISTRATIONS));
        Assert.That(thirdController.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        Assert.That(thirdTransform.Transform.Location.x, Is.EqualTo(UNIT_AXIS).Within(POSITION_TOLERANCE));
    }

    /// <summary>A mover registered inside a callback first runs on the following tick.</summary>
    [Test]
    public void MoverAddedDuringSimulationStartsOnNextTick()
    {
        this.createKinematicManager();
        TestCargo first = this.world.AddChild<TestCargo>();
        first.AddComponent<TransformComponent>();
        first.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover mover = first.AddComponent<KinematicRigidbodyMover>();
        AddingMoverController controller = new AddingMoverController(this.world);
        mover.MoverController = controller;
        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(controller.AddedController, Is.Not.Null);
        Assert.That(controller.AddedController!.UpdateCount, Is.Zero);
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(controller.AddedController.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
    }

    /// <summary>A live mover unregistered and re-registered during dispatch waits for the next tick.</summary>
    [Test]
    public void MoverReregisteredDuringSimulationStartsOnNextTick()
    {
        KinematicMoverManager manager = this.createKinematicManager();
        TestCargo first = this.world.AddChild<TestCargo>();
        first.AddComponent<TransformComponent>();
        first.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover firstMover = first.AddComponent<KinematicRigidbodyMover>();
        TestCargo second = this.world.AddChild<TestCargo>();
        TransformComponent secondTransform = second.AddComponent<TransformComponent>();
        second.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
        KinematicRigidbodyMover secondMover = second.AddComponent<KinematicRigidbodyMover>();
        ObservingMoverController observer = new ObservingMoverController(secondTransform);
        secondMover.MoverController = observer;
        firstMover.MoverController = new ReregisteringMoverController(manager, secondMover);
        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(observer.UpdateCount, Is.Zero);
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(observer.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
    }

    /// <summary>A shared static callback receives each live owner and the fixed delta.</summary>
    [Test]
    public void PrimaryLogicUpdatePassesOwnerToSharedStaticCallback()
    {
        TestLogicEntity first = this.world.AddChild<TestLogicEntity>();
        TestLogicEntity second = this.level.AddChild<TestLogicEntity>();
        first.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);
        second.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);

        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);

        Assert.That(first.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        Assert.That(second.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        Assert.That(first.ObservedDelta, Is.EqualTo(EXPECTED_DELTA_SECONDS));
        Assert.That(second.ObservedDelta, Is.EqualTo(EXPECTED_DELTA_SECONDS));
    }

    /// <summary>Invalid or duplicate registration cannot replace the existing primary callback.</summary>
    [Test]
    public void PrimaryLogicUpdateRejectsNullAndDuplicateCallbacks()
    {
        TestLogicEntity entity = this.world.AddChild<TestLogicEntity>();
        Assert.Throws<ArgumentNullException>(() =>
            entity.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, null!));
        entity.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);
        Assert.Throws<InvalidOperationException>(() =>
            entity.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback));
        Assert.That(activeRegistrationCount(this.world), Is.EqualTo(SINGLE_REGISTRATION));
        entity.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            entity.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback));
    }

    /// <summary>Movement entities declare no behavior and their systems cache noncapturing callbacks.</summary>
    [TestCase(typeof(MoverComponent), typeof(MoverComponentSystem))]
    [TestCase(typeof(KinematicMoverManager), typeof(KinematicMoverManagerSystems))]
    public void MovementEntitiesKeepBehaviorInSystems(Type entityType, Type systemType)
    {
        Assert.That(entityType.GetMethods(BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly), Is.Empty);
        FieldInfo callbackField = systemType.GetField(
            "logicUpdateCallback", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The System callback cache was not found.");
        Delegate callback = (Delegate)callbackField.GetValue(null)!;
        Assert.That(callbackField.IsInitOnly, Is.True);
        Assert.That(callback.Target, Is.Null);
        Assert.That(callback.Method.IsStatic, Is.True);
    }

    /// <summary>Business entities rely on the base lifecycle to remove registrations immediately.</summary>
    [Test]
    public void BaseDisposalImmediatelyUnregistersMoverAndKinematicManager()
    {
        TestCargo cargo = this.world.AddChild<TestCargo>();
        MoverComponent mover = cargo.AddComponent<MoverComponent>();
        KinematicMoverManager manager = this.createKinematicManager();
        Assert.That(activeRegistrationCount(this.world), Is.EqualTo(TWO_REGISTRATIONS));

        mover.Dispose();
        mover.Dispose();
        Assert.That(activeRegistrationCount(this.world), Is.EqualTo(SINGLE_REGISTRATION));
        manager.Dispose();
        manager.Dispose();
        Assert.That(activeRegistrationCount(this.world), Is.EqualTo(NO_REGISTRATIONS));
    }

    /// <summary>Pooled entries switch between explicit-owner and legacy callbacks without retaining the old callback.</summary>
    [Test]
    public void RecycledEntriesSupportBothCallbackForms()
    {
        TestLogicEntity first = this.world.AddChild<TestLogicEntity>();
        first.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);
        first.Dispose();

        TestCargo legacyOwner = this.world.AddChild<TestCargo>();
        List<float> legacyDeltas = new List<float>();
        this.world.LogicUpdate.Register(legacyOwner, nameof(legacyDeltas),
            GameplayWorldLogicPriority.MOVEMENT, legacyDeltas.Add);
        earlyUpdate(this.root);
        setServerTime(FIRST_TICK_TIME);
        update(this.root);
        Assert.That(legacyDeltas, Is.EqualTo(new[] { EXPECTED_DELTA_SECONDS }));
        Assert.That(this.world.LogicUpdate.Unregister(legacyOwner, nameof(legacyDeltas)), Is.True);

        TestLogicEntity second = this.world.AddChild<TestLogicEntity>();
        second.RegisterLogicUpdate(GameplayWorldLogicPriority.MOVEMENT, recordLogicCallback);
        setServerTime(DELAYED_TICK_TIME);
        update(this.root);
        Assert.That(second.UpdateCount, Is.EqualTo(FIRST_SIMULATION_COUNT));
        Assert.That(second.ObservedDelta, Is.EqualTo(EXPECTED_DELTA_SECONDS));
        Assert.That(legacyDeltas.Count, Is.EqualTo(FIRST_SIMULATION_COUNT));
    }

    private static void recordLogicUpdate(Entity entity, float deltaTime)
    {
        TestLogicEntity participant = (TestLogicEntity)entity;
        participant.UpdateCount++;
        participant.ObservedDelta = deltaTime;
    }

    private static int activeRegistrationCount(GameplayWorld world)
    {
        FieldInfo entries = typeof(GameplayWorldLogicUpdate)
            .GetField("entriesByKey", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The scheduler registration dictionary was not found.");
        return ((System.Collections.IDictionary)entries.GetValue(world.LogicUpdate)!).Count;
    }

    private KinematicMoverManager createKinematicManager()
    {
        KinematicMoverManager manager = this.world.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
            new KinematicMoverManagerSettings { AutoSimulation = true });
        manager.Enable = true;
        return manager;
    }

    private PhysicalScene createBulletTestServices()
    {
        if (this.root.Scene.GetComponent<NetworkEntityManagerComponent>() == null)
        {
            this.root.Scene.AddComponent<NetworkEntityManagerComponent>();
        }

        this.world.AddComponent<UnitManager>();
        this.world.AddComponent<BulletManager>();
        this.world.AddComponent<AoiManagerComponent>();
        PhysicalWorldComponent physicalWorld = this.root.Scene.AddComponent<PhysicalWorldComponent>();
        return this.level.AddComponent<PhysicalScene, PhysicalWorldComponent>(physicalWorld);
    }

    private Unit createPhysicalUnit(long entityId, float3 position)
    {
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, entityId,
            ENetRole.Authority, ENetRole.SimulatedProxy, position, quaternion.identity);
        unit.AddComponent<CharacterController>();
        return unit;
    }

    private static void setServerTime(long time) =>
        TimeInfo.Instance.ServerMinusClientTime = time - TimeInfo.Instance.FrameTime;

    private static int getAvailableUdpPort()
    {
        using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    /// <summary>Ordinary cargo representing the current Bullet ownership path.</summary>
    public sealed class TestCargo : Entity
    {
    }

    /// <summary>Requests sibling migration from its destruction callback.</summary>
    public sealed class MigrationOnDestroy : Entity, IDestroy
    {
        /// <summary>Gets or sets the sibling to migrate.</summary>
        public Entity Sibling { get; set; } = null!;

        /// <summary>Gets or sets the migration destination.</summary>
        public LogicScene Destination { get; set; } = null!;

        /// <summary>Gets or sets the request made during destruction.</summary>
        public ETTask? Task { get; set; }
    }

    /// <summary>Runs a sibling migration when the test trigger is destroyed.</summary>
    [EntitySystem]
    public sealed class MigrationOnDestroySystem : DestroySystem<MigrationOnDestroy>
    {
        /// <inheritdoc />
        protected override void Destroy(MigrationOnDestroy entity)
        {
            entity.Task = GameplaySubtreeMigration.MigrateAsync(entity.Sibling, entity.Destination);
        }
    }

    private sealed class MigrationWorldMutationObserver
    {
        private readonly GameplayWorld originalWorld;
        private readonly GameplayWorld newWorld;
        private readonly LogicScene source;
        private readonly LogicScene destination;

        /// <summary>Captures the scenes and Worlds used by the queued ownership-change test.</summary>
        public MigrationWorldMutationObserver(GameplayWorld originalWorld, GameplayWorld newWorld,
            LogicScene source, LogicScene destination)
        {
            this.originalWorld = originalWorld;
            this.newWorld = newWorld;
            this.source = source;
            this.destination = destination;
        }

        /// <summary>Gets the queued migration request.</summary>
        public ETTask Task { get; private set; } = null!;

        /// <summary>Queues a request and changes both scene associations before dispatch completes.</summary>
        public void RequestThenChangeWorld(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.originalWorld.Parent = this.newWorld;
            this.source.GetComponent<LevelGameWorldComponent>().GameplayWorld = this.newWorld;
            this.destination.GetComponent<LevelGameWorldComponent>().GameplayWorld = this.newWorld;
        }
    }

    private sealed class MigrationTickObserver
    {
        private readonly LogicScene destination;
        private readonly Entity? secondEntity;
        private readonly Entity? thirdEntity;

        /// <summary>Captures the target and optional second participant.</summary>
        public MigrationTickObserver(LogicScene destination, Entity? secondEntity = null, Entity? thirdEntity = null)
        {
            this.destination = destination;
            this.secondEntity = secondEntity;
            this.thirdEntity = thirdEntity;
        }

        /// <summary>Gets the first migration request.</summary>
        public ETTask Task { get; private set; } = null!;

        /// <summary>Gets the second migration request.</summary>
        public ETTask SecondTask { get; private set; } = null!;

        /// <summary>Gets the request made from the first request's completion callback.</summary>
        public ETTask ThirdTask { get; private set; } = null!;

        /// <summary>Gets whether the first request was pending during dispatch.</summary>
        public bool PendingDuringRequest { get; private set; }

        /// <summary>Gets the scene observed by a later callback in the same tick.</summary>
        public LogicScene SceneDuringLaterCallback { get; private set; } = null!;

        private Entity requiredSecondEntity =>
            this.secondEntity ?? throw new InvalidOperationException("The second migration participant is required.");

        private Entity requiredThirdEntity =>
            this.thirdEntity ?? throw new InvalidOperationException("The third migration participant is required.");

        /// <summary>Requests a migration during the tick.</summary>
        public void Request(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.PendingDuringRequest = !this.Task.IsCompleted;
        }

        /// <summary>Records the entity's scene during the tick.</summary>
        public void Observe(Entity entity, float deltaTime)
        {
            this.SceneDuringLaterCallback = entity.Scene();
        }

        /// <summary>Requests the same subtree twice during the tick.</summary>
        public void RequestTwice(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.SecondTask = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
        }

        /// <summary>Requests two subtrees and attempts to overlap the second in a completion callback.</summary>
        public void RequestWithCompletionOverlap(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.Task.OnCompleted(this.requestOverlappingPendingSubtree);
            this.SecondTask = GameplaySubtreeMigration.MigrateAsync(this.requiredSecondEntity, this.destination);
        }

        /// <summary>Requests an ancestor followed by its descendant.</summary>
        public void RequestOverlappingDescendant(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.SecondTask = GameplaySubtreeMigration.MigrateAsync(this.requiredSecondEntity, this.destination);
        }

        /// <summary>Queues disjoint requests before changing their hierarchy to overlap.</summary>
        public void RequestThenOverlap(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.SecondTask = GameplaySubtreeMigration.MigrateAsync(this.requiredSecondEntity, this.destination);
            this.requiredSecondEntity.Parent = entity;
        }

        /// <summary>Queues three subtrees and changes the later pair from the first completion callback.</summary>
        public void RequestThenOverlapFromCompletion(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.Task.OnCompleted(this.overlapPendingSubtrees);
            this.SecondTask = GameplaySubtreeMigration.MigrateAsync(this.requiredSecondEntity, this.destination);
            this.ThirdTask = GameplaySubtreeMigration.MigrateAsync(this.requiredThirdEntity, this.destination);
        }

        private void overlapPendingSubtrees()
        {
            this.requiredSecondEntity.Parent = this.requiredThirdEntity;
        }

        /// <summary>Requests two subtrees and makes the first completion callback throw.</summary>
        public void RequestWithThrowingContinuation(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.Task.OnCompleted(throwFromContinuation);
            this.SecondTask = GameplaySubtreeMigration.MigrateAsync(this.requiredSecondEntity, this.destination);
        }

        private static void throwFromContinuation()
        {
            throw new InvalidOperationException("The migration continuation failed.");
        }

        private void requestOverlappingPendingSubtree()
        {
            this.ThirdTask = GameplaySubtreeMigration.MigrateAsync(this.requiredSecondEntity, this.destination);
        }

        /// <summary>Queues a migration and destroys its target.</summary>
        public void RequestThenDestroyTarget(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.destination.Dispose();
        }

        /// <summary>Queues a migration and destroys its source.</summary>
        public void RequestThenDestroySource(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            entity.Scene().Dispose();
        }

        /// <summary>Queues a migration and destroys its World.</summary>
        public void RequestThenDestroyWorld(Entity entity, float deltaTime)
        {
            GameplayWorld world = entity.GetLevelGameplayWorld();
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            world.Dispose();
        }

        /// <summary>Destroys the World while a cancellation continuation throws.</summary>
        public void RequestThenDestroyWorldWithThrowingContinuation(Entity entity, float deltaTime)
        {
            GameplayWorld world = entity.GetLevelGameplayWorld();
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            this.Task.OnCompleted(throwFromContinuation);
            world.Dispose();
        }

        /// <summary>Queues a migration and fails its tick.</summary>
        public void RequestThenFailTick(Entity entity, float deltaTime)
        {
            this.Task = GameplaySubtreeMigration.MigrateAsync(entity, this.destination);
            throw new InvalidOperationException("The fixed tick failed.");
        }
    }

    /// <summary>Responds to test pings through the normal external session dispatcher.</summary>
    [SessionMessageHandler(ELogicSceneType.Gate | ELogicSceneType.Realm)]
    public sealed class TestExternalPingHandler : SessionMessageHandler<PingMessage>
    {
        /// <inheritdoc />
        protected override async ETTask Run(Session session, PingMessage message)
        {
            session.Send(new PongMessage { PacketId = message.PacketId });
            await ETTask.CompletedTask;
        }
    }

    /// <summary>Initializes test Roots without production network resources.</summary>
    [Invoke((long)ELogicSceneType.None)]
    public sealed class TestRootInit : AInvokeHandler<Invoke_RootInit, ETTask>
    {
        /// <summary>Most recently initialized test Root.</summary>
        public static Root? LastCreatedRoot { get; private set; }

        /// <summary>Optional test-controlled initialization task.</summary>
        public static ETTask? PendingInitialization { get; set; }

        /// <summary>Owner thread that observed cancellation for the pending initialization.</summary>
        public static int CancellationThreadId { get; set; }

        /// <summary>Whether the test initializer deliberately ignores cooperative cancellation.</summary>
        public static bool IgnoreCancellation { get; set; }

        /// <inheritdoc />
        public override async ETTask Handle(Invoke_RootInit args)
        {
            LastCreatedRoot = args.Root;
            ETTask? pending = PendingInitialization;
            if (pending != null)
            {
                void CancelInitialization()
                {
                    CancellationThreadId = Environment.CurrentManagedThreadId;
                    pending.SetException(new Bliss.TaskAbortedException(
                        "Test initialization canceled.", args.CancellationToken));
                }

                if (!IgnoreCancellation)
                {
                    args.CancellationToken?.Add(CancelInitialization);
                }
                try
                {
                    await pending;
                }
                finally
                {
                    args.CancellationToken?.Remove(CancelInitialization);
                }
            }
        }
    }

    private sealed class TestTimerCounter
    {
        internal int Count { get; private set; }

        internal void Increment() => this.Count++;
    }

    private sealed class TestTimerRegistration
    {
        private readonly GameplayWorld world;
        private readonly TestTimerCounter counter;

        internal TestTimerRegistration(GameplayWorld world, TestTimerCounter counter)
        {
            this.world = world;
            this.counter = counter;
        }

        internal void Schedule() => this.world.Timer.ScheduleRepeated(FAULTED_WORLD_TIMER_INTERVAL, this.counter.Increment);
    }

    /// <summary>Data-only participant exercising the shared gameplay entity lifecycle.</summary>
    public sealed class TestLogicEntity : GamePlayEntity
    {
        /// <summary>Number of fixed updates received by this participant.</summary>
        public int UpdateCount;

        /// <summary>Delta received by this participant's most recent fixed update.</summary>
        public float ObservedDelta;
    }

    /// <summary>Observes Root mount and destruction callbacks.</summary>
    public sealed class TestRootLifecycleProbe : Entity, IAwake, IDestroy
    {
        /// <summary>Number of Awake calls.</summary>
        public int AwakeCount;

        /// <summary>Number of Destroy calls.</summary>
        public int DestroyCount;
    }

    /// <summary>Records Root probe initialization.</summary>
    [EntitySystem]
    public sealed class TestRootAwakeProbeSystem : AwakeSystem<TestRootLifecycleProbe>
    {
        /// <inheritdoc />
        protected override void Awake(TestRootLifecycleProbe entity) => entity.AwakeCount++;
    }

    /// <summary>Records Root probe destruction.</summary>
    [EntitySystem]
    public sealed class TestRootDestroyProbeSystem : DestroySystem<TestRootLifecycleProbe>
    {
        /// <inheritdoc />
        protected override void Destroy(TestRootLifecycleProbe entity) => entity.DestroyCount++;
    }

    /// <summary>Observes ordinary Root updates.</summary>
    public sealed class TestRootUpdateProbe : Entity, IEarlyUpdate, IUpdate, ILateUpdate
    {
        /// <summary>Number of EarlyUpdate calls.</summary>
        public int EarlyCount;

        /// <summary>Number of Update calls.</summary>
        public int UpdateCount;

        /// <summary>Number of LateUpdate calls.</summary>
        public int LateCount;

        /// <summary>Optional initialization to fail from the next update.</summary>
        public ETTask? InitializationToFail;

        /// <summary>Optional unhandled failure raised from the next update.</summary>
        public Exception? Failure;

        /// <summary>Optional business RPC error that the probe handles during its next update.</summary>
        public RpcException? HandledBusinessError;

        /// <summary>Number of handled business RPC errors.</summary>
        public int HandledBusinessErrorCount;

        /// <summary>Whether the next update mounts a Root initialization gate.</summary>
        public bool MountGateOnUpdate;
    }

    /// <summary>Records early Root updates.</summary>
    [EntitySystem]
    public sealed class TestRootEarlyProbeSystem : EarlyUpdateSystem<TestRootUpdateProbe>
    {
        /// <inheritdoc />
        protected override void EarlyUpdate(TestRootUpdateProbe entity) => entity.EarlyCount++;
    }

    /// <summary>Records ordinary Root updates.</summary>
    [EntitySystem]
    public sealed class TestRootUpdateProbeSystem : UpdateSystem<TestRootUpdateProbe>
    {
        /// <inheritdoc />
        protected override void Update(TestRootUpdateProbe entity)
        {
            entity.UpdateCount++;
            if (entity.MountGateOnUpdate)
            {
                entity.MountGateOnUpdate = false;
                entity.RootScene().AddComponent<RootInitializationGateComponent>();
            }

            RpcException? businessError = entity.HandledBusinessError;
            entity.HandledBusinessError = null;
            if (businessError != null)
            {
                try
                {
                    throw businessError;
                }
                catch (RpcException)
                {
                    entity.HandledBusinessErrorCount++;
                }
            }

            ETTask? initialization = entity.InitializationToFail;
            entity.InitializationToFail = null;
            initialization?.SetException(new InvalidOperationException("initialization failed"));
            Exception? failure = entity.Failure;
            entity.Failure = null;
            if (failure != null)
            {
                throw failure;
            }
        }
    }

    /// <summary>Records late Root updates.</summary>
    [EntitySystem]
    public sealed class TestRootLateProbeSystem : LateUpdateSystem<TestRootUpdateProbe>
    {
        /// <inheritdoc />
        protected override void LateUpdate(TestRootUpdateProbe entity) => entity.LateCount++;
    }

    /// <summary>Observes ordinary World update phases.</summary>
    public sealed class TestWorldUpdateProbe : GamePlayEntity, IEarlyUpdate, IUpdate, ILateUpdate
    {
        /// <summary>Number of EarlyUpdate calls.</summary>
        public int EarlyCount;

        /// <summary>Number of Update calls.</summary>
        public int UpdateCount;

        /// <summary>Number of LateUpdate calls.</summary>
        public int LateCount;
    }

    /// <summary>Records the probe's EarlyUpdate calls.</summary>
    [EntitySystem]
    public sealed class TestWorldEarlyProbeSystem : EarlyUpdateSystem<TestWorldUpdateProbe>
    {
        /// <inheritdoc />
        protected override void EarlyUpdate(TestWorldUpdateProbe entity) => entity.EarlyCount++;
    }

    /// <summary>Records the probe's Update calls.</summary>
    [EntitySystem]
    public sealed class TestWorldUpdateProbeSystem : UpdateSystem<TestWorldUpdateProbe>
    {
        /// <inheritdoc />
        protected override void Update(TestWorldUpdateProbe entity) => entity.UpdateCount++;
    }

    /// <summary>Records the probe's LateUpdate calls.</summary>
    [EntitySystem]
    public sealed class TestWorldLateProbeSystem : LateUpdateSystem<TestWorldUpdateProbe>
    {
        /// <inheritdoc />
        protected override void LateUpdate(TestWorldUpdateProbe entity) => entity.LateCount++;
    }

    private sealed class PhysicalObserver
    {
        private readonly nint actor;

        internal PhysicalObserver(nint actor)
        {
            this.actor = actor;
        }

        internal float Height { get; private set; } = PHYSICS_INITIAL_HEIGHT;
        internal int UpdateCount { get; private set; }

        internal unsafe void Observe(float deltaTime)
        {
            this.UpdateCount++;
            this.Height = PxRigidActor_getGlobalPose((PxRigidActor*)this.actor).p.y;
        }
    }

    /// <summary>Observes cargo while supplying a deterministic Kinematic platform goal.</summary>
    public sealed class ObservingMoverController : IMoverController
    {
        private readonly TransformComponent cargo;

        /// <summary>Creates a controller observing the supplied cargo.</summary>
        /// <param name="cargo">The transform to observe during platform simulation.</param>
        public ObservingMoverController(TransformComponent cargo)
        {
            this.cargo = cargo;
        }

        /// <summary>The cargo position observed in the last simulation.</summary>
        public float ObservedPosition { get; private set; } = UNOBSERVED_POSITION;

        /// <summary>The delta observed in the last simulation.</summary>
        public float ObservedDelta { get; private set; }

        /// <summary>The number of completed controller updates.</summary>
        public int UpdateCount { get; private set; }

        /// <inheritdoc />
        public void UpdateMovement(out float3 goalPosition, out quaternion goalRotation, float deltaTime)
        {
            this.ObservedPosition = this.cargo.Transform.Location.x;
            this.ObservedDelta = deltaTime;
            this.UpdateCount++;
            goalPosition = moveDirection;
            goalRotation = quaternion.identity;
        }
    }

    /// <summary>Provides a LevelScene preparation boundary without external physical assets.</summary>
    [Event(ELogicSceneType.Level)]
    public sealed class PrepareLevel : AEvent<LogicScene, Event_AfterCreateLevelScene>
    {
        protected override async ETTask Run(LogicScene scene, Event_AfterCreateLevelScene data) =>
            await ETTask.CompletedTask;
    }

    /// <summary>Provides the LevelScene enable boundary for the isolated fixture.</summary>
    [Event(ELogicSceneType.Level)]
    public sealed class EnableLevel : AEvent<LogicScene, Event_EnableLevelScene>
    {
        protected override async ETTask Run(LogicScene scene, Event_EnableLevelScene data) =>
            await ETTask.CompletedTask;
    }

    /// <summary>Observes the real ShooterGear event without spawning networked Bullets.</summary>
    [Event(ELogicSceneType.Level)]
    public sealed class RecordShot : AEvent<LogicScene, GameplayEvent_ShootBullet>
    {
        /// <summary>Number of observed shot events in the current test.</summary>
        public static int Count;

        /// <inheritdoc />
        protected override async ETTask Run(LogicScene scene, GameplayEvent_ShootBullet data)
        {
            Count++;
            await ETTask.CompletedTask;
        }
    }

    /// <summary>Supplies a deterministic movement input and one buffered jump edge.</summary>
    public sealed class TestInputSource : IInputSource
    {
        /// <summary>Whether the next sample contains a jump edge.</summary>
        public bool PressJump = true;
        /// <summary>Whether to add a later cancellation after the jump edge.</summary>
        public bool CancelAfterJump;
        /// <summary>Number of movement-input samples.</summary>
        public int MovementReadCount;

        /// <inheritdoc />
        public float3 GetMovementInput()
        {
            this.MovementReadCount++;
            return moveDirection;
        }

        /// <inheritdoc />
        public float3 GetLookInput() => float3.zero;
        /// <inheritdoc />
        public bool GetActionDown(EGameplayInputAction action) => this.PressJump;
        /// <inheritdoc />
        public void GetActionStatus(List<GameplayInputActionStatus> result)
        {
            if (this.PressJump)
            {
                result.Add(new GameplayInputActionStatus
                {
                    TimStamp = NO_SERVER_TIME_OFFSET,
                    Action = EGameplayInputAction.Jump,
                    Status = EInputActionStatus.Down,
                });
                if (this.CancelAfterJump)
                {
                    result.Add(new GameplayInputActionStatus
                    {
                        TimStamp = FIRST_TICK_TIME,
                        Action = EGameplayInputAction.Jump,
                        Status = EInputActionStatus.Cancel,
                    });
                }
            }

        }
        /// <inheritdoc />
        public quaternion GetCameraRotation() => quaternion.identity;
    }

    /// <summary>Disposes a chosen mover from within a real manager callback.</summary>
    public sealed class DisposingMoverController : IMoverController
    {
        private readonly KinematicRigidbodyMover target;

        /// <summary>Creates a controller that disposes the given mover.</summary>
        public DisposingMoverController(KinematicRigidbodyMover target) => this.target = target;

        /// <inheritdoc />
        public void UpdateMovement(out float3 goalPosition, out quaternion goalRotation, float deltaTime)
        {
            this.target.Dispose();
            goalPosition = moveDirection;
            goalRotation = quaternion.identity;
        }
    }

    /// <summary>Registers a platform from a manager callback.</summary>
    public sealed class AddingMoverController : IMoverController
    {
        private readonly GameplayWorld world;
        /// <summary>The controller created on the first update.</summary>
        public ObservingMoverController? AddedController { get; private set; }

        /// <summary>Creates a controller that registers a platform in the given World.</summary>
        public AddingMoverController(GameplayWorld world) => this.world = world;

        /// <inheritdoc />
        public void UpdateMovement(out float3 goalPosition, out quaternion goalRotation, float deltaTime)
        {
            if (this.AddedController == null)
            {
                TestCargo platform = this.world.AddChild<TestCargo>();
                TransformComponent transform = platform.AddComponent<TransformComponent>();
                platform.AddComponent<GameplayRigidbody, GameplayRigidbodyInitParams>(default);
                KinematicRigidbodyMover mover = platform.AddComponent<KinematicRigidbodyMover>();
                this.AddedController = new ObservingMoverController(transform);
                mover.MoverController = this.AddedController;
            }
            goalPosition = moveDirection;
            goalRotation = quaternion.identity;
        }
    }

    /// <summary>Re-registers one live mover during the first manager callback.</summary>
    public sealed class ReregisteringMoverController : IMoverController
    {
        private readonly KinematicMoverManager manager;
        private readonly KinematicRigidbodyMover mover;
        private bool completed;

        /// <summary>Creates a controller for the given manager and mover.</summary>
        public ReregisteringMoverController(KinematicMoverManager manager, KinematicRigidbodyMover mover)
        {
            this.manager = manager;
            this.mover = mover;
        }

        /// <inheritdoc />
        public void UpdateMovement(out float3 goalPosition, out quaternion goalRotation, float deltaTime)
        {
            if (!this.completed)
            {
                this.completed = true;
                this.manager.UnregisterPhysicsMover(this.mover);
                this.manager.RegisterPhysicsMover(this.mover);
            }
            goalPosition = moveDirection;
            goalRotation = quaternion.identity;
        }
    }

    /// <summary>Records delivery of an internal test message to a Map Root.</summary>
    [MessageHandler(ELogicSceneType.Map)]
    public sealed class InternalPingHandler : MessageHandler<LogicScene, PingMessage>
    {
        /// <summary>Number of delivered messages.</summary>
        public static int Count;

        /// <summary>Optional test callback invoked after a message is counted.</summary>
        public static Action? OnMessage;

        /// <inheritdoc />
        protected override async ETTask Run(LogicScene scene, PingMessage message)
        {
            Count++;
            OnMessage?.Invoke();
            await ETTask.CompletedTask;
        }
    }

    /// <summary>Records delivery of a one-way location message to a Map Root.</summary>
    [MessageHandler(ELogicSceneType.Map)]
    public sealed class InternalLocationHandler : MessageHandler<LogicScene, C2M_CharacterMoveData>
    {
        /// <summary>Number of delivered messages.</summary>
        public static int Count;

        /// <inheritdoc />
        protected override async ETTask Run(LogicScene scene, C2M_CharacterMoveData message)
        {
            Count++;
            await ETTask.CompletedTask;
        }
    }

    /// <summary>Records delivery of an internal RPC to a Map Root.</summary>
    [MessageHandler(ELogicSceneType.Map)]
    public sealed class InternalRequestHandler : MessageHandler<LogicScene, ObjectAddRequest, ObjectAddResponse>
    {
        /// <summary>Number of delivered requests.</summary>
        public static int Count;

        /// <inheritdoc />
        protected override async ETTask Run(LogicScene scene, ObjectAddRequest request, ObjectAddResponse response)
        {
            Count++;
            await ETTask.CompletedTask;
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        internal readonly List<string> Errors = new List<string>();
        internal readonly List<string> Warnings = new List<string>();
        public void Trace(string message) { }
        public void Warning(string message) => this.Warnings.Add(message);
        public void Info(string message) { }
        public void Debug(string message) { }
        public void Error(string message) => this.Errors.Add(message);
        public void Error(Exception exception) => this.Errors.Add(exception.ToString());
        public void Trace(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        public void Warning(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) => this.Warnings.Add(message.ToStringAndClear());
        public void Info(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        public void Debug(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        public void Error(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) => this.Errors.Add(message.ToStringAndClear());
    }
}
