using BenchmarkDotNet.Attributes;
using Bliss;
using Bliss.Core;
using Bliss.Pool;
using System.Runtime.ExceptionServices;

namespace BlissBenchMark;

/// <summary>Measures real entity read-only view access.</summary>
[MemoryDiagnoser]
public class EntityReadOnlyViewBenchmark
{
    private const int ROOT_ID = 1;
    private const int ROOT_ZONE = 1;
    private const int OWNER_COUNT = 64;
    private const int READS_PER_OWNER = 1024;
    private const int READ_OPERATIONS = OWNER_COUNT * READS_PER_OWNER;
    private const int FIRST_BATCH_SIZE = 256;
    private const long FIRST_OWNER_ID = 1000;
    private const long FIRST_FRESH_OWNER_ID = 10000;
    private const long FIRST_MEMBER_ID = 20000;
    private const long FIRST_CACHED_OWNER_ID = 30000;
    private const long FIRST_CACHED_MEMBER_ID = 40000;
    internal readonly EntityRegistrationBenchmark registration = new();
    private readonly OwnerState[] emptyOwners = new OwnerState[OWNER_COUNT];
    private readonly OwnerState[] cachedOwners = new OwnerState[OWNER_COUNT];
    private readonly object?[] emptyResults = new object?[READ_OPERATIONS];
    private readonly object?[] cachedResults = new object?[READ_OPERATIONS];
    private readonly object?[] firstResults = new object?[FIRST_BATCH_SIZE];
    internal readonly OwnerState[] firstOwners = new OwnerState[FIRST_BATCH_SIZE];
    internal Action<Root>? afterRootCreated = null;
    internal Action? afterEntitySystemManagerDispose = null;
    private ILogger? previousLogger;
    private Root root = null!;
    private bool ownsFixture;

    /// <summary>The entity relation whose view is measured.</summary>
    [Params(ERelation.Children, ERelation.Components)]
    public ERelation Relation { get; set; }

