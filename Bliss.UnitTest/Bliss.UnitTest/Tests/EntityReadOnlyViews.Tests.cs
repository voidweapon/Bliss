using System.Collections.Generic;
using Bliss.Core;
using Bliss.Pool;

namespace Bliss.Tests;

/// <summary>Verifies cached read-only views across entity collection lifecycles.</summary>
[NonParallelizable]
public class EntityReadOnlyViewsTests
{
    private const int ROOT_ID = 870;
    private const int ROOT_ZONE = 1;
    private TypeManager _typeManager;
    private EntitySystemManager _entitySystemManager;
    private Root _root;

    /// <summary>Creates the type registry and root used by each test.</summary>
    [SetUp]
    public void SetUp()
    {
        _typeManager = new TypeManager();
        _typeManager.Init(new List<System.Reflection.Assembly>
        {
            typeof(Entity).Assembly,
            typeof(EntityReadOnlyViewsTests).Assembly,
        });
        _typeManager.Register();

        _entitySystemManager = new EntitySystemManager();
        _entitySystemManager.Init();
        _entitySystemManager.Register();
        _root = RootTestHelper.createManualRoot(ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(EntityReadOnlyViewsTests));
    }

    /// <summary>Releases the root and registries after each test.</summary>
    [TearDown]
    public void TearDown()
    {
        try
        {
            _root?.Dispose();
        }
        finally
        {
            ObjectPool.Instance.Clear(typeof(PooledViewProbe));
        }

        _entitySystemManager.Dispose();
        _typeManager.Dispose();
    }

    /// <summary>Verifies empty views are shared and do not allocate backing dictionaries.</summary>
    [Test]
    public void EmptyViewsAreSharedAndDoNotCreateBackingDictionaries()
    {
        ProbeEntity first = new ProbeEntity();
        ProbeEntity second = new ProbeEntity();

        Assert.That(
            typeof(Entity).GetProperty(nameof(Entity.ReadOnlyChildren))?.PropertyType,
            Is.EqualTo(typeof(IReadOnlyDictionary<long, Entity>)));
        Assert.That(
            typeof(Entity).GetProperty(nameof(Entity.ReadOnlyComponents))?.PropertyType,
            Is.EqualTo(typeof(IReadOnlyDictionary<long, Entity>)));
        Assert.That(
            typeof(Entity).GetProperty(nameof(Entity.Children))?.PropertyType,
            Is.EqualTo(typeof(SortedDictionary<long, Entity>)));
        Assert.That(
            typeof(Entity).GetProperty(nameof(Entity.Components))?.PropertyType,
            Is.EqualTo(typeof(SortedDictionary<long, Entity>)));
        Assert.That((first.ReadOnlyChildren, first.ReadOnlyComponents), Is.EqualTo((second.ReadOnlyChildren, second.ReadOnlyComponents)));
        Assert.That(first.HasChildrenStorage || first.HasComponentsStorage, Is.False);
    }

