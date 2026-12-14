using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises character movement, input and server transfer integration.</summary>
[NonParallelizable]
public sealed class CharacterMovementTests : MoverIntegrationTestBase
{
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
}