    /// <summary>Creates registered production entities outside the measured operation.</summary>
    /// <exception cref="InvalidOperationException">Another entity registry is already installed.</exception>
    /// <exception cref="Exception">Fixture initialization failed.</exception>
    /// <exception cref="AggregateException">Initialization and rollback both failed.</exception>
    [GlobalSetup]
    public void Initialize()
    {
        if (TypeManager.Instance != null || EntitySystemManager.Instance != null)
        {
            throw new InvalidOperationException("The benchmark requires an isolated entity registry.");
        }

        this.previousLogger = Log.Logger;
        this.ownsFixture = true;
        try
        {
            this.registration.InitializeEntitySystems();
            this.root = BenchmarkRootAccess.createRoot(
                ROOT_ID, ROOT_ZONE, ELogicSceneType.Main, nameof(EntityReadOnlyViewBenchmark));
            this.afterRootCreated?.Invoke(this.root);
            for (int index = 0; index < this.emptyOwners.Length; index++)
            {
                this.emptyOwners[index] = new OwnerState(
                    this.root.Scene.AddChildWithId<BenchmarkOwner>(FIRST_OWNER_ID + index));
                OwnerState cached = this.createState(FIRST_CACHED_OWNER_ID + index, FIRST_CACHED_MEMBER_ID + index);
                cached.Expected = this.readView(cached.Owner);
                this.cachedOwners[index] = cached;
            }
        }
        // exception-rule: R2 — Roll back initialization without hiding the original failure.
        catch (Exception failure)
        {
            try
            {
                this.Cleanup();
            }
            // exception-rule: R2 — Report both initialization and rollback failures.
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Benchmark initialization and rollback failed.", failure, cleanupFailure);
            }
            throw;
        }
    }

    /// <summary>Reads the empty view repeatedly from independent owners.</summary>
    [Benchmark(OperationsPerInvoke = READ_OPERATIONS)]
    public void ReadEmpty()
    {
        for (int index = 0; index < this.emptyOwners.Length; index++)
        {
            OwnerState state = this.emptyOwners[index];
            for (int read = 0; read < READS_PER_OWNER; read++)
            {
                this.emptyResults[index * READS_PER_OWNER + read] = this.readView(state.Owner);
            }
        }
    }

    /// <summary>Verifies that every owner returned the shared empty view.</summary>
    /// <exception cref="InvalidOperationException">The observed views are missing or inconsistent.</exception>
    public void VerifyEmpty()
    {
        if (this.emptyResults[0] is not IReadOnlyDictionary<long, Entity> first || first.Count != 0)
        {
            throw new InvalidOperationException("The empty view batch did not produce an empty view.");
        }

        for (int index = 0; index < this.emptyOwners.Length; index++)
        {
            if (!ReferenceEquals(first, this.readView(this.emptyOwners[index].Owner)))
            {
                throw new InvalidOperationException("The owners did not share an empty view.");
            }

            for (int read = 0; read < READS_PER_OWNER; read++)
            {
                if (!ReferenceEquals(first, this.emptyResults[index * READS_PER_OWNER + read]))
                {
                    throw new InvalidOperationException("The empty view batch did not perform every read.");
                }
            }
        }
    }

    /// <summary>Verifies the empty batch and releases the fixture.</summary>
    /// <exception cref="InvalidOperationException">The empty batch fails validation.</exception>
    /// <exception cref="Exception">A fixture resource could not be released.</exception>
    /// <exception cref="AggregateException">Validation and cleanup, or multiple cleanup steps, failed.</exception>
    [GlobalCleanup(Target = nameof(ReadEmpty))]
    public void CleanupEmpty()
    {
        this.verifyAndCleanup(this.VerifyEmpty);
    }

    /// <summary>Creates fresh nonempty relations without reading their read-only views.</summary>
    [IterationSetup(Target = nameof(ReadFirst))]
    public void SetupFirst()
    {
        for (int index = 0; index < this.firstOwners.Length; index++)
        {
            this.firstOwners[index]?.Owner.Dispose();
            this.firstOwners[index] = this.createState(FIRST_FRESH_OWNER_ID + index, FIRST_MEMBER_ID + index);
            this.firstResults[index] = null;
        }
    }

    /// <summary>Reads each newly prepared nonempty view once.</summary>
    [Benchmark(OperationsPerInvoke = FIRST_BATCH_SIZE)]
    public void ReadFirst()
    {
        for (int index = 0; index < this.firstOwners.Length; index++)
        {
            OwnerState state = this.firstOwners[index];
            this.firstResults[index] = this.readView(state.Owner);
        }
    }

    /// <summary>Verifies each first view has the expected member and is cached.</summary>
    /// <exception cref="InvalidOperationException">The observed views are missing or inconsistent.</exception>
    [IterationCleanup(Target = nameof(ReadFirst))]
    public void VerifyFirst()
    {
        for (int index = 0; index < this.firstOwners.Length; index++)
        {
            OwnerState state = this.firstOwners[index];
            long key = this.Relation == ERelation.Children
                ? state.Member!.Id : typeof(BenchmarkMember).TypeHandle.Value.ToInt64();
            if (this.firstResults[index] is not IReadOnlyDictionary<long, Entity> observed ||
                observed.Count != 1 || !observed.TryGetValue(key, out Entity? member) ||
                !ReferenceEquals(member, state.Member) ||
                !ReferenceEquals(observed, this.readView(state.Owner)))
            {
                throw new InvalidOperationException("The first view batch did not read every prepared relation.");
            }
        }
    }

    /// <summary>Reads prewarmed views repeatedly from independent owners.</summary>
    [Benchmark(OperationsPerInvoke = READ_OPERATIONS)]
    public void ReadCached()
    {
        for (int index = 0; index < this.cachedOwners.Length; index++)
        {
            OwnerState state = this.cachedOwners[index];
            for (int read = 0; read < READS_PER_OWNER; read++)
            {
                this.cachedResults[index * READS_PER_OWNER + read] = this.readView(state.Owner);
            }
        }
    }

    /// <summary>Verifies each prewarmed view was read and still holds its expected member.</summary>
    /// <exception cref="InvalidOperationException">The observed views are missing or inconsistent.</exception>
    public void VerifyCached()
    {
        for (int index = 0; index < this.cachedOwners.Length; index++)
        {
            OwnerState state = this.cachedOwners[index];
            long key = this.Relation == ERelation.Children
                ? state.Member!.Id : typeof(BenchmarkMember).TypeHandle.Value.ToInt64();
            if (state.Expected == null || state.Expected.Count != 1 ||
                !state.Expected.TryGetValue(key, out Entity? member) ||
                !ReferenceEquals(member, state.Member))
            {
                throw new InvalidOperationException("The cached view does not contain its prepared member.");
            }

            for (int read = 0; read < READS_PER_OWNER; read++)
            {
                if (!ReferenceEquals(state.Expected, this.cachedResults[index * READS_PER_OWNER + read]))
                {
                    throw new InvalidOperationException("The cached view batch did not perform every read.");
                }
            }
        }
    }

    /// <summary>Verifies the cached batch and releases the fixture.</summary>
    /// <exception cref="InvalidOperationException">The cached batch fails validation.</exception>
    /// <exception cref="Exception">A fixture resource could not be released.</exception>
    /// <exception cref="AggregateException">Validation and cleanup, or multiple cleanup steps, failed.</exception>
    [GlobalCleanup(Target = nameof(ReadCached))]
    public void CleanupCached()
    {
        this.verifyAndCleanup(this.VerifyCached);
    }

    private void verifyAndCleanup(Action verify)
    {
        try
        {
            verify();
        }
        // exception-rule: R2 — Preserve validation failure when cleanup also fails.
        catch (Exception failure)
        {
            try
            {
                this.Cleanup();
            }
            // exception-rule: R2 — Report both validation and cleanup failures.
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Benchmark validation and cleanup failed.", failure, cleanupFailure);
            }
            throw;
        }
        this.Cleanup();
    }

    /// <summary>Releases the root and restores the previous global state.</summary>
    /// <exception cref="Exception">A fixture resource could not be released.</exception>
    /// <exception cref="AggregateException">Multiple fixture resources could not be released.</exception>
    [GlobalCleanup(Target = nameof(ReadFirst))]
    public void Cleanup()
    {
        if (!this.ownsFixture) return;
        this.ownsFixture = false;
        List<Exception> failures = new();
        if (this.root != null) captureCleanup(this.root.Dispose, failures);
        if (this.registration.createdEntitySystemManager is { } entitySystemManager)
        {
            captureCleanup(() =>
            {
                entitySystemManager.Dispose();
                this.afterEntitySystemManagerDispose?.Invoke();
            }, failures);
        }
        if (this.registration.createdTypeManager is { } typeManager)
        {
            captureCleanup(typeManager.Dispose, failures);
        }
        captureCleanup(() => Log.Logger = this.previousLogger!, failures);

        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Benchmark cleanup failed.", failures);
    }

    private static void captureCleanup(Action cleanup, List<Exception> failures)
    {
        try
        {
            cleanup();
        }
        // exception-rule: R2 — Continue releasing the fixture and report every failure.
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private IReadOnlyDictionary<long, Entity> readView(Entity owner)
    {
        return this.Relation == ERelation.Children ? owner.ReadOnlyChildren : owner.ReadOnlyComponents;
    }

    private OwnerState createState(long ownerId, long memberId)
    {
        Entity owner = this.root.Scene.AddChildWithId<BenchmarkOwner>(ownerId);
        Entity member = new BenchmarkMember { Id = memberId };
        if (this.Relation == ERelation.Children)
        {
            owner.AddChild(member);
        }
        else
        {
            member.Id = owner.Id;
            owner.AddComponent(member);
        }

        return new OwnerState(owner) { Member = member };
    }

    /// <summary>The measured relation.</summary>
    public enum ERelation
    {
        /// <summary>Child entities.</summary>
        Children,
        /// <summary>Owned components.</summary>
        Components,
    }

    /// <summary>An ordinary entity used as a benchmark owner.</summary>
    public sealed class BenchmarkOwner : Entity
    {
    }

    /// <summary>An ordinary child or component used by the measured owners.</summary>
    public sealed class BenchmarkMember : Entity
    {
    }

    internal sealed class OwnerState
    {
        /// <summary>Creates the state for a prepared owner.</summary>
        /// <param name="owner">The entity whose relation is measured.</param>
        public OwnerState(Entity owner)
        {
            this.Owner = owner;
        }

        /// <summary>The entity owning the measured relation.</summary>
        public Entity Owner { get; }
        /// <summary>The prepared child or component, if any.</summary>
        public Entity? Member { get; set; }
        /// <summary>The expected cached read-only view, if prepared.</summary>
        public IReadOnlyDictionary<long, Entity>? Expected { get; set; }
    }
}

