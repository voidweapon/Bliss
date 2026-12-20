using System.Reflection;
using Bliss.Core;
using ET;

namespace Bliss.Tests;

/// <summary>Verifies the public parent mutation API and its hierarchy invariants.</summary>
[NonParallelizable]
public class EntityParentApiTests
{
    private const int ROOT_ID = 871;
    private const int ROOT_ZONE = 1;
    private const long GAMEPLAY_WORLD_ID = 872;
    private const long GAMEPLAY_WORLD_INSTANCE_ID = 10003;
    private const long UNMOUNTED_INSTANCE_ID = 10004;
    private const int LEVEL_SCENE_ID = 873;
    private const int LEVEL_SCENE_CONFIG_ID = 874;
    private TypeManager _typeManager;
    private EntitySystemManager _entitySystemManager;
    private Root _root;

    /// <summary>Creates the type registry and root used by each test.</summary>
    [SetUp]
    public void SetUp()
    {
        (_typeManager, _entitySystemManager, _root) =
            EntityViewTestFixture.create(ROOT_ID, ROOT_ZONE, nameof(EntityParentApiTests));
    }

    /// <summary>Releases the root and registries after each test.</summary>
    [TearDown]
    public void TearDown()
    {
        EntityViewTestFixture.dispose(_root, _entitySystemManager, _typeManager);
    }

    /// <summary>Verifies that Parent remains readable while writes use the assembly-scoped setter.</summary>
    [Test]
    public void ParentKeepsPublicGetterAndRestrictsSetterToAssembly()
    {
        PropertyInfo parent = typeof(Entity).GetProperty(nameof(Entity.Parent));
        MethodInfo setter = parent.GetSetMethod(true);

        Assert.That(parent.GetMethod.IsPublic, Is.True);
        Assert.That(setter, Is.Not.Null);
        Assert.That(setter.IsPublic, Is.False);
        Assert.That(typeof(Entity).GetMethod(nameof(Entity.SetParent), new[] { typeof(Entity) }),
            Has.Property(nameof(MethodInfo.IsPublic)).True);
    }

    /// <summary>Verifies that SetParent moves an entity and updates both parent views.</summary>
    [Test]
    public void SetParentMovesEntityBetweenParentsAndUpdatesTreeViews()
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity destination = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = originalParent.AddChild<ProbeEntity>();
        IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;

        child.SetParent(destination);
        IReadOnlyDictionary<long, Entity> destinationChildren = destination.ReadOnlyChildren;

