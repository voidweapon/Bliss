using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Shared fixture that creates production registries and a LevelScene for integration tests.</summary>
[NonParallelizable]
public abstract partial class MoverIntegrationTestBase
{
    protected const int ROOT_ID = 101;

    protected const string SERVER_SCENE_SCHEDULING_TEST_SCENE_NAME =
        "ServerSceneRowsSelectSchedulingPerRootAndDefaultCallersStayOnMainThread";

    protected const int ROOT_ZONE = 1;

    protected const long WORLD_ID = 202;

    protected const long WORLD_INSTANCE_ID = 10001;

    protected const int LEVEL_ID = 303;

    protected const int DESTINATION_LEVEL_ID = 304;

    protected const int NESTED_LEVEL_ID = 305;

    protected const int MOVER_CONFIG_ID = 1;

    protected const int UNIT_CONFIG_ID = 1;

    protected const long TEST_UNIT_ID = 12001;

    protected const long TEST_SCENE_ACTOR_ID = 12002;

    protected const long TEST_SECOND_UNIT_ID = 12003;

    protected const long TEST_THIRD_UNIT_ID = 12004;

    protected const long FIRST_SHOOT_TIME = 11000;

    protected const long SECOND_SHOOT_TIME = 21000;

    protected const long THIRD_SHOOT_TIME = 31000;

    protected const long BEFORE_FIRST_SHOOT_TIME = 10999;

    protected const long UNUPDATED_VIEW_TIME = -1;

    protected const int BULLET_CONFIG_ID = 1;

    protected const long BULLET_ID = 404;

    protected const long INITIAL_TIME = 1000;

    protected const long AFTER_JUMP_GRACE_TIME = 1200;

    protected const long FIRST_TICK_TIME = 1050;

    protected const long DELAYED_TICK_TIME = 1500;

    protected const long NO_SERVER_TIME_OFFSET = 0;

    protected const float UNIT_AXIS = 1f;

    protected const float ZERO_AXIS = 0f;

    protected const float EXPECTED_FIRST_POSITION = 0.5f;

    protected const float EXPECTED_SECOND_POSITION = 1f;

    protected const float INITIAL_POSITION = 0f;

    protected const float UNOBSERVED_POSITION = -1f;

    protected const float POSITION_TOLERANCE = 0.0001f;

    protected const float EXPECTED_DELTA_SECONDS = 0.05f;

    protected const float NETWORK_MOVE_TIME = 0.1f;

    protected const float RESIZED_CAPSULE_RADIUS = 0.75f;

    protected const float RESIZED_CAPSULE_HEIGHT = 3f;

    protected const float INITIAL_CAPSULE_HEIGHT = 2f;

    protected const float RAYCAST_DISTANCE = 10f;

    protected const float RAYCAST_ORIGIN_X = -5f;

    protected const float BULLET_QUERY_RADIUS = 0.5f;

    protected const float IGNORED_UNIT_POSITION = 0.5f;

    protected const float TARGET_UNIT_POSITION = 3f;

    protected const float PATH_COLLISION_TARGET_POSITION = 1.25f;

    protected const float BULLET_QUERY_DISTANCE = 4f;

    protected const long EXPIRED_LIFETIME_MILLISECONDS = 0;

    protected const int ALL_PHYSICS_LAYERS = -1;

    protected const int FIRST_SIMULATION_COUNT = 1;

    protected const int FIRST_INDEX = 0;

    protected const int SECOND_SIMULATION_COUNT = 2;

    protected const int NO_REGISTRATIONS = 0;

    protected const int SINGLE_REGISTRATION = 1;

    protected const int TWO_REGISTRATIONS = 2;

    protected const long ELAPSED_INTERPOLATION_MILLISECONDS = 1000;

    protected const float PHYSICS_INITIAL_HEIGHT = 10f;

    protected const float PHYSICS_IDENTITY_W = 1f;

    protected const float PHYSICS_FIRST_TICK_VELOCITY = -0.49f;

    protected const float PHYSICS_SECOND_TICK_VELOCITY = -0.98f;

    protected const long NEXT_DELAYED_TICK_TIME = 1550;

    protected const int FIRST_MANAGED_ROOT_ID = 501;

    protected const int SECOND_MANAGED_ROOT_ID = 502;

    protected const int CHILD_ROOT_ID = 503;

    protected const int FIRST_GENERATED_ROOT_ID = 10000001;

    protected const long HEALTHY_WORLD_ID = 504;

    protected const long HEALTHY_WORLD_INSTANCE_ID = 10002;

    protected const int SUPPRESS_INFO_LOG_LEVEL = 4;

    protected const long FAULTED_WORLD_TIMER_INTERVAL = 200;

    protected const int MESSAGE_TEST_TIMEOUT_SECONDS = 3;

    protected const int GATEWAY_TEST_TIMEOUT_SECONDS = 4;

    protected const int MAX_MESSAGES_PER_FETCH = 1000;

    protected const int MESSAGE_TEST_RPC_TIMEOUT_MILLISECONDS = 3000;

    protected const int MESSAGE_TEST_POLL_INTERVAL_MILLISECONDS = 1;

    protected const int MESSAGE_TEST_DEADLINE_MILLISECONDS = 200;

    protected const int FATAL_PUBLICATION_LOCK_TEST_WAIT_MILLISECONDS = 50;

    protected const int FATAL_CANCELLATION_GRACE_TEST_MARGIN_MILLISECONDS = 50;

    protected static readonly float3 moveDirection = new float3(UNIT_AXIS, ZERO_AXIS, ZERO_AXIS);

    protected static readonly Action<Entity, float> recordLogicCallback = recordLogicUpdate;

    protected static readonly MethodInfo registerSingleton =
        typeof(ASingleton).GetMethod("Register", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Singleton registration method was not found.");

    protected static readonly PropertyInfo frameTime =
        typeof(TimeInfo).GetProperty(nameof(TimeInfo.FrameTime))
        ?? throw new InvalidOperationException("TimeInfo.FrameTime was not found.");

    protected static readonly Action<Root> earlyUpdate =
        (typeof(Root).GetMethod("EarlyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.EarlyUpdate was not found."))
        .CreateDelegate<Action<Root>>();

    protected static readonly Action<Root> update =
        (typeof(Root).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.Update was not found."))
        .CreateDelegate<Action<Root>>();

    protected static readonly Action<Root> lateUpdate =
        (typeof(Root).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.LateUpdate was not found."))
        .CreateDelegate<Action<Root>>();

    protected static readonly Action<RootManager> rootManagerEarlyUpdate =
        (typeof(RootManager).GetMethod("EarlyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager.EarlyUpdate was not found."))
        .CreateDelegate<Action<RootManager>>();

    protected static readonly Action<RootManager> rootManagerUpdate =
        (typeof(RootManager).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager.Update was not found."))
        .CreateDelegate<Action<RootManager>>();

    protected TypeManager typeManager = null!;

    protected EntitySystemManager entitySystemManager = null!;

    protected EventSystem eventSystem = null!;

    protected ConfigManager configManager = null!;

    protected MoverHandlerManager handlerManager = null!;

    protected Root root = null!;

    protected GameplayWorld world = null!;

    protected LogicScene level = null!;

    protected string previousDirectory = null!;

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
            typeof(MoverIntegrationTestBase).Assembly,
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
        this.root = createManualRoot(ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(MoverIntegrationTestBase));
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
}
