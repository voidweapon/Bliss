using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises World movement scheduling, registration and kinematic simulation.</summary>
[NonParallelizable]
public sealed class MoverComponentTests : MoverIntegrationTestBase
{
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
}
