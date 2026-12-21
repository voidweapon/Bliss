using System.Diagnostics;
using System.Reflection;
using BlissBenchMark;
using Bliss;
using Bliss.Core;
using Bliss.Pool;
using NUnit.Framework;

namespace BlissBenchMark.Tests;

/// <summary>Verifies that the read-only view benchmarks execute their prepared work.</summary>
[NonParallelizable]
public class EntityReadOnlyViewBenchmarkTests
{
    private const string CHILD_PROCESS_ENVIRONMENT = "BLISS_ISSUE129_TEST_CHILD";
    private const string CHILD_PROCESS_ENABLED = "1";
    private const int CHILD_PROCESS_TIMEOUT_MILLISECONDS = 60000;
    private const int ENABLE_INFO_LOG_LEVEL = 1;
    private const long THROWING_CHILD_ID = 900000;
    private const string OBJECT_POOL_INSTANCE_FIELD = "instance";
    private const string VSTEST_ENGLISH_LOCALE_ID = "1033";
    private static readonly FieldInfo objectPoolInstanceField =
        typeof(ObjectPool).GetField(OBJECT_POOL_INSTANCE_FIELD, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ObjectPool singleton field was not found.");

    /// <summary>A child benchmark test cannot replace the caller's registry or clear its pool.</summary>
    [Test]
    public void ChildProcessPreservesParentGlobals()
    {
        if (this.runIsolated()) return;
        this.assertParentGlobals(() =>
            this.runChild(nameof(LifecycleRequiresRemovalAndRemount), "Children", "False"));
    }

    private void assertParentGlobals(Action runChild)
    {
        using var poolScope = new TemporaryObjectPoolScope();
        EntityRegistrationBenchmark existing = new();
        existing.InitializeEntitySystems();
        try
        {
            TypeManager original = TypeManager.Instance;
            ObjectPool.Instance.Clear(typeof(SortedDictionary<long, Entity>));
            ObjectPool.Instance.Recycle(new SortedDictionary<long, Entity>());
            SortedDictionary<long, Entity> marker = new();
            ObjectPool.Instance.Recycle(marker);
            runChild();
            Assert.That(TypeManager.Instance, Is.SameAs(original));
            Assert.That(ObjectPool.Instance.Fetch<SortedDictionary<long, Entity>>(), Is.SameAs(marker));
        }
        finally
        {
            existing.DisposeEntitySystems();
        }
    }

    /// <summary>The direct parent-globals probe preserves an existing pool and its contents.</summary>
    [Test]
    public void ExistingPoolSurvivesDirectParentGlobalsProbe()
    {
        if (this.runIsolated()) return;
        object? previousPool = objectPoolInstanceField.GetValue(null);
        string? previousChildFlag = Environment.GetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT);
        ObjectPool original = new();
        SortedDictionary<long, Entity> first = new();
        SortedDictionary<long, Entity> second = new();
        try
        {
            objectPoolInstanceField.SetValue(null, original);
            seedPoolMarkers(original, first, second);
            Environment.SetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT, CHILD_PROCESS_ENABLED);

            this.ChildProcessPreservesParentGlobals();

            Assert.That(objectPoolInstanceField.GetValue(null), Is.SameAs(original));
            assertPoolMarkers(original, first, second);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT, previousChildFlag);
            objectPoolInstanceField.SetValue(null, previousPool);
        }
    }

    /// <summary>The direct parent-globals probe preserves an uninitialized pool.</summary>
    [Test]
    public void UninitializedPoolSurvivesDirectParentGlobalsProbe()
    {
        if (this.runIsolated()) return;
        object? previousPool = objectPoolInstanceField.GetValue(null);
        string? previousChildFlag = Environment.GetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT);
        try
        {
            objectPoolInstanceField.SetValue(null, null);
            Environment.SetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT, CHILD_PROCESS_ENABLED);

            this.ChildProcessPreservesParentGlobals();

            Assert.That(objectPoolInstanceField.GetValue(null), Is.Null);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT, previousChildFlag);
            objectPoolInstanceField.SetValue(null, previousPool);
        }
    }

    /// <summary>A child failure preserves an existing pool and propagates the failure.</summary>
    [Test]
    public void ChildFailureRestoresExistingPool()
    {
        if (this.runIsolated()) return;
        object? previousPool = objectPoolInstanceField.GetValue(null);
        ObjectPool original = new();
        SortedDictionary<long, Entity> first = new();
        SortedDictionary<long, Entity> second = new();
        InvalidOperationException expected = new("Child process failed.");
        try
        {
            objectPoolInstanceField.SetValue(null, original);
            seedPoolMarkers(original, first, second);

            InvalidOperationException actual =
                Assert.Throws<InvalidOperationException>(() => this.assertParentGlobals(() => throw expected))!;

            Assert.That(actual, Is.SameAs(expected));
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(objectPoolInstanceField.GetValue(null), Is.SameAs(original));
            assertPoolMarkers(original, first, second);
        }
        finally
        {
            objectPoolInstanceField.SetValue(null, previousPool);
        }
    }

    /// <summary>A child failure preserves an uninitialized pool and propagates the failure.</summary>
    [Test]
    public void ChildFailureRestoresUninitializedPool()
    {
        if (this.runIsolated()) return;
        object? previousPool = objectPoolInstanceField.GetValue(null);
        InvalidOperationException expected = new("Child process failed.");
        try
        {
            objectPoolInstanceField.SetValue(null, null);

            InvalidOperationException actual =
                Assert.Throws<InvalidOperationException>(() => this.assertParentGlobals(() => throw expected))!;

            Assert.That(actual, Is.SameAs(expected));
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(objectPoolInstanceField.GetValue(null), Is.Null);
        }
        finally
        {
            objectPoolInstanceField.SetValue(null, previousPool);
        }
    }

    private static void seedPoolMarkers(
        ObjectPool pool, SortedDictionary<long, Entity> first, SortedDictionary<long, Entity> second)
    {
        // Keep both markers observable despite the pool's fast slot.
        pool.Recycle(new SortedDictionary<long, Entity>());
        pool.Recycle(first);
        pool.Recycle(second);
    }

    private static void assertPoolMarkers(
        ObjectPool pool, SortedDictionary<long, Entity> first, SortedDictionary<long, Entity> second)
    {
        SortedDictionary<long, Entity>[] retrieved =
        {
            pool.Fetch<SortedDictionary<long, Entity>>(),
            pool.Fetch<SortedDictionary<long, Entity>>(),
            pool.Fetch<SortedDictionary<long, Entity>>(),
        };
        Assert.That(retrieved.Any(item => ReferenceEquals(item, first)), Is.True, "The first pool marker was lost.");
        Assert.That(retrieved.Any(item => ReferenceEquals(item, second)), Is.True, "The second pool marker was lost.");
    }

    /// <summary>A Root setup failure releases the registries installed by either benchmark.</summary>
    /// <param name="lifecycle">Whether to initialize the lifecycle benchmark.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void FailedRootSetupReleasesRegistries(bool lifecycle)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        int previousLevel = Log.LogLevel;
        ILogger failingLogger = new ThrowOnInfoLogger();
        Log.Logger = failingLogger;
        Log.LogLevel = ENABLE_INFO_LOG_LEVEL;
        try
        {
            if (lifecycle)
            {
                EntityReadOnlyViewLifecycleBenchmark benchmark = new();
                Assert.Throws<InvalidOperationException>(benchmark.Initialize);
            }
            else
            {
                EntityReadOnlyViewBenchmark benchmark = new();
                Assert.Throws<InvalidOperationException>(benchmark.Initialize);
            }

            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(failingLogger));
            Log.Logger = previousLogger;
            EntityReadOnlyViewBenchmark retry = new();
            retry.Initialize();
            retry.Cleanup();
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLevel;
        }
    }

    /// <summary>The fixture rejects an occupied registry without replacing it.</summary>
    [Test]
    public void ExistingRegistryIsNotReplaced()
    {
        if (this.runIsolated()) return;
        EntityRegistrationBenchmark existing = new();
        existing.InitializeEntitySystems();
        TypeManager original = TypeManager.Instance;
        try
        {
            EntityReadOnlyViewBenchmark benchmark = new();
            Assert.Throws<InvalidOperationException>(() =>
            {
                benchmark.Initialize();
                benchmark.Cleanup();
            });
            Assert.That(TypeManager.Instance, Is.SameAs(original));
        }
        finally
        {
            existing.DisposeEntitySystems();
        }
    }

    /// <summary>A rejected or already cleaned fixture cannot release another fixture's state.</summary>
    /// <param name="rejected">Whether initialization is rejected rather than previously cleaned up.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void CleanupPreservesOtherFixture(bool rejected)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        if (!rejected)
        {
            benchmark.Initialize();
            benchmark.Cleanup();
        }
        EntityRegistrationBenchmark existing = new();
        existing.InitializeEntitySystems();
        TypeManager typeManager = TypeManager.Instance;
        EntitySystemManager entitySystemManager = EntitySystemManager.Instance;
        ILogger logger = new ThrowOnInfoLogger();
        Log.Logger = logger;
        try
        {
            if (rejected) Assert.Throws<InvalidOperationException>(benchmark.Initialize);
            Assert.DoesNotThrow(benchmark.Cleanup);
            Assert.That(TypeManager.Instance, Is.SameAs(typeManager));
            Assert.That(EntitySystemManager.Instance, Is.SameAs(entitySystemManager));
            Assert.That(Log.Logger, Is.SameAs(logger));
        }
        finally
        {
            existing.DisposeEntitySystems();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A Root disposal failure does not prevent registry and logger restoration.</summary>
    [Test]
    public void CleanupContinuesAfterRootDisposalFails()
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        InvalidOperationException failure = new("Root child cleanup failed.");
        benchmark.afterRootCreated = root => root.Scene.AddChild(new ThrowingEntity(failure) { Id = THROWING_CHILD_ID });
        benchmark.Initialize();
        Log.Logger = new ThrowOnInfoLogger();
        try
        {
            Assert.That(Assert.Throws<InvalidOperationException>(benchmark.Cleanup), Is.SameAs(failure));
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Initialization and rollback failures remain observable while global state is restored.</summary>
    [Test]
    public void InitializationAndRollbackFailuresAreBothReported()
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        InvalidOperationException setupFailure = new("Benchmark setup failed.");
        InvalidOperationException cleanupFailure = new("Root child cleanup failed.");
        benchmark.afterRootCreated = root =>
        {
            root.Scene.AddChild(new ThrowingEntity(cleanupFailure) { Id = THROWING_CHILD_ID });
            Log.Logger = new ThrowOnInfoLogger();
            throw setupFailure;
        };
        try
        {
            AggregateException failure = Assert.Throws<AggregateException>(benchmark.Initialize)!;
            Assert.That(failure.Flatten().InnerExceptions, Does.Contain(setupFailure));
            Assert.That(failure.Flatten().InnerExceptions, Does.Contain(cleanupFailure));
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A successful rollback preserves the original initialization exception and stack.</summary>
    [Test]
    public void InitializationFailureSurvivesSuccessfulRollback()
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        InvalidOperationException setupFailure = new("Benchmark setup failed.");
        benchmark.afterRootCreated = _ => throw setupFailure;
        try
        {
            InvalidOperationException actual = Assert.Throws<InvalidOperationException>(benchmark.Initialize)!;
            Assert.That(actual, Is.SameAs(setupFailure));
            Assert.That(actual.StackTrace, Does.Contain(nameof(InitializationFailureSurvivesSuccessfulRollback)));
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Rollback releases managers that fail before singleton registration.</summary>
    /// <param name="entitySystem">Whether the entity-system manager is the failing manager.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void RollbackDisposesManagersCreatedBeforeRegistration(bool entitySystem)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        InvalidOperationException setupFailure = new("Manager registration failed.");
        benchmark.registration.beforeRegister = manager =>
        {
            if ((manager is EntitySystemManager) == entitySystem) throw setupFailure;
        };
        try
        {
            Assert.That(Assert.Throws<InvalidOperationException>(benchmark.Initialize), Is.SameAs(setupFailure));
            Assert.That(benchmark.registration.createdTypeManager!.IsDisposed(), Is.True);
            if (entitySystem) Assert.That(benchmark.registration.createdEntitySystemManager!.IsDisposed(), Is.True);
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            benchmark.registration.createdEntitySystemManager?.Dispose();
            benchmark.registration.createdTypeManager?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Manager cleanup failure does not prevent subsequent cleanup or hide Root failure.</summary>
    /// <param name="failRoot">Whether Root cleanup also fails.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void CleanupContinuesAfterEntitySystemManagerFails(bool failRoot)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        InvalidOperationException cleanupFailure = new("Entity system cleanup failed.");
        benchmark.afterEntitySystemManagerDispose = () => throw cleanupFailure;
        InvalidOperationException rootFailure = new("Root child cleanup failed.");
        if (failRoot)
        {
            benchmark.afterRootCreated = root =>
                root.Scene.AddChild(new ThrowingEntity(rootFailure) { Id = THROWING_CHILD_ID });
        }
        benchmark.Initialize();
        Log.Logger = new ThrowOnInfoLogger();
        try
        {
            if (failRoot)
            {
                AggregateException failure = Assert.Throws<AggregateException>(benchmark.Cleanup)!;
                Assert.That(failure.Flatten().InnerExceptions, Does.Contain(rootFailure));
                Assert.That(failure.Flatten().InnerExceptions, Does.Contain(cleanupFailure));
            }
            else
            {
                Assert.That(Assert.Throws<InvalidOperationException>(benchmark.Cleanup), Is.SameAs(cleanupFailure));
            }
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Validation and Root cleanup failures are both preserved.</summary>
    /// <param name="cached">Whether to validate the cached-view benchmark.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void ValidationAndCleanupFailuresAreBothReported(bool cached)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new();
        InvalidOperationException cleanupFailure = new("Root child cleanup failed.");
        benchmark.afterRootCreated = root =>
            root.Scene.AddChild(new ThrowingEntity(cleanupFailure) { Id = THROWING_CHILD_ID });
        benchmark.Initialize();
        try
        {
            TestDelegate cleanup = cached ? benchmark.CleanupCached : benchmark.CleanupEmpty;
            AggregateException failure = Assert.Throws<AggregateException>(cleanup)!;
            Assert.That(failure.Flatten().InnerExceptions, Does.Contain(cleanupFailure));
            Assert.That(failure.Flatten().InnerExceptions.Any(exception =>
                exception is InvalidOperationException && !ReferenceEquals(exception, cleanupFailure)), Is.True);
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            EntitySystemManager.Instance?.Dispose();
            TypeManager.Instance?.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Empty-view validation detects a skipped read and accepts the measured batch.</summary>
    /// <param name="relation">The relation whose empty view is measured.</param>
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components)]
    public void EmptyViewsRequireTheMeasuredRead(EntityReadOnlyViewBenchmark.ERelation relation)
    {
        if (this.runIsolated()) return;
        EntityReadOnlyViewBenchmark benchmark = new() { Relation = relation };
        benchmark.Initialize();
        try
        {
            Assert.Throws<InvalidOperationException>(benchmark.VerifyEmpty);
            benchmark.ReadEmpty();
            Assert.DoesNotThrow(benchmark.VerifyEmpty);
        }
        finally
        {
            benchmark.Cleanup();
        }
    }

    /// <summary>Empty cleanup verifies the measured read and always releases the fixture.</summary>
    /// <param name="relation">The relation whose empty view is measured.</param>
    /// <param name="read">Whether the measured batch is executed before cleanup.</param>
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children, false)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children, true)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components, false)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components, true)]
    public void EmptyCleanupVerifiesAndReleases(EntityReadOnlyViewBenchmark.ERelation relation, bool read)
    {
        this.assertReadCleanup(relation, cached: false, read);
    }

    /// <summary>Cached cleanup verifies the measured read and always releases the fixture.</summary>
    /// <param name="relation">The relation whose cached view is measured.</param>
    /// <param name="read">Whether the measured batch is executed before cleanup.</param>
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children, false)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children, true)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components, false)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components, true)]
    public void CachedCleanupVerifiesAndReleases(EntityReadOnlyViewBenchmark.ERelation relation, bool read)
    {
        this.assertReadCleanup(relation, cached: true, read);
    }

    private void assertReadCleanup(EntityReadOnlyViewBenchmark.ERelation relation, bool cached, bool read)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        EntityReadOnlyViewBenchmark benchmark = new() { Relation = relation };
        benchmark.Initialize();
        try
        {
            TestDelegate cleanup = cached ? benchmark.CleanupCached : benchmark.CleanupEmpty;
            if (read)
            {
                if (cached) benchmark.ReadCached();
                else benchmark.ReadEmpty();
                Assert.DoesNotThrow(cleanup);
            }
            else
            {
                Assert.Throws<InvalidOperationException>(cleanup);
            }

            Assert.That(TypeManager.Instance, Is.Null);
            Assert.That(EntitySystemManager.Instance, Is.Null);
            Assert.That(Log.Logger, Is.SameAs(previousLogger));
        }
        finally
        {
            if (TypeManager.Instance != null) benchmark.Cleanup();
        }
    }

    /// <summary>First-view validation requires a fresh read of every prepared relation.</summary>
    /// <param name="relation">The relation whose first view is measured.</param>
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components)]
    public void FirstViewsRequireTheMeasuredRead(EntityReadOnlyViewBenchmark.ERelation relation)
    {
        if (this.runIsolated()) return;
        EntityReadOnlyViewBenchmark benchmark = new() { Relation = relation };
        benchmark.Initialize();
        try
        {
            benchmark.SetupFirst();
            Assert.Throws<InvalidOperationException>(benchmark.VerifyFirst);
            benchmark.ReadFirst();
            Assert.DoesNotThrow(benchmark.VerifyFirst);
            benchmark.SetupFirst();
            Assert.Throws<InvalidOperationException>(benchmark.VerifyFirst);
            benchmark.ReadFirst();
            Assert.DoesNotThrow(benchmark.VerifyFirst);
        }
        finally
        {
            benchmark.Cleanup();
        }
    }

    /// <summary>Cached-view validation detects a skipped batch and checks prewarmed identities.</summary>
    /// <param name="relation">The relation whose cached view is measured.</param>
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components)]
    public void CachedViewsRequireTheMeasuredRead(EntityReadOnlyViewBenchmark.ERelation relation)
    {
        if (this.runIsolated()) return;
        EntityReadOnlyViewBenchmark benchmark = new() { Relation = relation };
        benchmark.Initialize();
        try
        {
            Assert.Throws<InvalidOperationException>(benchmark.VerifyCached);
            benchmark.ReadCached();
            Assert.DoesNotThrow(benchmark.VerifyCached);
        }
        finally
        {
            benchmark.Cleanup();
        }
    }

    /// <summary>Lifecycle verification rejects skipped work and checks actual storage reuse.</summary>
    /// <param name="relation">The relation whose storage lifecycle is measured.</param>
    /// <param name="exposed">Whether the old read-only view is retained.</param>
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children, false)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Children, true)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components, false)]
    [TestCase(EntityReadOnlyViewBenchmark.ERelation.Components, true)]
    public void LifecycleRequiresRemovalAndRemount(EntityReadOnlyViewBenchmark.ERelation relation, bool exposed)
    {
        if (this.runIsolated()) return;
        EntityReadOnlyViewLifecycleBenchmark benchmark = new() { Relation = relation, ExposeView = exposed };
        benchmark.Initialize();
        try
        {
            benchmark.Setup();
            Assert.Throws<InvalidOperationException>(benchmark.Verify);
            benchmark.ReleaseAndRemount();
            Assert.DoesNotThrow(benchmark.Verify);
            benchmark.Setup();
            Assert.Throws<InvalidOperationException>(benchmark.Verify);
            benchmark.ReleaseAndRemount();
            Assert.DoesNotThrow(benchmark.Verify);
        }
        finally
        {
            benchmark.Cleanup();
        }
    }

    private bool runIsolated()
    {
        if (Environment.GetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT) == CHILD_PROCESS_ENABLED) return false;
        TestContext.TestAdapter test = TestContext.CurrentContext.Test;
        string[] arguments = Array.ConvertAll(test.Arguments,
            argument => argument?.ToString() ?? throw new InvalidOperationException("Test argument was null."));
        string methodName = test.MethodName ?? throw new InvalidOperationException("Test method name was unavailable.");
        this.runChild(methodName, arguments);
        return true;
    }

    private void runChild(string methodName, params string[] arguments)
    {
        string filter = $"FullyQualifiedName={typeof(EntityReadOnlyViewBenchmarkTests).FullName}.{methodName}";
        foreach (string argument in arguments)
        {
            filter += $"&Name~{argument}";
        }

        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("vstest");
        start.ArgumentList.Add(typeof(EntityReadOnlyViewBenchmarkTests).Assembly.Location);
        start.ArgumentList.Add($"--TestCaseFilter:{filter}");
        start.ArgumentList.Add("--logger:console;verbosity=normal");
        start.Environment[CHILD_PROCESS_ENVIRONMENT] = CHILD_PROCESS_ENABLED;
        start.Environment["VSLANG"] = VSTEST_ENGLISH_LOCALE_ID;
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Failed to start isolated test.");
        Task<string> output = child.StandardOutput.ReadToEndAsync();
        Task<string> error = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(CHILD_PROCESS_TIMEOUT_MILLISECONDS))
        {
            child.Kill(entireProcessTree: true);
            throw new TimeoutException($"Isolated benchmark test timed out: {filter}.");
        }

        string result = output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult();
        Assert.That(child.ExitCode, Is.Zero, result);
        Assert.That(result, Does.Contain("Total tests: 1"), result);
    }

    private sealed class TemporaryObjectPoolScope : IDisposable
    {
        private readonly object? previousPool = objectPoolInstanceField.GetValue(null);

        /// <summary>Installs a temporary pool without changing the saved pool.</summary>
        public TemporaryObjectPoolScope()
        {
            objectPoolInstanceField.SetValue(null, new ObjectPool());
        }

        /// <summary>Restores the saved singleton reference.</summary>
        public void Dispose()
        {
            objectPoolInstanceField.SetValue(null, this.previousPool);
        }
    }

    private sealed class ThrowingEntity : Entity
    {
        private readonly Exception failure;

        internal ThrowingEntity(Exception failure)
        {
            this.failure = failure;
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            base.Dispose();
            throw this.failure;
        }
    }

    private sealed class ThrowOnInfoLogger : ILogger
    {
        /// <summary>Ignores a trace message.</summary>
        /// <param name="message">The trace message.</param>
        public void Trace(string message) { }
        /// <summary>Ignores a warning message.</summary>
        /// <param name="message">The warning message.</param>
        public void Warning(string message) { }
        /// <summary>Throws to simulate a Root setup failure.</summary>
        /// <param name="message">The informational message.</param>
        /// <exception cref="InvalidOperationException">Always thrown by this probe.</exception>
        public void Info(string message) => throw new InvalidOperationException("Root scheduling failed.");
        /// <summary>Ignores a debug message.</summary>
        /// <param name="message">The debug message.</param>
        public void Debug(string message) { }
        /// <summary>Ignores an error message.</summary>
        /// <param name="message">The error message.</param>
        public void Error(string message) { }
        /// <summary>Ignores an exception.</summary>
        /// <param name="exception">The exception to ignore.</param>
        public void Error(Exception exception) { }
        /// <summary>Ignores an interpolated trace message.</summary>
        /// <param name="message">The trace message.</param>
        public void Trace(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <summary>Ignores an interpolated warning message.</summary>
        /// <param name="message">The warning message.</param>
        public void Warning(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <summary>Throws to simulate a Root setup failure.</summary>
        /// <param name="message">The interpolated informational message.</param>
        /// <exception cref="InvalidOperationException">Always thrown by this probe.</exception>
        public void Info(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) => throw new InvalidOperationException("Root scheduling failed.");
        /// <summary>Ignores an interpolated debug message.</summary>
        /// <param name="message">The debug message.</param>
        public void Debug(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        /// <summary>Ignores an interpolated error message.</summary>
        /// <param name="message">The error message.</param>
        public void Error(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
    }
}
