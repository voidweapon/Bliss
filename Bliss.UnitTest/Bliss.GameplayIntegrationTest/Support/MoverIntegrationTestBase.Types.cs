namespace Bliss.GameplayIntegrationTest;

/// <summary>Shared probes, handlers and observers used by the Mover and Root integration tests.</summary>
public abstract partial class MoverIntegrationTestBase
{
    protected static void invokeServerMove(Unit unit, C2M_CharacterMoveData message)
    {
        Type handlerType = typeof(CharacterMovementComponentSystems).Assembly.GetType(
            "Bliss.MessageHandler_C2M_CharacterMoveData")
            ?? throw new InvalidOperationException("The server movement handler was not found.");
        MethodInfo handler = handlerType.GetMethod("HandleMessage", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("The server movement handler entry was not found.");
        ETTask task = (ETTask)handler.Invoke(null, new object[] { unit, message })!;
        task.GetAwaiter().GetResult();
    }

    protected sealed class TestSynchronizationContext : System.Threading.SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(System.Threading.SendOrPostCallback, object?)>
            queue = new System.Collections.Concurrent.ConcurrentQueue<(System.Threading.SendOrPostCallback, object?)>();

        public override void Post(System.Threading.SendOrPostCallback callback, object? state)
        {
            queue.Enqueue((callback, state));
        }

    }

