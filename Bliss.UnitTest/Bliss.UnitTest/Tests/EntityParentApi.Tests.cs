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
    private const int LEVEL_SCENE_ID = 873;
    private const int LEVEL_SCENE_CONFIG_ID = 874;
    private TypeManager _typeManager;
    private EntitySystemManager _entitySystemManager;
    private Root _root;

    /// <summary>Creates the type registry and root used by each test.</summary>
    [SetUp]
    public void SetUp()
    {
        _typeManager = new TypeManager();
        _typeManager.Init(new List<Assembly>
        {
            typeof(Entity).Assembly,
            typeof(EntityParentApiTests).Assembly,
        });
        _typeManager.Register();

        _entitySystemManager = new EntitySystemManager();
        _entitySystemManager.Init();
        _entitySystemManager.Register();
        _root = RootTestHelper.createManualRoot(ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(EntityParentApiTests));
    }

    /// <summary>Releases the root and registries after each test.</summary>
    [TearDown]
    public void TearDown()
    {
        _root?.Dispose();
        _entitySystemManager.Dispose();
        _typeManager.Dispose();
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

        Assert.Throws<Exception>(() => child.SetParent(null!));
        Assert.Throws<Exception>(() => child.SetParent(child));
        Assert.Throws<InvalidOperationException>(() => parent.SetParent(grandchild));

        Assert.That(child.Parent, Is.SameAs(parent));
        Assert.That(grandchild.Parent, Is.SameAs(child));
        Assert.That(parent.GetChild<ProbeEntity>(child.Id), Is.SameAs(child));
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
    }
}
