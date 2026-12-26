using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises fatal Root lifecycle admission, cleanup, and diagnostics.</summary>
public sealed partial class RootLifecycleTests
{
    // Closures capture only per-test observations; the static test hook is restored in each test finally block.
    /// <summary>Once fatal, direct and mailbox creation are rejected without consuming a Root id.</summary>
    [Test]
    public void FatalStoppingRejectsNewRootCreationBeforeRegistration()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        InvalidOperationException primary = new InvalidOperationException("fatal admission closure.");
        int reportedCount = 0;
        Exception? reportedFailure = null;
        rootManager.ConfigureFatalLifecycle(exception =>
        {
            reportedCount++;
            reportedFailure = exception;
        }, () => { });
        try
        {
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(FatalStoppingRejectsNewRootCreationBeforeRegistration),
                ERootSchedulingMode.MainThread, useInitializationGate: true));

            rootManager.ReportFatal(primary);
            rootManager.ReportFatal(new InvalidOperationException("later fatal report."));
            Assert.That(rootManager.FatalException, Is.SameAs(primary));
            Assert.That(reportedFailure, Is.SameAs(primary));
            Assert.That(reportedCount, Is.EqualTo(1));
            int generatedId = getGeneratedRootIdCounter(rootManager);

            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => rootManager.Create(
                ROOT_ZONE, ELogicSceneType.None, "rejected direct root", ERootSchedulingMode.MainThread, false).GetResult()),
                Is.Not.Null);
            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => rootManager.Create(
                SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "rejected explicit root",
                ERootSchedulingMode.MainThread, true).GetResult()), Is.Not.Null);
            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => rootManager.RequestCreate(
                ROOT_ZONE, ELogicSceneType.None, "rejected mailbox root", ERootSchedulingMode.MainThread, false).GetResult()),
                Is.Not.Null);
            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => rootManager.RequestRemove(
                FIRST_MANAGED_ROOT_ID).GetResult()), Is.Not.Null);

            Assert.That(getGeneratedRootIdCounter(rootManager), Is.EqualTo(generatedId));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Not.Null);

            pumpUntil(() => rootManager.FatalCleanupCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Gated initialization failures enter the same fatal lifecycle.</summary>
    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void InitializationFailureEntersFatalLifecycle(ERootSchedulingMode mode)
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        rootManager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        InvalidOperationException expected = new InvalidOperationException("initialization configuration failed.");

        async ETTask initialize(Root root)
        {
            await ETTask.CompletedTask;
            throw expected;
        }

        try
        {
            TestRootInit.CustomInitialization = initialize;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(InitializationFailureEntersFatalLifecycle), mode, true);

            pumpUntil(() => create.IsCompleted && rootManager.FatalCleanupCompleted,
                MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.That(Assert.Throws<InvalidOperationException>(() => create.GetResult()), Is.SameAs(expected));
            Assert.That(rootManager.IsStopping, Is.True);
            Assert.That(rootManager.FatalException, Is.SameAs(expected));
            Assert.That(reportedFailure, Is.SameAs(expected));
            Assert.That(cleanupCount, Is.EqualTo(1));
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            if (rootManager.IsStopping)
            {
                rootManagerEarlyUpdate(rootManager);
            }

            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>An unhandled update failure on a Dedicated owner enters the same fatal lifecycle.</summary>
    [Test]
    public void DedicatedUpdateFailureEntersFatalLifecycle()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        rootManager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        InvalidOperationException expected = new InvalidOperationException("unhandled dedicated update.");
        try
        {
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedUpdateFailureEntersFatalLifecycle), ERootSchedulingMode.DedicatedThread, true));
            Root root = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            probe.Failure = expected;

            pumpUntil(() => rootManager.IsStopping, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(rootManager.FatalException, Is.Not.Null);
            Assert.That(rootManager.FatalException!.InnerException, Is.SameAs(expected));
            Assert.That(reportedFailure, Is.SameAs(rootManager.FatalException));
            pumpUntil(() => rootManager.FatalCleanupCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.That(root.IsDisposed, Is.True);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Cleanup failure in one Root is logged with Root context and does not replace the fatal cause.</summary>
    [Test]
    public void FatalCleanupFailureContinuesOtherRootsAndPreservesPrimaryCause()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RecordingLogger logger = new RecordingLogger();
        Log.Logger = logger;
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        InvalidOperationException primary = new InvalidOperationException("primary fatal cause.");
        rootManager.ConfigureFatalLifecycle(_ => { }, () => { });
        try
        {
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "first-failing-cleanup", ERootSchedulingMode.MainThread, true));
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "second-cleanup", ERootSchedulingMode.MainThread, true));
            Root failingRoot = rootManager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootLifecycleProbe survivor = rootManager.Get(SECOND_MANAGED_ROOT_ID)
                .Scene.AddChild<TestRootLifecycleProbe>();
            removeMainThreadWorker(rootManager, FIRST_MANAGED_ROOT_ID);

            rootManager.ReportFatal(primary);
            rootManagerEarlyUpdate(rootManager);

            Assert.That(rootManager.FatalException, Is.SameAs(primary));
            Assert.That(survivor.DestroyCount, Is.EqualTo(1));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.SameAs(failingRoot));
            Assert.That(logger.Errors.Any(error => error.Contains(primary.Message)), Is.True,
                string.Join(" || ", logger.Errors));
            Assert.That(logger.Errors.Any(error => error.Contains("Main-thread Root") &&
                error.Contains("has no worker")), Is.True,
                string.Join(" || ", logger.Errors));
            Assert.That(logger.Errors.Any(error => error.Contains(failingRoot.Scene.Name) &&
                error.Contains($"type {failingRoot.Scene.SceneType}")), Is.True,
                string.Join(" || ", logger.Errors));
            Assert.That(rootManager.FatalCleanupCompleted, Is.True);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A fatal rejection faults lifecycle requests already queued but not claimed.</summary>
    [Test]
    public void FatalStoppingFaultsQueuedUnclaimedLifecycleRequests()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        try
        {
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(FatalStoppingFaultsQueuedUnclaimedLifecycleRequests),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            ETTask<int> createWait = rootManager.RequestCreate(ROOT_ZONE, ELogicSceneType.None,
                "queued-before-fatal", ERootSchedulingMode.MainThread, false);
            ETTask removeWait = rootManager.RequestRemove(FIRST_MANAGED_ROOT_ID);

            Assert.That(createWait.IsCompleted, Is.False);
            Assert.That(removeWait.IsCompleted, Is.False);
            Assert.That(getActiveRemovalClaimCount(rootManager), Is.EqualTo(1));

            Exception primary = new InvalidOperationException("fatal after queueing.");
            rootManager.ReportFatal(primary);
            rootManagerEarlyUpdate(rootManager);

            Assert.That(createWait.IsCompleted, Is.True);
            Assert.That(removeWait.IsCompleted, Is.True);
            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => createWait.GetResult()), Is.Not.Null);
            Assert.Throws<Bliss.TaskAbortedException>(() => removeWait.GetResult());
            Assert.That(getActiveRemovalClaimCount(rootManager), Is.Zero);
            Assert.That(rootManager.FatalException, Is.SameAs(primary));
            Assert.That(rootManager.FatalCleanupCompleted, Is.True);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A Dedicated owner thread start failure is fatal and rolls back its unowned registration.</summary>
    [Test]
    public void DedicatedThreadStartFailureEntersFatalLifecycleAndCleansUpRegistration()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = logger;
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        rootManager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        InvalidOperationException expected = new InvalidOperationException("owner thread start failed.");
        setDedicatedThreadStartOverride(_ => throw expected);
        try
        {
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedThreadStartFailureEntersFatalLifecycleAndCleansUpRegistration),
                ERootSchedulingMode.DedicatedThread, true);

            Assert.That(create.IsCompleted, Is.True);
            Assert.That(Assert.Throws<InvalidOperationException>(() => create.GetResult()), Is.SameAs(expected));
            Assert.That(rootManager.IsStopping, Is.True);
            Assert.That(rootManager.FatalException, Is.SameAs(expected));
            Assert.That(reportedFailure, Is.SameAs(expected));
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);

            rootManagerEarlyUpdate(rootManager);
            Assert.That(rootManager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
            Assert.That(logger.Errors.Any(error => error.Contains($"Root {FIRST_MANAGED_ROOT_ID}") &&
                error.Contains($"type {ELogicSceneType.None}")), Is.True,
                string.Join(" || ", logger.Errors));
        }
        finally
        {
            setDedicatedThreadStartOverride(null);
            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A duplicate Create failure must not clear the existing creating marker.</summary>
    [Test]
    public void DuplicateCreateFailureKeepsCreatingRootRemovalRejected()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ETTask pendingInitialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = pendingInitialization;
            ETTask<int> create = rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DuplicateCreateFailureKeepsCreatingRootRemovalRejected),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            pumpUntil(() => rootManager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);

            Assert.Throws<InvalidOperationException>(() => rootManager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DuplicateCreateFailureKeepsCreatingRootRemovalRejected),
                ERootSchedulingMode.MainThread, true).GetResult());
            Assert.That(create.IsCompleted, Is.False);

            ETTask<int> duplicateRequest = rootManager.RequestCreate(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DuplicateCreateFailureKeepsCreatingRootRemovalRejected),
                ERootSchedulingMode.MainThread, true);
            pumpUntil(() => duplicateRequest.IsCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.Throws<InvalidOperationException>(() => duplicateRequest.GetResult());

            ETTask remove = rootManager.RequestRemove(FIRST_MANAGED_ROOT_ID);
            pumpUntil(() => remove.IsCompleted, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.Throws<InvalidOperationException>(() => remove.GetResult());
            Assert.That(create.IsCompleted, Is.False);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState,
                Is.EqualTo(ERootInitializationState.Initializing));

            pendingInitialization.SetResult();
            Assert.That(completeRootCreation(create), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState,
                Is.EqualTo(ERootInitializationState.Ready));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            if (!pendingInitialization.IsCompleted)
            {
                pendingInitialization.SetResult();
            }
            rootManager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    private static void removeMainThreadWorker(RootManager rootManager, int rootId)
    {
        object scheduler = (typeof(RootManager).GetMethod("getRootScheduler",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager.getRootScheduler was not found."))
            .Invoke(rootManager, new object[] { ERootSchedulingMode.MainThread })!;
        object workers = (scheduler.GetType().GetField("_workers",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("MainThreadRootScheduler._workers was not found.")).GetValue(scheduler)!;
        System.Collections.IDictionary dictionary = (System.Collections.IDictionary)workers;
        if (!dictionary.Contains(rootId))
        {
            throw new InvalidOperationException($"MainThread Root {rootId} has no worker to remove.");
        }

        dictionary.Remove(rootId);
    }

    private static void setDedicatedThreadStartOverride(Action<Thread>? startOverride)
    {
        Type workerType = typeof(RootManager).Assembly.GetType("Bliss.DedicatedRootWorker", throwOnError: true)!;
        FieldInfo field = workerType.GetField("_ownerThreadStartOverride",
                BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("DedicatedRootWorker._ownerThreadStartOverride was not found.");
        field.SetValue(null, startOverride);
    }
}
