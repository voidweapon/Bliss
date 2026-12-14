using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises physics-backed movable characters, bullets and physical scenes.</summary>
[NonParallelizable]
public sealed class MoverPhysicsTests : MoverIntegrationTestBase
{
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
            completeRootCreation(rootManager.Create(mapId, ROOT_ZONE, ELogicSceneType.Map,
                nameof(ServerMapInitializationCreatesKinematicManager), useInitializationGate: true));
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
            long firstTickTime = TimeInfo.Instance.ServerFrameTime() + GameplayWorldLogicUpdate.STEP_MILLISECONDS;
            earlyUpdate(mapRoot);
            setServerTime(firstTickTime);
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
            Root mapRoot = rootManager.Get(mapId);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                if (mapRoot.InitializationState == ERootInitializationState.Failed)
                {
                    return true;
                }
                World.Instance.Update();
                World.Instance.LateUpdate();
                return mapRoot.InitializationState == ERootInitializationState.Failed;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            Assert.That(mapRoot.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(mapRoot.Scene.GetComponent<RootInitializationGateComponent>(), Is.Not.Null);
            TestRootUpdateProbe probe = mapRoot.Scene.AddChild<TestRootUpdateProbe>();
            earlyUpdate(mapRoot);
            update(mapRoot);
            Assert.That(probe.UpdateCount, Is.Zero);
            rootManagerEarlyUpdate(rootManager);
            InvalidDataException failure = Assert.Throws<InvalidDataException>(() => create.GetAwaiter().GetResult())!;
            Assert.That(failure.Message, Does.Contain(levelName));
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
            completeRootCreation(
                rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, nameof(FIRST_MANAGED_ROOT_ID)));
            Root firstRoot = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            Root child = firstRoot.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, nameof(CHILD_ROOT_ID));
            completeRootCreation(
                rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, nameof(SECOND_MANAGED_ROOT_ID)));
            Root secondRoot = rootManager.Get(SECOND_MANAGED_ROOT_ID);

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
            long firstTickTime = TimeInfo.Instance.ServerFrameTime() + GameplayWorldLogicUpdate.STEP_MILLISECONDS;
            setServerTime(firstTickTime);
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
            setServerTime(firstTickTime + DELAYED_TICK_TIME - FIRST_TICK_TIME);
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
            setServerTime(firstTickTime + NEXT_DELAYED_TICK_TIME - FIRST_TICK_TIME);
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
}
