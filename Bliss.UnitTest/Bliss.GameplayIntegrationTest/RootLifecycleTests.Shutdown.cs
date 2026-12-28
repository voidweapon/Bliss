using System.Diagnostics;
using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises normal Root shutdown admission, ordering and the shared join deadline.</summary>
public sealed partial class RootLifecycleTests
{
    private const int SHUTDOWN_DEADLINE_TEST_MARGIN_MILLISECONDS = 1000;

    /// <summary>Cleanup failures are aggregated and preserved while other Roots still finish shutdown cleanup.</summary>
    [Test]
    public void ShutdownAggregatesCleanupExceptionAndStillCleansOtherRoots()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        InvalidOperationException expected = new InvalidOperationException("injected main Root cleanup failure.");
        bool otherRootDestroyed = false;
        int sharedReleaseCount = 0;
        try
        {
            Root first = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownAggregatesCleanupExceptionAndStillCleansOtherRoots),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            Root second = manager.Get(completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "other cleanup root", ERootSchedulingMode.MainThread, true)));
            second.Scene.AddChild<TestRootLifecycleProbe>().OnDestroy = () => otherRootDestroyed = true;
            manager.RegisterSharedDependencyRelease(() => sharedReleaseCount++);
            breakRootChildrenForTest(first);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.TimedOut, Is.False);
            AggregateException aggregate = result.Failure as AggregateException;
            Assert.That(aggregate, Is.Not.Null);
            Assert.That(aggregate!.Flatten().InnerExceptions.Any(exception => exception is NullReferenceException), Is.True);
            Assert.That(otherRootDestroyed, Is.True);
            Assert.That(second.IsDisposed, Is.True);
            Assert.That(sharedReleaseCount, Is.EqualTo(1));
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Shutdown preserves both the fatal cause and an independent cleanup failure.</summary>
    [Test]
    public void ShutdownAggregatesFatalAndCleanupFailuresWithoutLosingEither()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        int fatalCount = 0;
        manager.ConfigureFatalLifecycle(_ => fatalCount++, () => { });
        Exception fatal = new InvalidOperationException("shutdown fatal cause.");
        Exception cleanupFailure = new InvalidOperationException("shutdown cleanup failure.");
        manager.RegisterSharedDependencyRelease(() =>
        {
            manager.ReportFatal(fatal);
            throw cleanupFailure;
        });
        try
        {
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ShutdownAggregatesFatalAndCleanupFailuresWithoutLosingEither),
                ERootSchedulingMode.MainThread, useInitializationGate: true));

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.False);
            AggregateException aggregate = result.Failure as AggregateException;
            Assert.That(aggregate, Is.Not.Null);
            Assert.That(aggregate!.Flatten().InnerExceptions, Has.Some.SameAs(fatal));
            Assert.That(aggregate.Flatten().InnerExceptions, Has.Some.SameAs(cleanupFailure));
            Assert.That(fatalCount, Is.EqualTo(1));
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A fatal observed before the success commit makes shutdown fail with the same primary cause.</summary>
    [Test]
    public void ShutdownRejectsAFatalReportedWhileItsClaimedCreateIsPumping()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        int fatalCount = 0;
        manager.ConfigureFatalLifecycle(_ => fatalCount++, () => { });
        ETTask initialization = ETTask.Create();
        InvalidOperationException expected = new InvalidOperationException("fatal during shutdown pump.");
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.RequestCreate(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownRejectsAFatalReportedWhileItsClaimedCreateIsPumping),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            pumpUntil(() => manager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);
            SynchronizationContext ownerContext = getManagerSynchronizationContext(manager);
            ownerContext.Post(_ =>
            {
                manager.ReportFatal(expected);
                initialization.SetResult();
            }, null);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure, Is.SameAs(expected));
            Assert.That(fatalCount, Is.EqualTo(1));
            Assert.That(manager.IsStopping, Is.True);
            Assert.That(manager.Shutdown(), Is.SameAs(result));
            Assert.That(manager.FatalCleanupCompleted, Is.False);
            ServerShutdownSignal fatalSignal = new ServerShutdownSignal();
            fatalSignal.Request();
            int fatalExitCode = -1;
            int fatalWatchdogArms = 0;
            ServerShutdownCoordinator fatalCoordinator = new ServerShutdownCoordinator(manager, fatalSignal,
                code => fatalExitCode = code, _ => fatalWatchdogArms++);
            Assert.That(fatalCoordinator.TryCompletePendingShutdown(), Is.True);
            Assert.That(fatalExitCode, Is.EqualTo(1));
            Assert.That(fatalWatchdogArms, Is.Zero);
            rootManagerEarlyUpdate(manager);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            if (!initialization.IsCompleted)
            {
                initialization.SetResult();
            }
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A fatal reported before shutdown keeps its primary failure and does not run the handler twice.</summary>
    [Test]
    public void ShutdownAfterFatalKeepsThePrimaryFailureAndDoesNotRearmItsHandler()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        int fatalCount = 0;
        manager.ConfigureFatalLifecycle(_ => fatalCount++, () => { });
        InvalidOperationException expected = new InvalidOperationException("fatal before shutdown.");
        try
        {
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ShutdownAfterFatalKeepsThePrimaryFailureAndDoesNotRearmItsHandler),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            manager.ReportFatal(expected);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure, Is.SameAs(expected));
            Assert.That(result.TimedOut, Is.False);
            Assert.That(fatalCount, Is.EqualTo(1));
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.SameAs(root));
            Assert.That(manager.Shutdown(), Is.SameAs(result));
            rootManagerEarlyUpdate(manager);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A claimed Dedicated removal completes through its RootDisposed message while Shutdown pumps.</summary>
    [Test]
    public void ShutdownPumpsAClaimedDedicatedRemovalToCompletion()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        try
        {
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ShutdownPumpsAClaimedDedicatedRemovalToCompletion),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            ETTask remove = manager.RequestRemove(FIRST_MANAGED_ROOT_ID);
            rootManagerEarlyUpdate(manager);
            Assert.That(getActiveRemovalClaimCount(manager), Is.EqualTo(1));

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.True);
            Assert.That(remove.IsCompleted, Is.True);
            Assert.DoesNotThrow(() => remove.GetResult());
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Work observed after the absolute deadline cannot turn the shutdown result into success.</summary>
    [Test]
    public void ShutdownRejectsCompletionObservedAfterTheAbsoluteDeadline()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        ManualResetEventSlim lateRelease = new ManualResetEventSlim();
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.RequestCreate(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownRejectsCompletionObservedAfterTheAbsoluteDeadline),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            pumpUntil(() => manager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);
            SynchronizationContext ownerContext = getManagerSynchronizationContext(manager);
            ownerContext.Post(_ =>
            {
                waitPastShutdownDeadline(lateRelease);
                initialization.SetResult();
            }, null);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.Failure, Is.TypeOf<TimeoutException>());
            Assert.That(create.IsCompleted, Is.True);
            Assert.That(create.GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            lateRelease.Set();
            if (!initialization.IsCompleted)
            {
                initialization.SetResult();
            }
            manager.Dispose();
            lateRelease.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A phase-one timeout names the blocking MainThread Root and repeated shutdown stays terminal.</summary>
    [Test]
    public void ShutdownTimeoutDuringClaimedMainThreadCreateReportsThatOwnerAndRepeatFails()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = logger;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.RequestCreate(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownTimeoutDuringClaimedMainThreadCreateReportsThatOwnerAndRepeatFails),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            pumpUntil(() => manager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.Failure, Is.TypeOf<TimeoutException>());
            Assert.That(result.LiveOwners.Count, Is.EqualTo(1));
            Assert.That(result.LiveOwners[0].RootId, Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(result.LiveOwners[0].OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(result.LiveOwners[0].Description,
                Does.Contain(nameof(ShutdownTimeoutDuringClaimedMainThreadCreateReportsThatOwnerAndRepeatFails)));
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(create.IsCompleted, Is.False);
            Assert.That(manager.Shutdown(), Is.SameAs(result));
            Assert.That(logger.Errors.Exists(error =>
                error.Contains("Root shutdown timeout left a live owner") && error.Contains(root.Scene.Name)), Is.True);
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            if (!initialization.IsCompleted)
            {
                initialization.SetResult();
            }
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A successful shutdown disposes Roots, releases shared dependencies once and is terminal.</summary>
    [Test]
    public void ShutdownStopsRootsAndReleasesSharedDependenciesAfterOwnershipEnds()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Root root = null!;
        int releaseCount = 0;
        int releaseThreadId = 0;
        bool rootWasDisposedAtRelease = false;
        try
        {
            root = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownStopsRootsAndReleasesSharedDependenciesAfterOwnershipEnds),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            manager.RegisterSharedDependencyRelease(() =>
            {
                releaseCount++;
                releaseThreadId = Environment.CurrentManagedThreadId;
                rootWasDisposedAtRelease = root.IsDisposed;
            });

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.TimedOut, Is.False);
            Assert.That(result.Failure, Is.Null);
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(releaseCount, Is.EqualTo(1));
            Assert.That(rootWasDisposedAtRelease, Is.True);
            Assert.That(releaseThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(ServerShutdownPolicy.ExitCode(result), Is.Zero);
            Assert.Throws<InvalidOperationException>(() => ServerShutdownPolicy.WatchdogFailure(result));
            Assert.That(manager.Shutdown(), Is.SameAs(result));
            Assert.That(releaseCount, Is.EqualTo(1));
            Assert.That(manager.IsStopping, Is.True);
            Assert.Throws<Bliss.TaskAbortedException>(() => manager.Create(ROOT_ZONE, ELogicSceneType.None,
                "after shutdown", ERootSchedulingMode.MainThread, false).GetResult());
            manager.ReportFatal(new InvalidOperationException("late fatal after terminal success"));
            Assert.That(manager.Shutdown(), Is.SameAs(result));
            Assert.That(result.Succeeded, Is.True);
            Assert.That(manager.FatalException, Is.Null);
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Shutdown releases a parent's child Root before the parent's own Scene.</summary>
    [Test]
    public void ShutdownDisposesChildRootsBeforeTheirParent()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        List<string> order = new List<string>();
        Root child = null!;
        try
        {
            Root parent = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownDisposesChildRootsBeforeTheirParent),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            child = parent.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, "shutdown child");
            parent.Scene.AddChild<TestRootLifecycleProbe>().OnDestroy = () => order.Add("parent");
            child.Scene.AddChild<TestRootLifecycleProbe>().OnDestroy = () => order.Add("child");

            Assert.That(manager.Shutdown().Succeeded, Is.True);

            Assert.That(order, Is.EqualTo(new[] { "child", "parent" }));
            Assert.That(child.IsDisposed, Is.True);
            Assert.That(parent.IsDisposed, Is.True);
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A successful Dedicated shutdown disposes its tree child-first on the worker owner thread.</summary>
    [Test]
    public void ShutdownDisposesDedicatedTreeOnItsOwnerInDependencyOrder()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        List<string> order = new List<string>();
        TestRootLifecycleProbe parentProbe = null!;
        int parentOwnerThreadId = 0;
        int sharedReleaseCount = 0;
        async ETTask initialize(Root root)
        {
            Root child = root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, "dedicated shutdown child");
            parentProbe = root.Scene.AddChild<TestRootLifecycleProbe>();
            parentProbe.OnDestroy = () => order.Add("parent");
            child.Scene.AddChild<TestRootLifecycleProbe>().OnDestroy = () => order.Add("child");
            await ETTask.CompletedTask;
        }

        try
        {
            TestRootInit.CustomInitialization = initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ShutdownDisposesDedicatedTreeOnItsOwnerInDependencyOrder),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root parent = manager.Get(FIRST_MANAGED_ROOT_ID);
            parentOwnerThreadId = parent.OwnerThreadId;
            manager.RegisterSharedDependencyRelease(() => sharedReleaseCount++);

            Assert.That(manager.Shutdown().Succeeded, Is.True);

            Assert.That(order, Is.EqualTo(new[] { "child", "parent" }));
            Assert.That(parentProbe.DestroyThreadId, Is.EqualTo(parentOwnerThreadId));
            Assert.That(sharedReleaseCount, Is.EqualTo(1));
            Assert.That(parent.IsDisposed, Is.True);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Shutdown keeps the manager mailbox pumping so a claimed Create can complete and reply.</summary>
    [Test]
    public void ShutdownPumpsAnAlreadyClaimedCreateUntilItsCallerReceivesTheResult()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        async ETTask initialize(Root root)
        {
            await initialization;
        }

        try
        {
            TestRootInit.CustomInitialization = initialize;
            ETTask<int> request = manager.RequestCreate(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ShutdownPumpsAnAlreadyClaimedCreateUntilItsCallerReceivesTheResult),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            pumpUntil(() => manager.Get(FIRST_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            getRootOwnerContext(root).Post(_ => initialization.SetResult(), null);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.True, result.Failure?.ToString());
            Assert.That(request.IsCompleted, Is.True);
            Assert.That(request.GetResult(), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(root.IsDisposed, Is.True);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            if (!initialization.IsCompleted)
            {
                initialization.SetResult();
            }
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>A lifecycle request queued but not claimed when shutdown begins fails explicitly.</summary>
    [Test]
    public void ShutdownFaultsAnUnclaimedQueuedLifecycleRequest()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        try
        {
            ETTask<int> create = manager.RequestCreate(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ShutdownFaultsAnUnclaimedQueuedLifecycleRequest),
                ERootSchedulingMode.MainThread, useInitializationGate: true);

            Assert.That(manager.Shutdown().Succeeded, Is.True);
            Assert.That(create.IsCompleted, Is.True);
            Assert.Throws<Bliss.TaskAbortedException>(() => create.GetResult());
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>An unresponsive Dedicated owner times out shutdown, is reported live and keeps its resources.</summary>
    [Test]
    public void ShutdownTimeoutReportsTheLiveOwnerAndDoesNotReleaseItsResources()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = logger;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ManualResetEventSlim enteredUpdate = new ManualResetEventSlim();
        ManualResetEventSlim releaseUpdate = new ManualResetEventSlim();
        ManualResetEventSlim blockedRootDisposed = new ManualResetEventSlim();
        int sharedReleaseCount = 0;
        Root root = null!;
        Root healthyRoot = null!;
        try
        {
            root = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownTimeoutReportsTheLiveOwnerAndDoesNotReleaseItsResources),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true)));
            healthyRoot = manager.Get(completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "healthy shutdown root", ERootSchedulingMode.DedicatedThread, true)));
            root.Scene.AddChild<TestRootLifecycleProbe>().OnDestroy = blockedRootDisposed.Set;
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            probe.OnUpdate = () =>
            {
                enteredUpdate.Set();
                releaseUpdate.Wait();
            };
            pumpUntil(() => enteredUpdate.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            manager.RegisterSharedDependencyRelease(() => sharedReleaseCount++);

            Stopwatch elapsed = Stopwatch.StartNew();
            RootShutdownResult result = manager.Shutdown();
            elapsed.Stop();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.Failure, Is.TypeOf<TimeoutException>());
            Assert.That(result.LiveOwners.Count, Is.EqualTo(1));
            Assert.That(result.LiveOwners[0].RootId, Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(result.LiveOwners[0].Description, Does.Contain(nameof(ShutdownTimeoutReportsTheLiveOwnerAndDoesNotReleaseItsResources)));
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(healthyRoot.IsDisposed, Is.True);
            Assert.That(sharedReleaseCount, Is.Zero);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.SameAs(root));
            Assert.That(logger.Errors.Exists(error => error.Contains("Root shutdown timeout left a live owner")), Is.True);
            Assert.That(elapsed.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(RootManager.FATAL_CLEANUP_DEADLINE_MILLISECONDS));
            Assert.That(elapsed.ElapsedMilliseconds, Is.LessThan(
                RootManager.FATAL_CLEANUP_DEADLINE_MILLISECONDS + SHUTDOWN_DEADLINE_TEST_MARGIN_MILLISECONDS));
            Assert.That(ServerShutdownPolicy.ExitCode(result), Is.EqualTo(1));
            Assert.That(ServerShutdownPolicy.WatchdogFailure(result), Is.SameAs(result.Failure));
            ServerShutdownSignal timeoutSignal = new ServerShutdownSignal();
            timeoutSignal.Request();
            int timeoutExitCode = -1;
            int timeoutWatchdogArms = 0;
            ServerShutdownCoordinator timeoutCoordinator = new ServerShutdownCoordinator(manager, timeoutSignal,
                code => timeoutExitCode = code, _ => timeoutWatchdogArms++);
            Assert.That(timeoutCoordinator.TryCompletePendingShutdown(), Is.True);
            Assert.That(timeoutExitCode, Is.EqualTo(1));
            Assert.That(timeoutWatchdogArms, Is.EqualTo(1));
            Assert.That(timeoutCoordinator.LastResult, Is.SameAs(result));
            releaseUpdate.Set();
            Assert.That(blockedRootDisposed.Wait(MESSAGE_TEST_TIMEOUT_SECONDS * 1000), Is.True);
        }
        finally
        {
            releaseUpdate.Set();
            manager.Dispose();
            enteredUpdate.Dispose();
            releaseUpdate.Dispose();
            blockedRootDisposed.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>An undelivered internal RPC receives ERR_TASK_ABORTED under both needException modes.</summary>
    [Test]
    public void ShutdownStoppingDeliversAbortedResponseForUndeliveredRpc()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        opcodes.Init();
        registerSingleton.Invoke(opcodes, null);
        LogMsg logMessages = new LogMsg();
        logMessages.Init();
        registerSingleton.Invoke(logMessages, null);
        try
        {
            Root sender = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownStoppingDeliversAbortedResponseForUndeliveredRpc),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            Root target = manager.Get(completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "undelivered rpc target", ERootSchedulingMode.MainThread, true)));
            ProcessInnerMessageProxy senderProxy = sender.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.AddComponent<ProcessInnerMessageProxy>();
            ObjectAddRequest responseModeRequest = new ObjectAddRequest();
            ObjectAddRequest exceptionModeRequest = new ObjectAddRequest();
            ETTask<IResponse> responseMode = senderProxy.Call(new ActorAddress(target.RootAddress),
                responseModeRequest, timeOutMs: 0, needException: false);
            ETTask<IResponse> exceptionMode = senderProxy.Call(new ActorAddress(target.RootAddress),
                exceptionModeRequest, timeOutMs: 0, needException: true);
            manager.ReportFatal(new InvalidOperationException("stopping internal RPC delivery."));
            earlyUpdate(target);
            update(target);
            earlyUpdate(sender);
            update(sender);

            Assert.That(responseMode.IsCompleted, Is.True);
            IResponse response = responseMode.GetResult();
            Assert.That(response.Error, Is.EqualTo(ErrorCode.ERR_TASK_ABORTED));
            Assert.That(response.RpcId, Is.EqualTo(responseModeRequest.RpcId));
            Assert.Throws<Bliss.TaskAbortedException>(() => exceptionMode.GetResult());
        }
        finally
        {
            manager.Dispose();
            messages.Dispose();
            opcodes.Dispose();
            logMessages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>An enqueue that races a normal shutdown is rejected once with Root, message and reason.</summary>
    [Test]
    public void ShutdownBoundaryRejectsOneWayEnqueueAndRecordsItOnce()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = logger;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        ETTask initialization = ETTask.Create();
        EProcessMessageEnqueueResult observed = EProcessMessageEnqueueResult.TargetRootNotFound;
        try
        {
            Root readyRoot = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownBoundaryRejectsOneWayEnqueueAndRecordsItOnce),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            readyRoot.Scene.AddComponent<ProcessInnerMessageProxy>();
            string expectedRoot = $"Root {readyRoot.RootAddress}";
            SynchronizationContext ownerContext = getManagerSynchronizationContext(manager);
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> inflight = manager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "shutdown holder", ERootSchedulingMode.MainThread, true);
            pumpUntil(() => manager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);

            ownerContext.Post(_ =>
            {
                observed = messages.Enqueue(readyRoot.RootAddress, new ActorAddress(readyRoot.RootAddress),
                    new PingMessage());
                initialization.SetResult();
            }, null);

            RootShutdownResult result = manager.Shutdown();

            Assert.That(result.Succeeded, Is.True);
            Assert.That(observed, Is.EqualTo(EProcessMessageEnqueueResult.RejectedWhileStopping));
            Assert.That(inflight.GetResult(), Is.EqualTo(SECOND_MANAGED_ROOT_ID));
            Assert.That(logger.Warnings.FindAll(warning =>
                warning.Contains("reason=stopping-enqueue") && warning.Contains(nameof(PingMessage))).Count,
                Is.EqualTo(1));
            Assert.That(logger.Warnings.Exists(warning =>
                warning.Contains("reason=stopping-enqueue") && warning.Contains(expectedRoot)), Is.True);
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Root cleanup drains still-queued one-way messages with the shutdown reason and no duplicate.</summary>
    [Test]
    public void StoppingUnregisterRecordsDrainedOneWayMessageOnce()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        RecordingLogger logger = new RecordingLogger();
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = logger;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        try
        {
            Root readyRoot = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(StoppingUnregisterRecordsDrainedOneWayMessageOnce),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            readyRoot.Scene.AddComponent<ProcessInnerMessageProxy>();
            Assert.That(messages.Enqueue(readyRoot.RootAddress, new ActorAddress(readyRoot.RootAddress),
                new PingMessage()), Is.EqualTo(EProcessMessageEnqueueResult.Enqueued));
            manager.ReportFatal(new InvalidOperationException("stop before unregister."));
            messages.Unregister(readyRoot);

            Assert.That(logger.Warnings.FindAll(warning =>
                warning.Contains("reason=stopping-unregister") && warning.Contains(nameof(PingMessage))).Count,
                Is.EqualTo(1));
        }
        finally
        {
            manager.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Shutdown delivers ERR_TASK_ABORTED through the real proxy boundary for an accepted internal RPC.</summary>
    [Test]
    public void ShutdownDeliversAbortedResponseThroughTheRealProxyPath()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        opcodes.Init();
        registerSingleton.Invoke(opcodes, null);
        LogMsg logMessages = new LogMsg();
        logMessages.Init();
        registerSingleton.Invoke(logMessages, null);
        try
        {
            Root sender = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownDeliversAbortedResponseThroughTheRealProxyPath),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            Root target = manager.Get(completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "shutdown rpc response target", ERootSchedulingMode.MainThread, true)));
            ProcessInnerMessageProxy senderProxy = sender.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.AddComponent<ProcessInnerMessageProxy>();
            ObjectAddRequest request = new ObjectAddRequest();
            ETTask<IResponse> pending = senderProxy.Call(new ActorAddress(target.RootAddress),
                request, timeOutMs: 0, needException: false);

            Assert.That(manager.Shutdown().Succeeded, Is.True);

            Assert.That(pending.IsCompleted, Is.True);
            IResponse response = pending.GetResult();
            Assert.That(response.Error, Is.EqualTo(ErrorCode.ERR_TASK_ABORTED));
            Assert.That(response.RpcId, Is.EqualTo(request.RpcId));
        }
        finally
        {
            manager.Dispose();
            messages.Dispose();
            opcodes.Dispose();
            logMessages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>Shutdown cancels an accepted internal RPC that had not been delivered to its target.</summary>
    [Test]
    public void ShutdownAbortsAnAcceptedButUndeliveredInternalRpc()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        opcodes.Init();
        registerSingleton.Invoke(opcodes, null);
        LogMsg logMessages = new LogMsg();
        logMessages.Init();
        registerSingleton.Invoke(logMessages, null);
        try
        {
            Root sender = manager.Get(completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(ShutdownAbortsAnAcceptedButUndeliveredInternalRpc),
                ERootSchedulingMode.MainThread, useInitializationGate: true)));
            Root target = manager.Get(completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, "shutdown rpc target", ERootSchedulingMode.MainThread, true)));
            ProcessInnerMessageProxy senderProxy = sender.Scene.AddComponent<ProcessInnerMessageProxy>();
            target.Scene.AddComponent<ProcessInnerMessageProxy>();

            ETTask<IResponse> pending = senderProxy.Call(new ActorAddress(target.RootAddress),
                new ObjectAddRequest(), timeOutMs: 0, needException: true);
            Assert.That(pending.IsCompleted, Is.False);

            Assert.That(manager.Shutdown().Succeeded, Is.True);

            Assert.Throws<Bliss.TaskAbortedException>(() => pending.GetResult());
        }
        finally
        {
            manager.Dispose();
            messages.Dispose();
            opcodes.Dispose();
            logMessages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>The signal-driven coordinator runs once, skips without a request and reports success as exit zero.</summary>
    [Test]
    public void ShutdownCoordinatorRunsOnlyAfterTheSignalAndReportsSuccessOnce()
    {
        int previousLogLevel = Log.LogLevel;
        ILogger previousLogger = Log.Logger;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        Log.Logger = new RecordingLogger();
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ServerShutdownSignal signal = new ServerShutdownSignal();
        int exitCode = -1;
        int watchdogArms = 0;
        ServerShutdownCoordinator coordinator = new ServerShutdownCoordinator(
            manager, signal, code => exitCode = code, _ => watchdogArms++);
        try
        {
            Assert.That(coordinator.TryCompletePendingShutdown(), Is.False);
            Assert.That(manager.IsStopping, Is.False);
            signal.Request();

            Assert.That(coordinator.TryCompletePendingShutdown(), Is.True);
            Assert.That(coordinator.LastResult.Succeeded, Is.True);
            Assert.That(exitCode, Is.Zero);
            Assert.That(watchdogArms, Is.Zero);
            Assert.That(coordinator.TryCompletePendingShutdown(), Is.False);
        }
        finally
        {
            manager.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }

    /// <summary>The signal records only the first request so duplicate terminal triggers stay one shutdown.</summary>
    [Test]
    public void ShutdownSignalDeduplicatesRepeatedRequests()
    {
        ServerShutdownSignal signal = new ServerShutdownSignal();

        Assert.That(signal.IsRequested, Is.False);
        Assert.That(signal.Request(), Is.True);
        Assert.That(signal.IsRequested, Is.True);
        Assert.That(signal.Request(), Is.False);
        Assert.That(signal.IsRequested, Is.True);
    }


    private static void waitPastShutdownDeadline(ManualResetEventSlim gate)
    {
        gate.Wait(RootManager.FATAL_CLEANUP_DEADLINE_MILLISECONDS + SHUTDOWN_DEADLINE_TEST_MARGIN_MILLISECONDS);
    }
}