/// <summary>Measures real removal and remount of entity relations.</summary>
[MemoryDiagnoser]
public class EntityReadOnlyViewLifecycleBenchmark
{
    private const int BATCH_SIZE = 256;
    private const long NEXT_MEMBER_ID_OFFSET = 100000;
    private readonly EntityReadOnlyViewBenchmark fixture = new();
    private readonly LifecycleState[] states = new LifecycleState[BATCH_SIZE];

    /// <summary>The relation whose storage is released and rebuilt.</summary>
    [Params(EntityReadOnlyViewBenchmark.ERelation.Children, EntityReadOnlyViewBenchmark.ERelation.Components)]
    public EntityReadOnlyViewBenchmark.ERelation Relation { get; set; }

    /// <summary>Whether the old read-only view is retained before removal.</summary>
    [Params(false, true)]
    public bool ExposeView { get; set; }

    /// <summary>Initializes the registered production entity fixture.</summary>
    /// <exception cref="InvalidOperationException">Another entity registry is already installed.</exception>
    /// <exception cref="Exception">Fixture initialization failed.</exception>
    /// <exception cref="AggregateException">Initialization and rollback both failed.</exception>
    [GlobalSetup]
    public void Initialize()
    {
        this.fixture.Relation = this.Relation;
        this.fixture.Initialize();
    }

