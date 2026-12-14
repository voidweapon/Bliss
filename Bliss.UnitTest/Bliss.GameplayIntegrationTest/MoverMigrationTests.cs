using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises gameplay subtree migration and ownership validation.</summary>
[NonParallelizable]
public sealed class MoverMigrationTests : MoverIntegrationTestBase
{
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
}
