using Bliss;
using Bliss.Core;
using Bliss.Pool;

namespace Bliss.Tests;

/// <summary>Verifies cleanup of the entity test fixture and its registries.</summary>
[NonParallelizable]
public class EntityFixtureCleanupTests
{
    private const int ROOT_ID = 875;
    private const int ROOT_ZONE = 1;

    /// <summary>Rolls back registered managers when Root creation fails.</summary>
    [Test]
    public void RootCreationFailureReleasesRegistries()
    {
        try
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                EntityViewTestHelper.create(ROOT_ID, ROOT_ZONE, nameof(EntityFixtureCleanupTests),
                    () => throw new InvalidOperationException("Root creation failed.")))!;
            Assert.That(error.Message, Is.EqualTo("Root creation failed."));
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
        }
    }

    /// <summary>Releases the fixture in order and reports all cleanup failures.</summary>
    /// <param name="failRoot">Whether a child throws during Root disposal.</param>
    /// <param name="failPool">Whether the pool cleanup callback throws.</param>
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void CleanupPreservesFailuresAndReleasesRemainingResources(bool failRoot, bool failPool)
    {
        TypeManagerOrderProbe orderingProbe = new TypeManagerOrderProbe();
        var (typeManager, entitySystemManager, root) =
            EntityViewTestHelper.create(ROOT_ID, ROOT_ZONE, nameof(EntityFixtureCleanupTests),
                typeManagerFactory: () => orderingProbe);
        if (failRoot) root.Scene.AddChild<ThrowingEntity>();
        ObjectPool.Instance.Clear(typeof(CleanupPoolProbe));
        ObjectPool.Instance.Clear(typeof(UnrelatedPoolProbe));
        CleanupPoolProbe first = new CleanupPoolProbe();
        CleanupPoolProbe second = new CleanupPoolProbe();
        UnrelatedPoolProbe unrelatedFirst = new UnrelatedPoolProbe();
        UnrelatedPoolProbe unrelatedSecond = new UnrelatedPoolProbe();
        ObjectPool.Instance.Recycle(first);
        ObjectPool.Instance.Recycle(second);
        ObjectPool.Instance.Recycle(unrelatedFirst);
        ObjectPool.Instance.Recycle(unrelatedSecond);
        bool poolCleared = false;
        TestDelegate cleanup = () => EntityViewTestHelper.dispose(root, entitySystemManager, typeManager, () =>
        {
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(entitySystemManager.IsDisposed(), Is.False);
            Assert.That(typeManager.IsDisposed(), Is.False);
            ObjectPool.Instance.Clear(typeof(CleanupPoolProbe));
            poolCleared = true;
            if (failPool) throw new InvalidOperationException("Pool cleanup failed.");
        });

        try
        {
            if (failRoot && failPool)
            {
                AggregateException exception = Assert.Throws<AggregateException>(cleanup)!;
                Assert.That(exception.InnerExceptions.Select(error => error.Message),
                    Is.EquivalentTo(new[] { "Root child cleanup failed.", "Pool cleanup failed." }));
            }
            else if (failRoot || failPool)
            {
                string expected = failRoot ? "Root child cleanup failed." : "Pool cleanup failed.";
                Assert.That(Assert.Throws<InvalidOperationException>(cleanup)!.Message, Is.EqualTo(expected));
            }
            else
            {
                Assert.DoesNotThrow(cleanup);
            }
            Assert.That(poolCleared, Is.True);
            Assert.That(entitySystemManager.IsDisposed(), Is.True);
            Assert.That(typeManager.IsDisposed(), Is.True);
            Assert.That(orderingProbe.entitySystemDisposedBeforeTypeManager, Is.True);
            CleanupPoolProbe fetched = ObjectPool.Instance.Fetch<CleanupPoolProbe>();
            UnrelatedPoolProbe unrelated = ObjectPool.Instance.Fetch<UnrelatedPoolProbe>();
            Assert.That(ReferenceEquals(fetched, first) || ReferenceEquals(fetched, second), Is.False);
            Assert.That(ReferenceEquals(unrelated, unrelatedFirst) || ReferenceEquals(unrelated, unrelatedSecond), Is.True);
        }
        finally
        {
            entitySystemManager.Dispose();
            typeManager.Dispose();
            ObjectPool.Instance.Clear(typeof(CleanupPoolProbe));
            ObjectPool.Instance.Clear(typeof(UnrelatedPoolProbe));
        }
    }

    private sealed class TypeManagerOrderProbe : TypeManager
    {
        internal bool entitySystemDisposedBeforeTypeManager;

        protected override void Destroy()
        {
            entitySystemDisposedBeforeTypeManager = EntitySystemManager.Instance == null;
        }
    }

    private sealed class ThrowingEntity : Entity
    {
        /// <summary>Creates an entity that fails during disposal.</summary>
        public ThrowingEntity()
        {
        }

        public override void Dispose()
        {
            base.Dispose();
            throw new InvalidOperationException("Root child cleanup failed.");
        }
    }

    private sealed class CleanupPoolProbe
    {
        /// <summary>Creates a probe for the pool being cleared.</summary>
        public CleanupPoolProbe() { }
    }

    private sealed class UnrelatedPoolProbe
    {
        /// <summary>Creates a probe for an unrelated pool.</summary>
        public UnrelatedPoolProbe() { }
    }
}