        Assert.That(child.Parent, Is.SameAs(destination));
        Assert.That(originalParent.GetChild<ProbeEntity>(child.Id), Is.Null);
        Assert.That(destination.GetChild<ProbeEntity>(child.Id), Is.SameAs(child));
        Assert.That(originalChildren, Is.Empty);
        Assert.That(destinationChildren[child.Id], Is.SameAs(child));
        Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
    }

    /// <summary>Verifies invalid parent changes leave the existing hierarchy unchanged.</summary>
    [Test]
    public void SetParentRejectsNullSelfAndDescendantWithoutChangingExistingRelations()
    {
        ProbeEntity parent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = parent.AddChild<ProbeEntity>();
        ProbeEntity grandchild = child.AddChild<ProbeEntity>();
        IReadOnlyDictionary<long, Entity> parentChildren = parent.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> childChildren = child.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> grandchildChildren = grandchild.ReadOnlyChildren;

        void assertUnchanged()
        {
            Assert.That(parent.Parent, Is.SameAs(_root.Scene));
            Assert.That(child.Parent, Is.SameAs(parent));
            Assert.That(grandchild.Parent, Is.SameAs(child));
            Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
            Assert.That(grandchild.LogicScene, Is.SameAs(_root.Scene));
            Assert.That(parent.ReadOnlyChildren, Is.SameAs(parentChildren));
            Assert.That(parentChildren, Has.Count.EqualTo(1));
            Assert.That(parentChildren[child.Id], Is.SameAs(child));
            Assert.That(child.ReadOnlyChildren, Is.SameAs(childChildren));
            Assert.That(childChildren, Has.Count.EqualTo(1));
            Assert.That(childChildren[grandchild.Id], Is.SameAs(grandchild));
            Assert.That(grandchild.ReadOnlyChildren, Is.SameAs(grandchildChildren));
            Assert.That(grandchildChildren, Is.Empty);
        }

        ArgumentNullException nullError = Assert.Throws<ArgumentNullException>(() => child.SetParent(null!))!;
        Assert.That(nullError.ParamName, Is.EqualTo("parent"));
        Assert.That(nullError.Message, Does.StartWith("The parent cannot be null."));
        assertUnchanged();
        ArgumentException selfError = Assert.Throws<ArgumentException>(() => child.SetParent(child))!;
        Assert.That(selfError.ParamName, Is.EqualTo("parent"));
        Assert.That(selfError.Message, Does.StartWith("An entity cannot be its own parent."));
        assertUnchanged();
        Assert.Throws<InvalidOperationException>(() => parent.SetParent(grandchild));
        assertUnchanged();
    }

    /// <summary>Rejects a live destination without a scene without changing the existing tree.</summary>
    [Test]
    public void SetParentRejectsLiveDestinationWithoutScene()
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = originalParent.AddChild<ProbeEntity>();
        IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;
        ProbeEntity destination = new ProbeEntity();
        destination.setInstanceId(UNMOUNTED_INSTANCE_ID);
        Assert.That(destination.IsDisposed, Is.False);
        Assert.That(destination.LogicScene, Is.Null);
        IReadOnlyDictionary<long, Entity> destinationChildren = destination.ReadOnlyChildren;

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => child.SetParent(destination))!;

        Assert.That(error.Message, Is.EqualTo("The destination parent must belong to a logic scene."));
        Assert.That(child.Parent, Is.SameAs(originalParent));
        Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
        Assert.That(originalChildren, Has.Count.EqualTo(1));
        Assert.That(originalChildren[child.Id], Is.SameAs(child));
        Assert.That(destination.ReadOnlyChildren, Is.SameAs(destinationChildren));
        Assert.That(destinationChildren, Is.Empty);
        Assert.That(destination.Parent, Is.Null);
        Assert.That(destination.LogicScene, Is.Null);

        InvalidOperationException setterError = Assert.Throws<InvalidOperationException>(() => child.Parent = destination)!;
        Assert.That(setterError.Message, Is.EqualTo("The destination parent must belong to a logic scene."));
        Assert.That(child.Parent, Is.SameAs(originalParent));
        Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
        Assert.That(originalChildren, Has.Count.EqualTo(1));
        Assert.That(originalChildren[child.Id], Is.SameAs(child));
        Assert.That(destination.ReadOnlyChildren, Is.SameAs(destinationChildren));
        Assert.That(destinationChildren, Is.Empty);
        Assert.That(destination.Parent, Is.Null);
        Assert.That(destination.LogicScene, Is.Null);
    }

    /// <summary>Verifies the internal parent setter preserves hierarchy on invalid values.</summary>
    /// <param name="self">Whether the rejected value is the entity itself rather than null.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void ParentSetterRejectsNullAndSelf(bool self)
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = originalParent.AddChild<ProbeEntity>();
        IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> childChildren = child.ReadOnlyChildren;
        if (self)
        {
            ArgumentException error = Assert.Throws<ArgumentException>(() => child.Parent = child)!;
            Assert.That(error.ParamName, Is.EqualTo("parent"));
            Assert.That(error.Message, Does.StartWith("An entity cannot be its own parent."));
        }
        else
        {
            ArgumentNullException error = Assert.Throws<ArgumentNullException>(() => child.Parent = null!)!;
            Assert.That(error.ParamName, Is.EqualTo("parent"));
            Assert.That(error.Message, Does.StartWith("The parent cannot be null."));
        }

        Assert.That(child.Parent, Is.SameAs(originalParent));
        Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
        Assert.That(originalChildren, Has.Count.EqualTo(1));
        Assert.That(originalChildren[child.Id], Is.SameAs(child));
        Assert.That(child.ReadOnlyChildren, Is.SameAs(childChildren));
        Assert.That(childChildren, Is.Empty);
    }

    /// <summary>Verifies AddChild rejects invalid destination parents without moving the child.</summary>
    /// <param name="self">Whether the destination is the child rather than a live entity without a scene.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void AddChildRejectsInvalidDestination(bool self)
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = originalParent.AddChild<ProbeEntity>();
        ProbeEntity destination = self ? child : new ProbeEntity();
        if (!self)
        {
            destination.setInstanceId(UNMOUNTED_INSTANCE_ID);
            Assert.That(destination.IsDisposed, Is.False);
            Assert.That(destination.LogicScene, Is.Null);
        }
        IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> destinationChildren = destination.ReadOnlyChildren;

        if (self)
        {
            ArgumentException error = Assert.Throws<ArgumentException>(() => destination.AddChild(child))!;
            Assert.That(error.ParamName, Is.EqualTo("parent"));
            Assert.That(error.Message, Does.StartWith("An entity cannot be its own parent."));
        }
        else
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => destination.AddChild(child))!;
            Assert.That(error.Message, Is.EqualTo("The destination parent must belong to a logic scene."));
        }

        Assert.That(child.Parent, Is.SameAs(originalParent));
        Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
        Assert.That(originalChildren, Has.Count.EqualTo(1));
        Assert.That(originalChildren[child.Id], Is.SameAs(child));
        Assert.That(destination.ReadOnlyChildren, Is.SameAs(destinationChildren));
        Assert.That(destinationChildren, Is.Empty);
        if (!self)
        {
            Assert.That(destination.Parent, Is.Null);
            Assert.That(destination.LogicScene, Is.Null);
        }
    }

    /// <summary>Verifies AddComponent rejects invalid owners without moving the component.</summary>
    /// <param name="self">Whether the destination is the component rather than a live entity without a scene.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void AddComponentRejectsInvalidDestination(bool self)
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity component = originalParent.AddComponent<ProbeEntity>();
        ProbeEntity destination = self ? component : new ProbeEntity();
        if (!self)
        {
            destination.setInstanceId(UNMOUNTED_INSTANCE_ID);
            Assert.That(destination.IsDisposed, Is.False);
            Assert.That(destination.LogicScene, Is.Null);
        }
        IReadOnlyDictionary<long, Entity> originalComponents = originalParent.ReadOnlyComponents;
        IReadOnlyDictionary<long, Entity> destinationComponents = destination.ReadOnlyComponents;

        if (self)
        {
            ArgumentException error = Assert.Throws<ArgumentException>(() => destination.AddComponent(component))!;
            Assert.That(error.ParamName, Is.EqualTo("value"));
            Assert.That(error.Message, Does.StartWith("An entity cannot be its own parent."));
        }
        else
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => destination.AddComponent(component))!;
            Assert.That(error.Message, Is.EqualTo("The destination parent must belong to a logic scene."));
        }

        Assert.That(component.Parent, Is.SameAs(originalParent));
        Assert.That(component.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.LogicScene, Is.SameAs(_root.Scene));
        Assert.That(originalParent.ReadOnlyComponents, Is.SameAs(originalComponents));
        Assert.That(originalComponents, Has.Count.EqualTo(1));
        Assert.That(originalComponents.Values, Does.Contain(component));
        Assert.That(destination.ReadOnlyComponents, Is.SameAs(destinationComponents));
        Assert.That(destinationComponents, Is.Empty);
        if (!self)
        {
            Assert.That(destination.Parent, Is.Null);
            Assert.That(destination.LogicScene, Is.Null);
        }
    }

    /// <summary>Verifies internal migration rejects invalid parents without moving the subtree.</summary>
    [Test]
    public void MigrationRejectsNullSelfAndDestinationWithoutScene()
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = originalParent.AddChild<ProbeEntity>();
        ProbeEntity grandchild = child.AddChild<ProbeEntity>();
        ProbeEntity destination = new ProbeEntity();
        destination.setInstanceId(UNMOUNTED_INSTANCE_ID);
        Assert.That(destination.IsDisposed, Is.False);
        Assert.That(destination.LogicScene, Is.Null);
        IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> subtreeChildren = child.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> destinationChildren = destination.ReadOnlyChildren;

        void assertUnchanged()
        {
            Assert.That(child.Parent, Is.SameAs(originalParent));
            Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
            Assert.That(grandchild.Parent, Is.SameAs(child));
            Assert.That(grandchild.LogicScene, Is.SameAs(_root.Scene));
            Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
            Assert.That(originalChildren, Has.Count.EqualTo(1));
            Assert.That(originalChildren[child.Id], Is.SameAs(child));
            Assert.That(child.ReadOnlyChildren, Is.SameAs(subtreeChildren));
            Assert.That(subtreeChildren, Has.Count.EqualTo(1));
            Assert.That(subtreeChildren[grandchild.Id], Is.SameAs(grandchild));
            Assert.That(destination.ReadOnlyChildren, Is.SameAs(destinationChildren));
            Assert.That(destinationChildren, Is.Empty);
            Assert.That(destination.LogicScene, Is.Null);
        }

        ArgumentNullException nullError = Assert.Throws<ArgumentNullException>(() => child.migrateLevelSceneParent(null!))!;
        Assert.That(nullError.ParamName, Is.EqualTo("destination"));
        Assert.That(nullError.Message, Does.StartWith("The parent cannot be null."));
        assertUnchanged();

        ArgumentException selfError = Assert.Throws<ArgumentException>(() => child.migrateLevelSceneParent(child))!;
        Assert.That(selfError.ParamName, Is.EqualTo("destination"));
        Assert.That(selfError.Message, Does.StartWith("An entity cannot be its own parent."));
        assertUnchanged();

        InvalidOperationException sceneError =
            Assert.Throws<InvalidOperationException>(() => child.migrateLevelSceneParent(destination))!;
        Assert.That(sceneError.Message, Is.EqualTo("The destination parent must belong to a logic scene."));
        assertUnchanged();
    }

    /// <summary>Rejects a disposed destination without changing the existing parent or scene.</summary>
    [Test]
    public void SetParentRejectsDisposedDestinationWithoutChangingRelations()
    {
        ProbeEntity originalParent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = originalParent.AddChild<ProbeEntity>();
        IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;
        ProbeEntity disposedParent = _root.Scene.AddChild<ProbeEntity>();
        disposedParent.Dispose();

        Assert.Throws<InvalidOperationException>(() => child.SetParent(disposedParent));

        Assert.That(child.Parent, Is.SameAs(originalParent));
        Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
        Assert.That(originalChildren, Has.Count.EqualTo(1));
        Assert.That(originalChildren[child.Id], Is.SameAs(child));
        Assert.That(disposedParent.ReadOnlyChildren, Is.Empty);
        Assert.That(child.LogicScene, Is.SameAs(_root.Scene));
    }

    /// <summary>Rejects direct reparenting out of a LevelScene without partially changing either tree.</summary>
    [Test]
    public void SetParentRejectsDirectLevelSceneReparentWithoutChangingRelations()
    {
        var eventSystem = new EventSystem();
        eventSystem.Init();
        eventSystem.Register();

        try
        {
            GameplayWorld gameplayWorld = GameplayWorldFactory.Create(
                _root.Scene,
                GAMEPLAY_WORLD_ID,
                GAMEPLAY_WORLD_INSTANCE_ID,
                nameof(GameplayWorld));
            LogicScene levelScene = LevelSceneFactory.Create(
                gameplayWorld,
                gameplayWorld,
                LEVEL_SCENE_CONFIG_ID,
                LEVEL_SCENE_ID,
                nameof(LEVEL_SCENE_ID)).GetAwaiter().GetResult();
            ProbeEntity originalParent = levelScene.AddChild<ProbeEntity>();
            ProbeEntity child = originalParent.AddChild<ProbeEntity>();
            IReadOnlyDictionary<long, Entity> originalChildren = originalParent.ReadOnlyChildren;
            IReadOnlyDictionary<long, Entity> worldChildren = gameplayWorld.ReadOnlyChildren;

            Assert.Throws<InvalidOperationException>(() => child.SetParent(gameplayWorld));

            Assert.That(child.Parent, Is.SameAs(originalParent));
            Assert.That(originalParent.ReadOnlyChildren, Is.SameAs(originalChildren));
            Assert.That(originalChildren, Has.Count.EqualTo(1));
            Assert.That(originalChildren[child.Id], Is.SameAs(child));
            Assert.That(gameplayWorld.ReadOnlyChildren, Is.SameAs(worldChildren));
            Assert.That(worldChildren[levelScene.Id], Is.SameAs(levelScene));
            Assert.That(worldChildren, Has.Count.EqualTo(1));
            Assert.That(worldChildren.Values, Does.Not.Contain(child));
            Assert.That(child.LogicScene, Is.SameAs(levelScene));
        }
        finally
        {
            eventSystem.Dispose();
        }
    }

    /// <summary>Provides a concrete entity type for parent API tests.</summary>
    public sealed class ProbeEntity : Entity
    {
        internal void setInstanceId(long instanceId)
        {
            InstanceId = instanceId;
        }
    }
}
