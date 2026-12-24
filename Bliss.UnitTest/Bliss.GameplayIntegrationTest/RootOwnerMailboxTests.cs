using System.Threading;
using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;
namespace Bliss.GameplayIntegrationTest;
/// <summary>Exercises explicit owner mailboxes and cross-owner top-level Root lifecycle requests.</summary>
[NonParallelizable]
public sealed class RootOwnerMailboxTests : MoverIntegrationTestBase
{
    private const int THIRD_MANAGED_ROOT_ID = 503;
    private sealed class CreateObservation
    {
        public ETTask<int>? request;
        public int completionCount;
        public int completionThreadId;
        public int result;
        public Exception? failure;
        public bool contextWasNull;
        public void observe(ETTask<int> task)
        {
            request = task;
            task.UnsafeOnCompleted(() =>
            {
                completionThreadId = Environment.CurrentManagedThreadId;
                contextWasNull = SynchronizationContext.Current == null;
                try
                {
                    result = task.GetAwaiter().GetResult();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
                Interlocked.Increment(ref completionCount);
            });
        }
    }
    private sealed class RemoveObservation
    {
        public ETTask? request;
        public int completionCount;
        public int completionThreadId;
        public Exception? failure;
        public bool contextWasNull;
        public void observe(ETTask task)
        {
            request = task;
            task.UnsafeOnCompleted(() =>
            {
                completionThreadId = Environment.CurrentManagedThreadId;
                contextWasNull = SynchronizationContext.Current == null;
                try
                {
                    task.GetAwaiter().GetResult();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
                Interlocked.Increment(ref completionCount);
            });
        }
    }
    /// <summary>A Dedicated Root owner requests MainThread Root creation and receives the id on its own owner thread.</summary>
    [Test]
    public void RequestCreateFromDedicatedOwnerCompletesOnCallerOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        int callerOwnerThreadId = 0;
        int targetInitThreadId = 0;
        CreateObservation observation = new CreateObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    ETTask<int> request = rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                        ELogicSceneType.None, nameof(RequestCreateFromDedicatedOwnerCompletesOnCallerOwner),
                        ERootSchedulingMode.MainThread, useInitializationGate: true);
                    observation.observe(request);
                }
                else if (root.Id == SECOND_MANAGED_ROOT_ID)
                {
                    targetInitThreadId = Environment.CurrentManagedThreadId;
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateFromDedicatedOwnerCompletesOnCallerOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(observation.request, Is.Not.Null);
            Assert.That(Volatile.Read(ref observation.completionCount), Is.Zero);
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.Null);
            Assert.That(observation.result, Is.EqualTo(SECOND_MANAGED_ROOT_ID));
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            Assert.That(targetInitThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Root target = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(target.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(target.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(hasChildRoot(rootManager.Get(FIRST_MANAGED_ROOT_ID), SECOND_MANAGED_ROOT_ID), Is.False);
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A Dedicated Root owner requests Dedicated Root removal and receives completion on its own owner thread.</summary>
    [Test]
    public void RequestRemoveFromDedicatedOwnerCompletesOnCallerOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        int callerOwnerThreadId = 0;
        RemoveObservation observation = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveFromDedicatedOwnerCompletesOnCallerOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    observation.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveFromDedicatedOwnerCompletesOnCallerOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0
                && rootManager.Get(SECOND_MANAGED_ROOT_ID) == null, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.Null);
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>Stopping a caller before manager claim cancels its create wait and starts no Root.</summary>
    [Test]
    public void RequestCreateCancelledBeforeClaimDoesNotStart()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        int targetInitCount = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        CreateObservation observation = new CreateObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    callerContext = SynchronizationContext.Current;
                }
                else if (root.Id == SECOND_MANAGED_ROOT_ID)
                {
                    targetInitCount++;
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateCancelledBeforeClaimDoesNotStart),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                    ELogicSceneType.None, nameof(RequestCreateCancelledBeforeClaimDoesNotStart),
                    ERootSchedulingMode.MainThread, useInitializationGate: true));
                posted.Set();
            }, null);
            pumpFrame();
            Assert.That(posted.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The dedicated owner did not submit the create request.");
            Assert.That(observation.completionCount, Is.Zero, "The request must remain unclaimed until the manager pumps.");
            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(observation.failure, Is.TypeOf<TaskAbortedException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            pumpFrame();
            pumpFrame();
            pumpFrame();
            Assert.That(targetInitCount, Is.Zero);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>Stopping a caller before manager claim cancels its remove wait and leaves the target Root untouched.</summary>
    [Test]
    public void RequestRemoveCancelledBeforeClaimDoesNotStart()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        RemoveObservation observation = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveCancelledBeforeClaimDoesNotStart),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    callerContext = SynchronizationContext.Current;
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveCancelledBeforeClaimDoesNotStart),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Root target = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
                posted.Set();
            }, null);
            pumpFrame();
            Assert.That(posted.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The dedicated owner did not submit the remove request.");
            Assert.That(observation.completionCount, Is.Zero);
            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(observation.failure, Is.TypeOf<TaskAbortedException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            pumpFrame();
            pumpFrame();
            pumpFrame();
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.SameAs(target));
            Assert.That(target.IsDisposed, Is.False);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A claimed create continues after caller stop and delivers no late result to the closed caller mailbox.</summary>
    [Test]
    public void RequestCreateClaimedBeforeCallerStopsStillCompletesRoot()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        using ManualResetEventSlim releaseTarget = new ManualResetEventSlim();
        CreateObservation observation = new CreateObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    callerContext = SynchronizationContext.Current;
                }
                else if (root.Id == SECOND_MANAGED_ROOT_ID)
                {
                    releaseTarget.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS * 2));
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateClaimedBeforeCallerStopsStillCompletesRoot),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                    ELogicSceneType.None, nameof(RequestCreateClaimedBeforeCallerStopsStillCompletesRoot),
                    ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
                posted.Set();
            }, null);
            pumpFrame();
            Assert.That(posted.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The dedicated owner did not submit the create request.");
            Assert.That(observation.completionCount, Is.Zero);
            World.Instance.EarlyUpdate();
            Assert.That(observation.completionCount, Is.Zero, "The manager must have claimed the request without completing the caller wait.");
            pumpUntil(() => rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);
            RemoveObservation callerRemoval = new RemoveObservation();
            callerRemoval.observe(rootManager.RequestRemove(FIRST_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref callerRemoval.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(callerRemoval.failure, Is.Null);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(observation.failure, Is.TypeOf<TaskAbortedException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            releaseTarget.Set();
            pumpUntil(() => rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Ready, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A claimed removal continues after caller stop and completes the target cleanup.</summary>
    [Test]
    public void RequestRemoveClaimedBeforeCallerStopsStillRemovesRoot()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        RemoveObservation observation = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveClaimedBeforeCallerStopsStillRemovesRoot),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    callerContext = SynchronizationContext.Current;
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveClaimedBeforeCallerStopsStillRemovesRoot),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
                posted.Set();
            }, null);
            pumpFrame();
            Assert.That(posted.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The dedicated owner did not submit the remove request.");
            Assert.That(observation.completionCount, Is.Zero);
            World.Instance.EarlyUpdate();
            Assert.That(observation.completionCount, Is.Zero,
                "The manager must have claimed the request without completing the caller wait.");
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Not.Null);
            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(observation.failure, Is.TypeOf<TaskAbortedException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            pumpUntil(() => rootManager.Get(SECOND_MANAGED_ROOT_ID) == null, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A Dedicated Root can request its own removal; the owner mailbox cancels its wait while cleanup continues.</summary>
    [Test]
    public void RequestRemoveSelfFromDedicatedOwnerCancelsWaitAndStillCleansUp()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        RemoveObservation observation = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = async root =>
            {
                callerOwnerThreadId = Environment.CurrentManagedThreadId;
                callerContext = SynchronizationContext.Current;
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveSelfFromDedicatedOwnerCancelsWaitAndStillCleansUp),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestRemove(FIRST_MANAGED_ROOT_ID));
                posted.Set();
            }, null);
            pumpUntil(() => rootManager.Get(FIRST_MANAGED_ROOT_ID) == null, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(posted.IsSet, Is.True);
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(observation.failure, Is.TypeOf<TaskAbortedException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A thread without a registered owner mailbox cannot enqueue top-level lifecycle requests.</summary>
    [Test]
    public void RequestFromThreadWithoutOwnerMailboxRejectsBeforeEnqueue()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        try
        {
            Exception? removeFailure = null;
            Exception? createFailure = null;
            Task.Run(() =>
            {
                try
                {
                    rootManager.RequestRemove(ROOT_ID);
                }
                catch (Exception exception)
                {
                    removeFailure = exception;
                }
                try
                {
                    rootManager.RequestCreate(ROOT_ZONE, ELogicSceneType.None, "no-mailbox",
                        ERootSchedulingMode.MainThread, false);
                }
                catch (Exception exception)
                {
                    createFailure = exception;
                }
            }).GetAwaiter().GetResult();
            Assert.That(removeFailure, Is.TypeOf<InvalidOperationException>());
            Assert.That(createFailure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
        }
    }
    /// <summary>Requesting removal of an unknown Root faults the caller-owned task with InvalidOperationException.</summary>
    [Test]
    public void RequestRemoveMissingRootFailsOnCallerOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        RemoveObservation observation = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            observation.observe(rootManager.RequestRemove(ROOT_ID));
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A second removal request for an in-flight Root fails while the first removal still completes.</summary>
    [Test]
    public void ConcurrentRequestRemoveOfSameRootRejectsTheLaterRequest()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        RemoveObservation first = new RemoveObservation();
        RemoveObservation second = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ConcurrentRequestRemoveOfSameRootRejectsTheLaterRequest),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            first.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            second.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref first.completionCount) != 0
                && Volatile.Read(ref second.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(first.failure, Is.Null);
            Assert.That(second.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
            Assert.That(first.completionCount, Is.EqualTo(1));
            Assert.That(second.completionCount, Is.EqualTo(1));
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A manager-owner request uses the owner mailbox without a SynchronizationContext and ignores unknown or duplicate result ids.</summary>
    [Test]
    public void RequestCreateFromManagerOwnerUsesMailboxAndIgnoresUnknownAndDuplicateResults()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        CreateObservation observation = new CreateObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            SynchronizationContext.SetSynchronizationContext(null);
            observation.observe(rootManager.RequestCreate(ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateFromManagerOwnerUsesMailboxAndIgnoresUnknownAndDuplicateResults),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            long requestId = getLifecycleRequestIdCounter(rootManager);
            postLifecycleResult(rootManager, long.MaxValue);
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.Null);
            Assert.That(observation.contextWasNull, Is.True);
            Assert.That(observation.completionThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(observation.result, Is.GreaterThan(0));
            Assert.That(rootManager.Get(observation.result)?.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            postLifecycleResult(rootManager, requestId);
            pumpFrame();
            pumpFrame();
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>Invalid Requests fail synchronously without consuming a lifecycle id; a duplicate id faults the owner-local task.</summary>
    [Test]
    public void RequestCreateValidatesArgumentsAndDuplicateIdWithoutDisturbingState()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            long before = getLifecycleRequestIdCounter(rootManager);
            Assert.Throws<ArgumentOutOfRangeException>(() => rootManager.RequestCreate(ROOT_ZONE,
                ELogicSceneType.None, "bad-mode", (ERootSchedulingMode)999, false));
            Assert.Throws<ArgumentException>(() => rootManager.RequestCreate(ROOT_ZONE, ELogicSceneType.None,
                "no-gate", ERootSchedulingMode.DedicatedThread, useInitializationGate: false));
            Assert.That(getLifecycleRequestIdCounter(rootManager), Is.EqualTo(before));
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateValidatesArgumentsAndDuplicateIdWithoutDisturbingState),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            Root existing = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            CreateObservation observation = new CreateObservation();
            observation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(RequestCreateValidatesArgumentsAndDuplicateIdWithoutDisturbingState),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.SameAs(existing));
            Assert.That(existing.IsDisposed, Is.False);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A RequestCreate initialization failure reaches the caller-owned task with the original exception.</summary>
    [Test]
    public void RequestCreateInitFailureReturnsSameExceptionToCallerOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        InvalidOperationException expected = new InvalidOperationException("requested initialization failed.");
        TestRootInit.CustomInitialization = _ => throw expected;
        try
        {
            Log.Logger = new RecordingLogger();
            CreateObservation observation = new CreateObservation();
            observation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                ELogicSceneType.None, nameof(RequestCreateInitFailureReturnsSameExceptionToCallerOwner),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.SameAs(expected));
            Assert.That(observation.completionThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(rootManager.FatalException, Is.SameAs(expected));
            Assert.That(rootManager.IsStopping, Is.True);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }
    /// <summary>After manager claim but before target initialization starts, stopping the caller cancels only its wait.</summary>
    [Test]
    public void RequestCreateClaimedBeforeTargetStartsStillCreatesRoot()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        CreateObservation observation = new CreateObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    callerContext = SynchronizationContext.Current;
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateClaimedBeforeTargetStartsStillCreatesRoot),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                    ELogicSceneType.None, nameof(RequestCreateClaimedBeforeTargetStartsStillCreatesRoot),
                    ERootSchedulingMode.MainThread, useInitializationGate: true));
                posted.Set();
            }, null);
            pumpFrame();
            Assert.That(posted.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The dedicated owner did not submit the create request.");
            World.Instance.EarlyUpdate();
            Assert.That(observation.completionCount, Is.Zero);
            Root target = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(target, Is.Not.Null);
            Assert.That(target.InitializationState, Is.EqualTo(ERootInitializationState.Unmanaged));
            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(observation.failure, Is.TypeOf<TaskAbortedException>());
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            pumpUntil(() => rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Ready, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.completionCount, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }
    /// <summary>A queued or claimed RequestRemove still succeeds when legacy Remove removes the same Root first.</summary>
    [Test]
    public void RequestRemoveInterleavesWithLegacyRemoveWithoutFault()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveInterleavesWithLegacyRemoveWithoutFault),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            RemoveObservation queued = new RemoveObservation();
            queued.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            rootManager.Remove(SECOND_MANAGED_ROOT_ID);
            pumpUntil(() => Volatile.Read(ref queued.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(queued.failure, Is.Null);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);

            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveInterleavesWithLegacyRemoveWithoutFault),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            RemoveObservation claimed = new RemoveObservation();
            claimed.observe(rootManager.RequestRemove(FIRST_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            rootManager.Remove(FIRST_MANAGED_ROOT_ID);
            pumpUntil(() => Volatile.Read(ref claimed.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(claimed.failure, Is.Null);
            Assert.That(rootManager.Get(FIRST_MANAGED_ROOT_ID), Is.Null);

            completeRootCreation(rootManager.Create(THIRD_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveInterleavesWithLegacyRemoveWithoutFault),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            RemoveObservation retirementCompleted = new RemoveObservation();
            retirementCompleted.observe(rootManager.RequestRemove(THIRD_MANAGED_ROOT_ID));
            rootManager.Remove(THIRD_MANAGED_ROOT_ID);
            World.Instance.LateUpdate();
            pumpUntil(() => Volatile.Read(ref retirementCompleted.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(retirementCompleted.failure, Is.Null);
            Assert.That(rootManager.Get(THIRD_MANAGED_ROOT_ID), Is.Null);

            completeRootCreation(rootManager.Create(THIRD_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveInterleavesWithLegacyRemoveWithoutFault),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            RemoveObservation replacementRequest = new RemoveObservation();
            replacementRequest.observe(rootManager.RequestRemove(THIRD_MANAGED_ROOT_ID));
            rootManager.Remove(THIRD_MANAGED_ROOT_ID);
            World.Instance.LateUpdate();
            ETTask<int> recreate = rootManager.Create(THIRD_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveInterleavesWithLegacyRemoveWithoutFault),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            Assert.That(completeRootCreation(recreate), Is.EqualTo(THIRD_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref replacementRequest.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(replacementRequest.failure, Is.Null);
            Root replacementRoot = rootManager.Get(THIRD_MANAGED_ROOT_ID);
            Assert.That(replacementRoot, Is.Not.Null);
            Assert.That(replacementRoot.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(replacementRoot.IsDisposed, Is.False);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A RequestRemove for an absent id must not remove a Root created before the request is processed.</summary>
    [Test]
    public void RequestRemoveForAbsentIdDoesNotRemoveRootCreatedBeforePump()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            RemoveObservation missing = new RemoveObservation();
            missing.observe(rootManager.RequestRemove(THIRD_MANAGED_ROOT_ID));
            ETTask<int> create = rootManager.Create(THIRD_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveForAbsentIdDoesNotRemoveRootCreatedBeforePump),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            Assert.That(completeRootCreation(create), Is.EqualTo(THIRD_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref missing.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(missing.failure, Is.TypeOf<InvalidOperationException>());
            Root created = rootManager.Get(THIRD_MANAGED_ROOT_ID);
            Assert.That(created, Is.Not.Null);
            Assert.That(created.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(created.IsDisposed, Is.False);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A RequestRemove issued while an id awaits retirement faults as a missing Root.</summary>
    [Test]
    public void RequestRemoveAfterLegacyRemovalBeforeRetirementFaults()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveAfterLegacyRemovalBeforeRetirementFaults),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            rootManager.Remove(SECOND_MANAGED_ROOT_ID);
            RemoveObservation retirementWindow = new RemoveObservation();
            retirementWindow.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref retirementWindow.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(retirementWindow.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A Dedicated owner receives the original initialization exception after a requested Root's Init fails.</summary>
    [Test]
    public void RequestCreateInitFailureReachesDedicatedCallerOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext? callerContext = null;
        int callerOwnerThreadId = 0;
        using ManualResetEventSlim posted = new ManualResetEventSlim();
        CreateObservation observation = new CreateObservation();
        InvalidOperationException expected = new InvalidOperationException("requested initialization failed.");
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.CustomInitialization = async root =>
            {
                if (root.Id == FIRST_MANAGED_ROOT_ID)
                {
                    callerOwnerThreadId = Environment.CurrentManagedThreadId;
                    callerContext = SynchronizationContext.Current;
                    await ETTask.CompletedTask;
                    return;
                }
                if (root.Id == SECOND_MANAGED_ROOT_ID)
                {
                    throw expected;
                }
                await ETTask.CompletedTask;
            };
            completeRootCreation(rootManager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateInitFailureReachesDedicatedCallerOwner),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            Assert.That(callerContext, Is.Not.Null);
            callerContext!.Post(_ =>
            {
                observation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                    ELogicSceneType.None, nameof(RequestCreateInitFailureReachesDedicatedCallerOwner),
                    ERootSchedulingMode.MainThread, useInitializationGate: true));
                posted.Set();
            }, null);
            pumpFrame();
            Assert.That(posted.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The dedicated owner did not submit the create request.");
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.SameAs(expected));
            Assert.That(observation.completionThreadId, Is.EqualTo(callerOwnerThreadId));
            Assert.That(rootManager.FatalException, Is.SameAs(expected));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            rootManager.Dispose();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Log.Logger = previousLogger;
        }
    }

    /// <summary>The manager keeps processing envelopes while a Dedicated worker is held inside Update before it can exit.</summary>
    [Test]
    public void RequestRemoveDoesNotBlockManagerMailboxWhileWorkerExitIsHeld()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        using ManualResetEventSlim updateEntered = new ManualResetEventSlim();
        using ManualResetEventSlim releaseUpdate = new ManualResetEventSlim();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveDoesNotBlockManagerMailboxWhileWorkerExitIsHeld),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            completeRootCreation(rootManager.Create(THIRD_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveDoesNotBlockManagerMailboxWhileWorkerExitIsHeld),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            Root target = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            TestRootUpdateProbe probe = target.Scene.AddChild<TestRootUpdateProbe>();
            probe.OnUpdate = () =>
            {
                updateEntered.Set();
                releaseUpdate.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS * 2));
            };
            pumpUntil(() => updateEntered.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            RemoveObservation removal = new RemoveObservation();
            removal.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            Assert.That(removal.completionCount, Is.Zero);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Not.Null);
            RemoveObservation sideRemoval = new RemoveObservation();
            sideRemoval.observe(rootManager.RequestRemove(THIRD_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            Assert.That(sideRemoval.completionCount, Is.EqualTo(1));
            Assert.That(sideRemoval.failure, Is.Null);
            Assert.That(rootManager.Get(THIRD_MANAGED_ROOT_ID), Is.Null);
            Assert.That(removal.completionCount, Is.Zero);
            releaseUpdate.Set();
            pumpUntil(() => Volatile.Read(ref removal.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(removal.failure, Is.Null);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            releaseUpdate.Set();
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>RequestRemove of a MainThread Root completes on the manager owner and retires it.</summary>
    [Test]
    public void RequestRemoveMainThreadTargetCompletesOnCallerOwner()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        RemoveObservation observation = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveMainThreadTargetCompletesOnCallerOwner),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            observation.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref observation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(observation.failure, Is.Null);
            Assert.That(observation.completionThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(observation.completionCount, Is.EqualTo(1));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>The manager keeps processing envelopes while a Dedicated worker is held before its first mailbox pump.</summary>
    [Test]
    public void RequestCreateDoesNotBlockManagerMailboxWhileDedicatedWorkerStartIsHeld()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        using ManualResetEventSlim workerEntered = new ManualResetEventSlim();
        using ManualResetEventSlim releaseWorker = new ManualResetEventSlim();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(THIRD_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateDoesNotBlockManagerMailboxWhileDedicatedWorkerStartIsHeld),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            setDedicatedOwnerStartHook(() =>
            {
                workerEntered.Set();
                releaseWorker.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS * 2));
            });
            CreateObservation creation = new CreateObservation();
            creation.observe(rootManager.RequestCreate(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestCreateDoesNotBlockManagerMailboxWhileDedicatedWorkerStartIsHeld),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            World.Instance.EarlyUpdate();
            Assert.That(workerEntered.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated owner thread did not reach its start gate.");
            Assert.That(creation.completionCount, Is.Zero);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState,
                Is.EqualTo(ERootInitializationState.Unmanaged));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID)?.SchedulingMode,
                Is.EqualTo(ERootSchedulingMode.MainThread));
            RemoveObservation creatingRemoval = new RemoveObservation();
            creatingRemoval.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            Assert.That(creatingRemoval.completionCount, Is.EqualTo(1));
            Assert.That(creatingRemoval.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(creation.completionCount, Is.Zero);
            RemoveObservation sideRemoval = new RemoveObservation();
            sideRemoval.observe(rootManager.RequestRemove(THIRD_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            Assert.That(sideRemoval.completionCount, Is.EqualTo(1));
            Assert.That(sideRemoval.failure, Is.Null);
            Assert.That(rootManager.Get(THIRD_MANAGED_ROOT_ID), Is.Null);
            Assert.That(creation.completionCount, Is.Zero);
            releaseWorker.Set();
            pumpUntil(() => Volatile.Read(ref creation.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(creation.failure, Is.Null);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState,
                Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID)?.SchedulingMode,
                Is.EqualTo(ERootSchedulingMode.DedicatedThread));
        }
        finally
        {
            releaseWorker.Set();
            setDedicatedOwnerStartHook(null);
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A claimed RequestRemove must not retire a same-id Root created after legacy removal.</summary>
    [Test]
    public void RequestRemoveClaimedBeforeLegacyRemoveLeavesRecreatedRootReady()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveClaimedBeforeLegacyRemoveLeavesRecreatedRootReady),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            RemoveObservation original = new RemoveObservation();
            original.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            Assert.That(original.completionCount, Is.Zero);
            rootManager.Remove(SECOND_MANAGED_ROOT_ID);
            World.Instance.LateUpdate();
            Assert.That(completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE,
                    ELogicSceneType.None, nameof(RequestRemoveClaimedBeforeLegacyRemoveLeavesRecreatedRootReady),
                    ERootSchedulingMode.MainThread, useInitializationGate: true)),
                Is.EqualTo(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref original.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(original.failure, Is.Null);
            Root replacement = rootManager.Get(SECOND_MANAGED_ROOT_ID);
            Assert.That(replacement, Is.Not.Null);
            Assert.That(replacement.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(replacement.IsDisposed, Is.False);
            RemoveObservation followUp = new RemoveObservation();
            followUp.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref followUp.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(followUp.failure, Is.Null);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Two RequestRemove calls for one ready MainThread Root fault the later request.</summary>
    [Test]
    public void ConcurrentRequestRemoveOfMainThreadRootRejectsTheLaterRequest()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        RemoveObservation first = new RemoveObservation();
        RemoveObservation second = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(ConcurrentRequestRemoveOfMainThreadRootRejectsTheLaterRequest),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            first.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            second.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref first.completionCount) != 0
                && Volatile.Read(ref second.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(first.failure, Is.Null);
            Assert.That(second.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A RequestRemove queued after RootDisposed for the same ready Dedicated Root rejects the late duplicate.</summary>
    [Test]
    public void RequestRemoveForDedicatedRootQueuedAfterRootDisposedRejectsLaterRequest()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        RemoveObservation first = new RemoveObservation();
        RemoveObservation second = new RemoveObservation();
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveForDedicatedRootQueuedAfterRootDisposedRejectsLaterRequest),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            first.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            World.Instance.EarlyUpdate();
            Assert.That(first.completionCount, Is.Zero);
            Assert.That(SpinWait.SpinUntil(() => getManagerMailboxInboxCount(rootManager) > 0,
                TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated worker did not queue its RootDisposed envelope before the timeout.");
            second.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref first.completionCount) != 0
                && Volatile.Read(ref second.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(first.failure, Is.Null);
            Assert.That(second.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID), Is.Null);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A RequestRemove is rejected while its Root is still being created and the original creation continues.</summary>
    [Test]
    public void RequestRemoveWhileRootCreationIsInProgressFaultsWithoutStoppingCreate()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        ETTask pendingCreation = ETTask.Create();
        try
        {
            Log.Logger = new RecordingLogger();
            TestRootInit.PendingInitialization = pendingCreation;
            ETTask<int> create = rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RequestRemoveWhileRootCreationIsInProgressFaultsWithoutStoppingCreate),
                ERootSchedulingMode.MainThread, useInitializationGate: true);
            pumpUntil(() => rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState
                == ERootInitializationState.Initializing, MESSAGE_TEST_TIMEOUT_SECONDS);
            RemoveObservation removal = new RemoveObservation();
            removal.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            pumpUntil(() => Volatile.Read(ref removal.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(removal.failure, Is.TypeOf<InvalidOperationException>());
            Assert.That(getActiveRemovalClaimCount(rootManager), Is.Zero);
            Assert.That(create.IsCompleted, Is.False);
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState,
                Is.EqualTo(ERootInitializationState.Initializing));
            pendingCreation.SetResult();
            Assert.That(completeRootCreation(create), Is.EqualTo(SECOND_MANAGED_ROOT_ID));
            Assert.That(rootManager.Get(SECOND_MANAGED_ROOT_ID)?.InitializationState,
                Is.EqualTo(ERootInitializationState.Ready));
        }
        finally
        {
            TestRootInit.PendingInitialization = null;
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>The in-flight RequestRemove claim exists only while the request is pending and is released when it settles.</summary>
    [Test]
    public void RemovalClaimIsReleasedAfterRequestSettles()
    {
        RootManager rootManager = new RootManager();
        rootManager.Init();
        registerSingleton.Invoke(rootManager, null);
        ILogger previousLogger = Log.Logger;
        try
        {
            Log.Logger = new RecordingLogger();
            completeRootCreation(rootManager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(RemovalClaimIsReleasedAfterRequestSettles),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            RemoveObservation removal = new RemoveObservation();
            removal.observe(rootManager.RequestRemove(SECOND_MANAGED_ROOT_ID));
            Assert.That(getActiveRemovalClaimCount(rootManager), Is.EqualTo(1));
            pumpUntil(() => Volatile.Read(ref removal.completionCount) != 0, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(removal.failure, Is.Null);
            Assert.That(getActiveRemovalClaimCount(rootManager), Is.Zero);
        }
        finally
        {
            rootManager.Dispose();
            Log.Logger = previousLogger;
        }
    }

}