    /// <summary>Verifies views track collection mutations and reject writes.</summary>
    [Test]
    public void ViewsTrackMutationsAndRejectWritesThroughDictionaryInterface()
    {
        ProbeEntity parent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity firstChild = parent.AddChild<ProbeEntity>();
        IReadOnlyDictionary<long, Entity> childView = parent.ReadOnlyChildren;
        ProbeEntity secondChild = parent.AddChild<ProbeEntity>();
        FirstProbeComponent firstComponent = parent.AddComponent<FirstProbeComponent>();
        IReadOnlyDictionary<long, Entity> componentView = parent.ReadOnlyComponents;
        SecondProbeComponent secondComponent = parent.AddComponent<SecondProbeComponent>();

        Assert.That(parent.ReadOnlyChildren, Is.SameAs(childView));
        Assert.That(parent.ReadOnlyComponents, Is.SameAs(componentView));
        Assert.That(childView.Count, Is.EqualTo(2));
        Assert.That(childView[firstChild.Id], Is.SameAs(firstChild));
        Assert.That(childView[secondChild.Id], Is.SameAs(secondChild));
        Assert.That(componentView.Values, Is.EquivalentTo(new Entity[] { firstComponent, secondComponent }));

        Assert.Throws<NotSupportedException>(() => ((IDictionary<long, Entity>)childView).Add(-1, firstChild));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<long, Entity>)componentView).Remove(-1));

        parent.RemoveChild(firstChild.Id);
        parent.RemoveComponent<FirstProbeComponent>();
        Assert.That(childView.Values, Is.EquivalentTo(new[] { secondChild }));
        Assert.That(componentView.Values, Is.EquivalentTo(new[] { secondComponent }));
    }

    /// <summary>Verifies released views reset after removal and pooled entity reuse.</summary>
    /// <param name="reverseReleaseOrder">Whether to release the pooled candidates in reverse order.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void ViewsReturnToSharedEmptyAfterReleaseAndResetWhenPooledEntityIsReused(bool reverseReleaseOrder)
    {
        ProbeEntity parent = _root.Scene.AddChild<ProbeEntity>();
        ProbeEntity child = parent.AddChild<ProbeEntity>();
        FirstProbeComponent component = parent.AddComponent<FirstProbeComponent>();
        IReadOnlyDictionary<long, Entity> priorChildren = parent.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> priorComponents = parent.ReadOnlyComponents;

        parent.RemoveChild(child.Id);
        parent.RemoveComponent<FirstProbeComponent>();
        Assert.That(parent.ReadOnlyChildren, Is.SameAs(new ProbeEntity().ReadOnlyChildren));
        Assert.That(parent.ReadOnlyComponents, Is.SameAs(new ProbeEntity().ReadOnlyComponents));
        Assert.That(parent.ReadOnlyChildren, Is.Not.SameAs(priorChildren));
        Assert.That(parent.ReadOnlyComponents, Is.Not.SameAs(priorComponents));

        parent.AddChild<ProbeEntity>();
        parent.AddComponent<SecondProbeComponent>();
        Assert.That(priorChildren.Count + priorComponents.Count, Is.Zero);

        ObjectPool.Instance.Clear(typeof(PooledViewProbe));
        PooledViewProbe firstPooled = _root.Scene.AddChild<PooledViewProbe>(true);
        PooledViewProbe pooled = _root.Scene.AddChild<PooledViewProbe>(true);
        Assert.That(firstPooled, Is.Not.SameAs(pooled));
        firstPooled.AddChild<ProbeEntity>();
        firstPooled.AddComponent<SecondProbeComponent>();
        pooled.AddChild<ProbeEntity>();
        pooled.AddComponent<FirstProbeComponent>();
        long firstPooledId = firstPooled.Id;
        IReadOnlyDictionary<long, Entity> firstPooledChildren = firstPooled.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> firstPooledComponents = firstPooled.ReadOnlyComponents;
        IReadOnlyDictionary<long, Entity> pooledChildren = pooled.ReadOnlyChildren;
        IReadOnlyDictionary<long, Entity> pooledComponents = pooled.ReadOnlyComponents;
        long pooledId = pooled.Id;
        _root.Scene.RemoveChild(reverseReleaseOrder ? pooledId : firstPooledId);
        _root.Scene.RemoveChild(reverseReleaseOrder ? firstPooledId : pooledId);

        Assert.That(firstPooledChildren, Is.Empty);
        Assert.That(firstPooledComponents, Is.Empty);
        Assert.That(pooledChildren, Is.Empty);
        Assert.That(pooledComponents, Is.Empty);

        PooledViewProbe reused = _root.Scene.AddChild<PooledViewProbe>(true);
        Assert.That(ReferenceEquals(reused, firstPooled) || ReferenceEquals(reused, pooled), Is.True);
        Assert.That(reused.ReadOnlyChildren, Is.Not.SameAs(firstPooledChildren));
        Assert.That(reused.ReadOnlyChildren, Is.Not.SameAs(pooledChildren));
        Assert.That(reused.ReadOnlyComponents, Is.Not.SameAs(firstPooledComponents));
        Assert.That(reused.ReadOnlyComponents, Is.Not.SameAs(pooledComponents));
        Assert.That(reused.ReadOnlyChildren, Is.Empty);
        Assert.That(reused.ReadOnlyComponents, Is.Empty);

        ProbeEntity newChild = reused.AddChild<ProbeEntity>();
        SecondProbeComponent newComponent = reused.AddComponent<SecondProbeComponent>();
        Assert.That(reused.ReadOnlyChildren, Is.Not.SameAs(firstPooledChildren));
        Assert.That(reused.ReadOnlyChildren, Is.Not.SameAs(pooledChildren));
        Assert.That(reused.ReadOnlyChildren, Has.Count.EqualTo(1));
        Assert.That(reused.ReadOnlyChildren[newChild.Id], Is.SameAs(newChild));
        Assert.That(reused.ReadOnlyComponents, Is.Not.SameAs(firstPooledComponents));
        Assert.That(reused.ReadOnlyComponents, Is.Not.SameAs(pooledComponents));
        Assert.That(reused.ReadOnlyComponents, Has.Count.EqualTo(1));
        Assert.That(reused.ReadOnlyComponents.Values, Does.Contain(newComponent));
        Assert.That(firstPooledChildren, Is.Empty);
        Assert.That(firstPooledComponents, Is.Empty);
        Assert.That(pooledChildren, Is.Empty);
        Assert.That(pooledComponents, Is.Empty);
    }

    /// <summary>Exposes entity storage state for allocation assertions.</summary>
    public sealed class ProbeEntity : Entity
    {
        /// <summary>Gets whether child storage has been allocated.</summary>
        public bool HasChildrenStorage => _children != null;

        /// <summary>Gets whether component storage has been allocated.</summary>
        public bool HasComponentsStorage => _components != null;
    }

    /// <summary>Isolates pooled view reuse from other entity types.</summary>
    private sealed class PooledViewProbe : Entity
    {
        /// <summary>Allows the object pool to instantiate this probe.</summary>
        public PooledViewProbe()
        {
        }
    }

    /// <summary>Provides a component type for view mutation tests.</summary>
    public sealed class FirstProbeComponent : Entity
    {
    }

    /// <summary>Provides a second component type for view mutation tests.</summary>
    public sealed class SecondProbeComponent : Entity
    {
    }
}