    /// <summary>Prepares independent owners and clears the dictionary pool outside timing.</summary>
    [IterationSetup(Target = nameof(ReleaseAndRemount))]
    public void Setup()
    {
        this.fixture.SetupFirst();
        for (int index = 0; index < this.states.Length; index++)
        {
            EntityReadOnlyViewBenchmark.OwnerState prepared = this.fixture.firstOwners[index];
            Entity owner = prepared.Owner;
            SortedDictionary<long, Entity> storage = this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children
                ? owner.Children : owner.Components;
            IReadOnlyDictionary<long, Entity>? view = this.ExposeView
                ? this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children
                    ? owner.ReadOnlyChildren : owner.ReadOnlyComponents
                : null;
            Entity next = new EntityReadOnlyViewBenchmark.BenchmarkMember
            {
                Id = this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children
                    ? prepared.Member!.Id + NEXT_MEMBER_ID_OFFSET : owner.Id,
            };
            this.states[index] = new LifecycleState(owner, prepared.Member!.Id, next, storage, view);
        }

        ObjectPool.Instance.Clear(typeof(SortedDictionary<long, Entity>));
    }

    /// <summary>Removes all last members, then remounts all prepared replacements.</summary>
    [Benchmark(OperationsPerInvoke = BATCH_SIZE)]
    public void ReleaseAndRemount()
    {
        foreach (LifecycleState state in this.states)
        {
            if (this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children)
            {
                state.Owner.RemoveChild(state.OldMemberId);
            }
            else
            {
                state.Owner.RemoveComponent<EntityReadOnlyViewBenchmark.BenchmarkMember>();
            }
        }

        foreach (LifecycleState state in this.states)
        {
            if (this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children)
            {
                state.Owner.AddChild(state.Next);
            }
            else
            {
                state.Owner.AddComponent(state.Next);
            }
        }
    }

    /// <summary>Checks remounted members, retained views, and actual storage identities.</summary>
    /// <exception cref="InvalidOperationException">The measured work or storage lifecycle is inconsistent.</exception>
    [IterationCleanup(Target = nameof(ReleaseAndRemount))]
    public void Verify()
    {
        HashSet<SortedDictionary<long, Entity>> oldStorage = new();
        foreach (LifecycleState state in this.states)
        {
            oldStorage.Add(state.Storage);
        }

        int reused = 0;
        foreach (LifecycleState state in this.states)
        {
            SortedDictionary<long, Entity> current = this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children
                ? state.Owner.Children : state.Owner.Components;
            long key = this.Relation == EntityReadOnlyViewBenchmark.ERelation.Children
                ? state.Next.Id : typeof(EntityReadOnlyViewBenchmark.BenchmarkMember).TypeHandle.Value.ToInt64();
            if (current.Count != 1 || !current.TryGetValue(key, out Entity? member) ||
                !ReferenceEquals(member, state.Next))
            {
                throw new InvalidOperationException("The measured removal and remount did not complete.");
            }

            if (oldStorage.Contains(current))
            {
                reused++;
            }

            if (this.ExposeView)
            {
                if (state.View == null || state.View.Count != 0)
                {
                    throw new InvalidOperationException("An exposed old view did not stay empty.");
                }

                state.Storage.Add(key, state.Next);
                try
                {
                    if (!state.View.TryGetValue(key, out Entity? observed) || !ReferenceEquals(observed, state.Next))
                    {
                        throw new InvalidOperationException("An exposed view did not follow its old dictionary.");
                    }
                }
                finally
                {
                    state.Storage.Remove(key);
                }

                if (state.View.Count != 0)
                {
                    throw new InvalidOperationException("An exposed old view did not return to empty.");
                }
            }
        }

        if (this.ExposeView ? reused != 0 : reused == 0)
        {
            throw new InvalidOperationException("The expected old dictionary reuse was not observed.");
        }
    }

    /// <summary>Releases the fixture and restores global state.</summary>
    /// <exception cref="Exception">A fixture resource could not be released.</exception>
    /// <exception cref="AggregateException">Multiple fixture resources could not be released.</exception>
    [GlobalCleanup]
    public void Cleanup() => this.fixture.Cleanup();

    private sealed record LifecycleState(
        Entity Owner,
        long OldMemberId,
        Entity Next,
        SortedDictionary<long, Entity> Storage,
        IReadOnlyDictionary<long, Entity>? View);
}
