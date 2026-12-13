using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Root fatal lifecycle and readiness coverage for the shared Mover integration fixture.</summary>
public partial class MoverIntegrationTests
{
    /// <summary>Callers can distinguish cooperative cancellation from a timeout.</summary>
    [Test]
    public void CancellationAndTimeoutHaveDistinctExceptionSemantics()
    {
        ETCancellationToken token = new ETCancellationToken();
        Bliss.TaskAbortedException cancellation = new Bliss.TaskAbortedException("Initialization canceled.", token);
        Bliss.TaskTimeoutException timeout = new Bliss.TaskTimeoutException("Initialization timed out.");

        Assert.That(RootManager.ROOT_INITIALIZATION_TIMEOUT_MILLISECONDS, Is.EqualTo(60000));
        Assert.That(RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS, Is.EqualTo(1000));
        Assert.That(RootManager.FATAL_CLEANUP_DEADLINE_MILLISECONDS, Is.EqualTo(5000));
        Assert.That(cancellation, Is.InstanceOf<OperationCanceledException>());
        Assert.That(cancellation.ETCancellationToken, Is.SameAs(token));
        Assert.That(timeout, Is.InstanceOf<TimeoutException>());
        Assert.That(timeout, Is.Not.InstanceOf<OperationCanceledException>());
        Assert.DoesNotThrow(() => new Invoke_RootInit().ThrowIfCancellationRequested());
    }


    /// <summary>A fatal transition cannot race past an in-progress startup success publication.</summary>
    [Test]
    public void FatalTransitionWaitsForStartupSuccessPublication()
    {
        RootManager manager = new RootManager();
        manager.Init();
        ManualResetEventSlim publicationStarted = new ManualResetEventSlim();
        ManualResetEventSlim finishPublication = new ManualResetEventSlim();
        ManualResetEventSlim fatalReportStarted = new ManualResetEventSlim();
        Task<bool> publication = null!;
        Task fatalReport = null!;
        try
        {
            publication = Task.Run(() => manager.TryRunIfNotStopping(() =>
            {
                publicationStarted.Set();
                finishPublication.Wait();
            }));
            Assert.That(publicationStarted.Wait(TimeSpan.FromMilliseconds(
                RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS)), Is.True);

            fatalReport = Task.Run(() =>
            {
                fatalReportStarted.Set();
                manager.ReportFatal(new InvalidOperationException("fatal during startup publication."));
            });
            Assert.That(fatalReportStarted.Wait(TimeSpan.FromMilliseconds(
                RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS)), Is.True);
            Assert.That(fatalReport.Wait(TimeSpan.FromMilliseconds(
                FATAL_PUBLICATION_LOCK_TEST_WAIT_MILLISECONDS)), Is.False);
            Assert.That(manager.IsStopping, Is.False);

            finishPublication.Set();
            Task.WaitAll(publication, fatalReport);

            Assert.That(publication.Result, Is.True);
            Assert.That(manager.IsStopping, Is.True);
        }
        finally
        {
            finishPublication.Set();
            if (publication != null && fatalReport != null)
            {
                Task.WaitAll(publication, fatalReport);
            }

            publicationStarted.Dispose();
            finishPublication.Dispose();
            fatalReportStarted.Dispose();
            manager.Dispose();
        }
    }