    protected static ServerScene createServerScene(int id, int schedulingMode,
        string sceneType = nameof(ELogicSceneType.None),
        string name = SERVER_SCENE_SCHEDULING_TEST_SCENE_NAME, int outerPort = 0)
    {
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id,
            Process = ROOT_ZONE,
            Zone = ROOT_ZONE,
            SceneType = sceneType,
            Name = name,
            OuterPort = outerPort,
            RootSchedulingMode = schedulingMode,
            IsTest = true,
        }));

        ServerScene scene = ServerScene.DeserializeServerScene(document.RootElement);
        scene.EndInit();
        return scene;
    }

    protected static void recordLogicUpdate(Entity entity, float deltaTime)
    {
        TestLogicEntity participant = (TestLogicEntity)entity;
        participant.UpdateCount++;
        participant.ObservedDelta = deltaTime;
    }

    protected static int activeRegistrationCount(GameplayWorld world)
    {
        FieldInfo entries = typeof(GameplayWorldLogicUpdate)
            .GetField("entriesByKey", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The scheduler registration dictionary was not found.");
        return ((System.Collections.IDictionary)entries.GetValue(world.LogicUpdate)!).Count;
    }

    protected KinematicMoverManager createKinematicManager()
    {
        KinematicMoverManager manager = this.world.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(
            new KinematicMoverManagerSettings { AutoSimulation = true });
        manager.Enable = true;
        return manager;
    }

    protected PhysicalScene createBulletTestServices()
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

    protected Unit createPhysicalUnit(long entityId, float3 position)
    {
        Unit unit = UnitHelper.CreateMinimalUnit(this.level, UNIT_CONFIG_ID, entityId,
            ENetRole.Authority, ENetRole.SimulatedProxy, position, quaternion.identity);
        unit.AddComponent<CharacterController>();
        return unit;
    }

    protected static void setServerTime(long time) =>
        TimeInfo.Instance.ServerMinusClientTime = time - TimeInfo.Instance.FrameTime;

    protected static int getAvailableUdpPort()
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

    protected sealed class MigrationWorldMutationObserver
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
            this.originalWorld.SetParent(this.newWorld);
            this.source.GetComponent<LevelGameWorldComponent>().GameplayWorld = this.newWorld;
            this.destination.GetComponent<LevelGameWorldComponent>().GameplayWorld = this.newWorld;
        }
    }

    protected sealed class MigrationTickObserver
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
            this.requiredSecondEntity.SetParent(entity);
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
            this.requiredSecondEntity.SetParent(this.requiredThirdEntity);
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

        public static Func<Root, ETTask>? CustomInitialization { get; set; }

        public static Func<Invoke_RootInit, ETTask>? InitializationWithCancellation { get; set; }

        /// <summary>Owner thread that observed cancellation for the pending initialization.</summary>
        public static int CancellationThreadId { get; set; }

        /// <summary>Whether the test initializer deliberately ignores cooperative cancellation.</summary>
        public static bool IgnoreCancellation { get; set; }

        /// <inheritdoc />
        public override async ETTask Handle(Invoke_RootInit args)
        {
            LastCreatedRoot = args.Root;
            if (InitializationWithCancellation != null)
            {
                await InitializationWithCancellation(args);
            }
            if (CustomInitialization != null)
            {
                await CustomInitialization(args.Root);
            }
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

    protected sealed class TestTimerCounter
    {
        internal int Count { get; private set; }

        internal void Increment() => this.Count++;
    }

    protected sealed class TestTimerRegistration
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

        public int AwakeThreadId;

        public System.Threading.SynchronizationContext? AwakeContext;

        /// <summary>Number of Destroy calls.</summary>
        public int DestroyCount;

        /// <summary>Thread that ran the Destroy callback.</summary>
        public int DestroyThreadId;

        /// <summary>Optional observation invoked on the Root owner while destroying this probe.</summary>
        public Action? OnDestroy;
    }

    /// <summary>Records Root probe initialization.</summary>
    [EntitySystem]
    public sealed class TestRootAwakeProbeSystem : AwakeSystem<TestRootLifecycleProbe>
    {
        /// <inheritdoc />
        protected override void Awake(TestRootLifecycleProbe entity)
        {
            entity.AwakeCount++;
            entity.AwakeThreadId = Environment.CurrentManagedThreadId;
            entity.AwakeContext = System.Threading.SynchronizationContext.Current;
        }
    }

    /// <summary>Records Root probe destruction.</summary>
    [EntitySystem]
    public sealed class TestRootDestroyProbeSystem : DestroySystem<TestRootLifecycleProbe>
    {
        /// <inheritdoc />
        protected override void Destroy(TestRootLifecycleProbe entity)
        {
            entity.DestroyThreadId = Environment.CurrentManagedThreadId;
            System.Threading.Volatile.Write(ref entity.DestroyCount, entity.DestroyCount + 1);
            entity.OnDestroy?.Invoke();
        }
    }

    /// <summary>Observes ordinary Root updates.</summary>
    public sealed class TestRootUpdateProbe : Entity, IEarlyUpdate, IUpdate, ILateUpdate
    {
        /// <summary>Owner thread that ran EarlyUpdate.</summary>
        public int EarlyThreadId;

        /// <summary>Owner thread that ran Update.</summary>
        public int UpdateThreadId;

        /// <summary>Owner thread that ran LateUpdate.</summary>
        public int LateThreadId;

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

        /// <summary>Optional callback invoked on the owner thread during EarlyUpdate.</summary>
        public Action? OnEarly;

        /// <summary>Optional callback invoked on the owner thread during Update, after the probe's failure hooks.</summary>
        public Action? OnUpdate;

        /// <summary>Optional callback invoked on the owner thread during LateUpdate.</summary>
        public Action? OnLate;
    }

    /// <summary>Records early Root updates.</summary>
    [EntitySystem]
    public sealed class TestRootEarlyProbeSystem : EarlyUpdateSystem<TestRootUpdateProbe>
    {
        /// <inheritdoc />
        protected override void EarlyUpdate(TestRootUpdateProbe entity)
        {
            entity.EarlyCount++;
            System.Threading.Volatile.Write(ref entity.EarlyThreadId, Environment.CurrentManagedThreadId);
            entity.OnEarly?.Invoke();
        }
    }

    /// <summary>Records ordinary Root updates.</summary>
    [EntitySystem]
    public sealed class TestRootUpdateProbeSystem : UpdateSystem<TestRootUpdateProbe>
    {
        /// <inheritdoc />
        protected override void Update(TestRootUpdateProbe entity)
        {
            entity.UpdateCount++;
            System.Threading.Volatile.Write(ref entity.UpdateThreadId, Environment.CurrentManagedThreadId);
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

            entity.OnUpdate?.Invoke();
        }
    }

    /// <summary>Records late Root updates.</summary>
    [EntitySystem]
    public sealed class TestRootLateProbeSystem : LateUpdateSystem<TestRootUpdateProbe>
    {
        /// <inheritdoc />
        protected override void LateUpdate(TestRootUpdateProbe entity)
        {
            entity.LateCount++;
            System.Threading.Volatile.Write(ref entity.LateThreadId, Environment.CurrentManagedThreadId);
            entity.OnLate?.Invoke();
        }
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

    protected sealed class PhysicalObserver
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

    protected sealed class RecordingLogger : ILogger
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
