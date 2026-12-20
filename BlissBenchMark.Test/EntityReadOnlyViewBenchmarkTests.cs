using System.Diagnostics;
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
    private const int CHILD_PROCESS_TIMEOUT_MILLISECONDS = 60000;

    /// <summary>A child benchmark test cannot replace the caller's registry or clear its pool.</summary>
    [Test]
    public void ChildProcessPreservesParentGlobals()
    {
        if (this.runIsolated()) return;
        EntityRegistrationBenchmark existing = new();
        existing.InitializeEntitySystems();
        TypeManager original = TypeManager.Instance;
        ObjectPool.Instance.Clear(typeof(SortedDictionary<long, Entity>));
        ObjectPool.Instance.Recycle(new SortedDictionary<long, Entity>());
        SortedDictionary<long, Entity> marker = new();
        ObjectPool.Instance.Recycle(marker);
        try
        {
            this.runChild(nameof(LifecycleRequiresRemovalAndRemount), "Children", "False");
            Assert.That(TypeManager.Instance, Is.SameAs(original));
            Assert.That(ObjectPool.Instance.Fetch<SortedDictionary<long, Entity>>(), Is.SameAs(marker));
        }
        finally
        {
            existing.DisposeEntitySystems();
        }
    }

    /// <summary>A Root setup failure releases the registries installed by either benchmark.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void FailedRootSetupReleasesRegistries(bool lifecycle)
    {
        if (this.runIsolated()) return;
        ILogger previousLogger = Log.Logger;
        int previousLevel = Log.LogLevel;
        ILogger failingLogger = new ThrowOnInfoLogger();
        Log.Logger = failingLogger;
        Log.LogLevel = 1;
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

    /// <summary>Empty-view validation detects a skipped read and accepts the measured batch.</summary>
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

    /// <summary>First-view validation requires a fresh read of every prepared relation.</summary>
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
        if (Environment.GetEnvironmentVariable(CHILD_PROCESS_ENVIRONMENT) == "1") return false;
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
        start.Environment[CHILD_PROCESS_ENVIRONMENT] = "1";
        start.Environment["VSLANG"] = "1033";
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Failed to start isolated test.");
        Task<string> output = child.StandardOutput.ReadToEndAsync();
        Task<string> error = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(CHILD_PROCESS_TIMEOUT_MILLISECONDS))
        {
            child.Kill(entireProcessTree: true);
            throw new TimeoutException($"Isolated benchmark test timed out: {filter}");
        }

        string result = output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult();
        Assert.That(child.ExitCode, Is.Zero, result);
        Assert.That(result, Does.Contain("Total tests: 1"), result);
    }

    private sealed class ThrowOnInfoLogger : ILogger
    {
        public void Trace(string message) { }
        public void Warning(string message) { }
        public void Info(string message) => throw new InvalidOperationException("Root scheduling failed.");
        public void Debug(string message) { }
        public void Error(string message) { }
        public void Error(Exception exception) { }
        public void Trace(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        public void Warning(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        public void Info(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) => throw new InvalidOperationException("Root scheduling failed.");
        public void Debug(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
        public void Error(ref System.Runtime.CompilerServices.DefaultInterpolatedStringHandler message) { }
    }
}