    /// <summary>An initialization exceeding the fatal grace period remains alive until it cooperatively stops.</summary>
    [Test]
    public void FatalCleanupWaitsForActiveInitializationAfterGracePeriod()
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
        ETTask initialization = ETTask.Create();
        manager.ConfigureFatalLifecycle(_ => { }, () => { });
        try
        {
            TestRootInit.IgnoreCancellation = true;
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "grace-period", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return TestRootInit.LastCreatedRoot == root;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            manager.ReportFatal(new InvalidOperationException("stop while initialization is active."));

            rootManagerEarlyUpdate(manager);
            Assert.That(manager.FatalCancellationGraceExpired, Is.False);
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(manager.FatalCleanupCompleted, Is.False);

            Thread.Sleep(RootManager.FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS
                + FATAL_CANCELLATION_GRACE_TEST_MARGIN_MILLISECONDS);
            rootManagerEarlyUpdate(manager);
            Assert.That(manager.FatalCancellationGraceExpired, Is.True);
            Assert.That(root.IsDisposed, Is.False);
            Assert.That(manager.FatalCleanupCompleted, Is.False);

            initialization.SetResult();
            rootManagerEarlyUpdate(manager);
            Assert.Throws<Bliss.TaskAbortedException>(() => create.GetAwaiter().GetResult());

            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
        }
        finally
        {
            if (!initialization.IsCompleted)
            {
                initialization.SetResult();
            }

            TestRootInit.IgnoreCancellation = false;
            TestRootInit.PendingInitialization = null;
            if (manager.IsStopping)
            {
                rootManagerEarlyUpdate(manager);
            }

            manager.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>Fatal cancellation runs once on its owner context and preserves the first fatal cause.</summary>
    /// <param name="mode">The owner scheduling mode.</param>
    /// <param name="throwDuringCancellation">Whether a preceding cancellation callback fails.</param>
    [TestCase(ERootSchedulingMode.MainThread, false)]
    [TestCase(ERootSchedulingMode.DedicatedThread, false)]
    [TestCase(ERootSchedulingMode.MainThread, true)]
    [TestCase(ERootSchedulingMode.DedicatedThread, true)]
    public void FatalCancellationPreservesOwnerContextAndFirstFailure(ERootSchedulingMode mode, bool throwDuringCancellation)
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ILogger previousLogger = Log.Logger;
        Action<Exception>? previousExceptionHandler = ETTask.ExceptionHandler;
        RecordingLogger logger = new RecordingLogger();
        InvalidOperationException cancellationFailure = new InvalidOperationException("Cancellation callback failed.");
        int failingCancellationCount = 0;
        SynchronizationContext? callerContext = SynchronizationContext.Current;
        SynchronizationContext? initializationContext = null;
        SynchronizationContext? cancellationContext = null;
        int cancellationCount = 0;
        int cancellationThreadId = 0;
        int completionThreadId = 0;
        bool rootAliveAtCompletion = false;
        using ManualResetEventSlim started = new ManualResetEventSlim();

        async ETTask<int> observeCreation(ETTask<int> creation, Root root)
        {
            try
            {
                return await creation;
            }
            finally
            {
                completionThreadId = Environment.CurrentManagedThreadId;
                rootAliveAtCompletion = !root.IsDisposed;
            }
        }

        async ETTask initialize(Invoke_RootInit args)
        {
            initializationContext = SynchronizationContext.Current;
            ETTask pending = ETTask.Create();
            void failCancellation()
            {
                ++failingCancellationCount;
                throw cancellationFailure;
            }

            void cancel()
            {
                cancellationContext = SynchronizationContext.Current;
                cancellationThreadId = Environment.CurrentManagedThreadId;
                ++cancellationCount;
                pending.SetException(new Bliss.TaskAbortedException("Test initialization canceled.", args.CancellationToken));
            }

            if (throwDuringCancellation)
            {
                args.CancellationToken!.Add(failCancellation);
            }
            args.CancellationToken!.Add(cancel);
            started.Set();
            try
            {
                await pending;
            }
            finally
            {
                args.CancellationToken.Remove(cancel);
                args.CancellationToken.Remove(failCancellation);
            }
        }

        try
        {
            Log.Logger = logger;
            ETTask.ExceptionHandler = Log.Error;
            TestRootInit.InitializationWithCancellation = initialize;
            ETTask<int> create = manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(FatalCancellationPreservesOwnerContextAndFirstFailure), mode, useInitializationGate: true);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                pumpFrame();
                return started.IsSet;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            int ownerThreadId = root.OwnerThreadId;
            create = observeCreation(create, root);
            if (mode == ERootSchedulingMode.DedicatedThread)
            {
                object scheduler = typeof(RootManager).GetMethod("getRootScheduler",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, new object[] { mode })!;
                object worker = scheduler.GetType().GetMethod("getWorker",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(scheduler, new object[] { root.Id })!;
                FieldInfo pendingFrame = worker.GetType().GetField("_pendingFrame",
                    BindingFlags.Instance | BindingFlags.NonPublic)!;
                object frameLock = worker.GetType().GetField("_frameLock",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(worker)!;
                Assert.That(SpinWait.SpinUntil(() =>
                {
                    lock (frameLock)
                    {
                        return pendingFrame.GetValue(worker) == null;
                    }
                },
                    TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            }
            InvalidOperationException failure = new InvalidOperationException("First fatal failure.");
            manager.ReportFatal(failure);
            manager.ReportFatal(new InvalidOperationException("Later fatal failure."));
            Assert.That(SpinWait.SpinUntil(() =>
            {
                rootManagerEarlyUpdate(manager);
                return create.IsCompleted && manager.FatalCleanupCompleted;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);

            Assert.Throws<Bliss.TaskAbortedException>(() => create.GetResult());
            rootManagerEarlyUpdate(manager);
            Assert.That(cancellationCount, Is.EqualTo(1));
            Assert.That(failingCancellationCount, Is.EqualTo(throwDuringCancellation ? 1 : 0));
            Assert.That(logger.Errors.Count(error => error.Contains(cancellationFailure.Message)),
                Is.EqualTo(throwDuringCancellation ? 1 : 0));
            Assert.That(cancellationThreadId, Is.EqualTo(ownerThreadId));
            Assert.That(completionThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(rootAliveAtCompletion, Is.True);
            Assert.That(cancellationContext, Is.SameAs(initializationContext));
            Assert.That(initializationContext, Is.Not.Null);
            Assert.That(SynchronizationContext.Current, Is.SameAs(callerContext));
            Assert.That(manager.FatalException, Is.SameAs(failure));
            Assert.That(root.IsDisposed, Is.True);
        }
        finally
        {
            TestRootInit.InitializationWithCancellation = null;
            manager.Dispose();
            options.Dispose();
            ETTask.ExceptionHandler = previousExceptionHandler;
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A fatal initialization failure stops Root updates and cleans up on the next owner-thread pulse.</summary>
    [Test]
    public void FatalInitializationFailureStopsAndCleansUpRoots()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        manager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "fatal", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return TestRootInit.LastCreatedRoot == root;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            InvalidOperationException failure = new InvalidOperationException("initialization failed.");
            int ownerThreadId = Environment.CurrentManagedThreadId;
            manager.ReportFatal(failure);

            Assert.That(manager.IsStopping, Is.True);
            Assert.That(manager.FatalException, Is.SameAs(failure));
            Assert.That(reportedFailure, Is.SameAs(failure));
            rootManagerEarlyUpdate(manager);

            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => create.GetAwaiter().GetResult()), Is.Not.Null);
            Assert.That(TestRootInit.CancellationThreadId, Is.EqualTo(ownerThreadId));
            Assert.That(probe.UpdateCount, Is.Zero);
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>An unhandled update failure in a Ready Root enters the same fatal lifecycle.</summary>
    [Test]
    public void ReadyRootUpdateFailureEntersFatalLifecycle()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        manager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        try
        {
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "update-failure",
                useInitializationGate: true));
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe failingProbe = root.Scene.AddChild<TestRootUpdateProbe>();
            failingProbe.Failure = new InvalidOperationException("unhandled update failure.");

            rootManagerEarlyUpdate(manager);
            rootManagerEarlyUpdate(manager);
            Assert.Catch(() => rootManagerUpdate(manager));

            Assert.That(manager.IsStopping, Is.True);
            Assert.That(manager.FatalException, Is.Not.Null);
            Assert.That(reportedFailure, Is.SameAs(manager.FatalException));

            rootManagerEarlyUpdate(manager);
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>A handled business RPC error does not enter the fatal lifecycle.</summary>
    [Test]
    public void HandledBusinessErrorDoesNotEnterFatalLifecycle()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        try
        {
            TestRootInit.PendingInitialization = null;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "handled-business-error",
                useInitializationGate: true));
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            probe.HandledBusinessError = new RpcException(
                ErrorCode.ERR_NOT_FOUND_MAP, "The requested map was not available.");

            rootManagerEarlyUpdate(manager);
            rootManagerEarlyUpdate(manager);
            rootManagerUpdate(manager);

            Assert.That(probe.HandledBusinessErrorCount, Is.EqualTo(1));
            Assert.That(manager.IsStopping, Is.False);
            Assert.That(manager.FatalException, Is.Null);
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>A timeout remains the first fatal cause while cooperative cancellation completes initialization.</summary>
    [Test]
    public void RootInitializationTimeoutRemainsFatalCauseDuringCancellation()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ETTask initialization = ETTask.Create();
        Exception? reportedFailure = null;
        int cleanupCount = 0;
        manager.ConfigureFatalLifecycle(exception => reportedFailure = exception, () => cleanupCount++);
        try
        {
            TestRootInit.CancellationThreadId = 0;
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "timeout", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return TestRootInit.LastCreatedRoot == root;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            // Invoke the registered timer callback without waiting a full minute in the suite.
            FieldInfo activeInitializationsField = typeof(RootManager).GetField("_activeInitializations",
                BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("RootManager active initializations were not found.");
            System.Collections.IDictionary activeInitializations =
                (System.Collections.IDictionary)activeInitializationsField.GetValue(manager)!;
            object initializationOperation = activeInitializations[root]
                ?? throw new InvalidOperationException("Root initialization timeout operation was not found.");
            MethodInfo timeoutCallback = initializationOperation.GetType().GetMethod("onTimeout",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Root initialization timeout callback was not found.");
            Task.Run(() => timeoutCallback.Invoke(null, new[] { initializationOperation })).GetAwaiter().GetResult();

            rootManagerEarlyUpdate(manager);

            Assert.That(manager.FatalException, Is.InstanceOf<Bliss.TaskTimeoutException>());
            Assert.That(reportedFailure, Is.SameAs(manager.FatalException));
            Assert.That(Assert.Throws<Bliss.TaskAbortedException>(() => create.GetAwaiter().GetResult()), Is.Not.Null);
            Assert.That(TestRootInit.CancellationThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(root.IsDisposed, Is.True);
            Assert.That(manager.FatalCleanupCompleted, Is.True);
            Assert.That(cleanupCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>Stopping drops newly routed internal messages and owner cleanup unregisters the Root.</summary>
    [Test]
    public void StoppingRejectsInternalMessagesAndUnregistersRoots()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        ProcessMessageManager messages = new ProcessMessageManager();
        registerSingleton.Invoke(messages, null);
        try
        {
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "stopping",
                useInitializationGate: false));
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            root.Scene.AddComponent<ProcessInnerMessageProxy>();

            manager.ReportFatal(new InvalidOperationException("stop dispatch."));
            EProcessMessageEnqueueResult enqueueResult = messages.Enqueue(new RootAddress(ROOT_ZONE, ROOT_ID),
                new ActorAddress(root.RootAddress), new PingMessage());
            List<ProcessMessageInfo> pendingMessages = new List<ProcessMessageInfo>();
            messages.Fetch(root.Id, pendingMessages, MAX_MESSAGES_PER_FETCH);

            Assert.That(enqueueResult, Is.EqualTo(EProcessMessageEnqueueResult.RejectedWhileStopping));
            Assert.That(pendingMessages, Is.Empty);

            rootManagerEarlyUpdate(manager);

            Assert.That(root.IsDisposed, Is.True);
            Assert.That(messages.CaptureAdmission(root.Id), Is.Null);
        }
        finally
        {
            manager.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>Each managed Root becomes ready only after its own initialization completes.</summary>
    [Test]
    public void ManagedRootsBecomeReadyIndependently()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask firstInitialization = ETTask.Create();
        ETTask secondInitialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = firstInitialization;
            ETTask<int> firstCreate = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "first", useInitializationGate: true);
            Root first = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return first.InitializationState == ERootInitializationState.Initializing;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            TestRootUpdateProbe firstProbe = first.Scene.AddChild<TestRootUpdateProbe>();
            TestRootInit.PendingInitialization = secondInitialization;
            ETTask<int> secondCreate = manager.Create(
                SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "second", useInitializationGate: true);
            Root second = manager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return second.InitializationState == ERootInitializationState.Initializing;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            TestRootUpdateProbe secondProbe = second.Scene.AddChild<TestRootUpdateProbe>();

            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            firstInitialization.SetResult();
            Assert.That(completeRootCreation(firstCreate), Is.EqualTo(FIRST_MANAGED_ROOT_ID));
            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));

            int firstUpdatesBefore = firstProbe.UpdateCount;
            earlyUpdate(first);
            update(first);
            earlyUpdate(second);
            update(second);
            Assert.That(firstProbe.UpdateCount, Is.EqualTo(firstUpdatesBefore + 1));
            Assert.That(secondProbe.UpdateCount, Is.Zero);
            secondInitialization.SetResult();
            Assert.That(completeRootCreation(secondCreate), Is.EqualTo(SECOND_MANAGED_ROOT_ID));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            int secondUpdatesBefore = secondProbe.UpdateCount;
            earlyUpdate(second);
            update(second);
            Assert.That(secondProbe.UpdateCount, Is.EqualTo(secondUpdatesBefore + 1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>Configured Roots initialize serially after Main is ready, without blocking its updates.</summary>
    /// <param name="initializationSucceeds">Whether the second configured Root succeeds.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void ConfiguredRootsInitializeAfterMainIsReady(bool initializationSucceeds)
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        Options options = new Options { Process = ROOT_ZONE };
        registerSingleton.Invoke(options, null);
        List<ServerScene> configuredScenes = ConfigManager.Instance.Tables.TbServerScene.DataList;
        ServerScene[] originalScenes = configuredScenes.ToArray();
        ETTask firstInitialization = ETTask.Create();
        ETTask secondInitialization = ETTask.Create();
        try
        {
            using System.Text.Json.JsonDocument firstConfig = System.Text.Json.JsonDocument.Parse(
                $"{{\"id\":{FIRST_MANAGED_ROOT_ID},\"Process\":{Options.Instance.Process},\"Zone\":{ROOT_ZONE},\"SceneType\":\"None\",\"Name\":\"first\",\"OuterPort\":0,\"RootSchedulingMode\":0,\"IsTest\":true}}");
            using System.Text.Json.JsonDocument secondConfig = System.Text.Json.JsonDocument.Parse(
                $"{{\"id\":{SECOND_MANAGED_ROOT_ID},\"Process\":{Options.Instance.Process},\"Zone\":{ROOT_ZONE},\"SceneType\":\"None\",\"Name\":\"second\",\"OuterPort\":0,\"RootSchedulingMode\":0,\"IsTest\":true}}");
            configuredScenes.Clear();
            configuredScenes.Add(new ServerScene(firstConfig.RootElement));
            configuredScenes.Add(new ServerScene(secondConfig.RootElement));
            completeRootCreation(manager.Create(ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "main",
                useInitializationGate: true));
            Root main = manager.Get(ROOT_ID);
            TestRootUpdateProbe mainProbe = main.Scene.AddChild<TestRootUpdateProbe>();

            TestRootInit.PendingInitialization = firstInitialization;
            ETTask startup = EventSystem.Instance.Invoke<Invoke_CreateConfiguredServerRoots, ETTask>(
                (long)ELogicSceneType.Main, new Invoke_CreateConfiguredServerRoots());
            Root first = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return first.InitializationState == ERootInitializationState.Initializing;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            Assert.That(main.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(manager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
            Assert.That(startup.IsCompleted, Is.False);
            TestRootUpdateProbe firstProbe = first.Scene.AddChild<TestRootUpdateProbe>();
            int mainUpdatesBefore = mainProbe.UpdateCount;
            earlyUpdate(main);
            update(main);
            earlyUpdate(first);
            update(first);
            Assert.That(mainProbe.UpdateCount, Is.EqualTo(mainUpdatesBefore + 1));
            Assert.That(firstProbe.UpdateCount, Is.Zero);

            TestRootInit.PendingInitialization = secondInitialization;
            firstInitialization.SetResult();
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                Root? next = manager.Get(SECOND_MANAGED_ROOT_ID);
                return next != null && next.InitializationState == ERootInitializationState.Initializing;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            Root second = manager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(first.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Initializing));
            Assert.That(startup.IsCompleted, Is.False);
            if (initializationSucceeds)
            {
                secondInitialization.SetResult();
                Assert.That(SpinWait.SpinUntil(() =>
                {
                    World.Instance.EarlyUpdate();
                    World.Instance.Update();
                    World.Instance.LateUpdate();
                    return startup.IsCompleted;
                }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
                startup.GetAwaiter().GetResult();
                Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            }
            else
            {
                InvalidOperationException failure = new InvalidOperationException("Configured Root initialization failed.");
                secondInitialization.SetException(failure);
                Assert.That(second.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
                Assert.That(main.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
                Assert.That(SpinWait.SpinUntil(() =>
                {
                    World.Instance.EarlyUpdate();
                    World.Instance.Update();
                    World.Instance.LateUpdate();
                    return startup.IsCompleted;
                }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
                Assert.That(Assert.Throws<InvalidOperationException>(() => startup.GetAwaiter().GetResult()),
                    Is.SameAs(failure));
            }
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            configuredScenes.Clear();
            configuredScenes.AddRange(originalScenes);
            manager.Dispose();
            options.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>A failed initialization stays closed even to previously allowlisted systems.</summary>
    [Test]
    public void FailedRootInitializationRemainsClosed()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "failed", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return root.InitializationState == ERootInitializationState.Initializing;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            root.Scene.GetComponent<RootInitializationGateComponent>().AllowSystem(typeof(TestRootUpdateProbeSystem));
            InvalidOperationException failure = new InvalidOperationException("initialization failed.");
            initialization.SetException(failure);

            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(root.Scene.GetComponent<RootInitializationGateComponent>(), Is.Not.Null);
            earlyUpdate(root);
            update(root);
            Assert.That(probe.UpdateCount, Is.Zero);
            rootManagerEarlyUpdate(manager);
            Assert.That(Assert.Throws<InvalidOperationException>(() => create.GetAwaiter().GetResult()), Is.SameAs(failure));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>A missing Server initialization handler leaves its Root failed and closed.</summary>
    [Test]
    public void MissingServerRootInitializerFailsClosed()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        try
        {
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.Client, "missing", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                if (root.InitializationState == ERootInitializationState.Failed)
                {
                    return true;
                }
                World.Instance.Update();
                World.Instance.LateUpdate();
                return root.InitializationState == ERootInitializationState.Failed;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(root.Scene.GetComponent<RootInitializationGateComponent>(), Is.Not.Null);
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            earlyUpdate(root);
            update(root);
            Assert.That(probe.UpdateCount, Is.Zero);
            rootManagerEarlyUpdate(manager);
            Assert.Catch(() => create.GetAwaiter().GetResult());
        }
        finally
        {
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>A failure during an allowed system stops its remaining entities immediately.</summary>
    [Test]
    public void RootFailureDuringAllowedUpdateStopsRemainingEntities()
    {
        int previousLogLevel = Log.LogLevel;
        Log.LogLevel = SUPPRESS_INFO_LOG_LEVEL;
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ETTask initialization = ETTask.Create();
        try
        {
            TestRootInit.PendingInitialization = initialization;
            ETTask<int> create = manager.Create(
                FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None, "failed", useInitializationGate: true);
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Assert.That(SpinWait.SpinUntil(() =>
            {
                World.Instance.EarlyUpdate();
                World.Instance.Update();
                World.Instance.LateUpdate();
                return root.InitializationState == ERootInitializationState.Initializing;
            }, TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True);
            TestRootUpdateProbe first = root.Scene.AddChild<TestRootUpdateProbe>();
            TestRootUpdateProbe second = root.Scene.AddChild<TestRootUpdateProbe>();
            first.InitializationToFail = initialization;
            root.Scene.GetComponent<RootInitializationGateComponent>().AllowSystem(typeof(TestRootUpdateProbeSystem));

            earlyUpdate(root);
            update(root);
            Assert.That(root.InitializationState, Is.EqualTo(ERootInitializationState.Failed));
            Assert.That(first.UpdateCount, Is.EqualTo(1));
            Assert.That(second.UpdateCount, Is.Zero);
            rootManagerEarlyUpdate(manager);
            Assert.Throws<InvalidOperationException>(() => create.GetAwaiter().GetResult());
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            manager.Dispose();
            Log.LogLevel = previousLogLevel;
        }
    }


    /// <summary>Awake and Destroy callbacks are not filtered by the initialization gate.</summary>
    [Test]
    public void RootInitializationGatePreservesMountAndDestroyCallbacks()
    {
        this.root.Scene.AddComponent<RootInitializationGateComponent>();
        TestRootLifecycleProbe probe = this.root.Scene.AddChild<TestRootLifecycleProbe>();
        Assert.That(probe.AwakeCount, Is.EqualTo(1));
        probe.Dispose();
        Assert.That(probe.DestroyCount, Is.EqualTo(1));
    }
}
