using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using ET;

namespace Bliss
{
    public class RootManager : Singleton<RootManager>, ISingletonInit
    {
        private const int ROOT_INITIALIZATION_TIMEOUT_SECONDS = 60;

        /// <summary>The absolute maximum time allowed for a gated Root to initialize.</summary>
        public const int ROOT_INITIALIZATION_TIMEOUT_MILLISECONDS =
            ROOT_INITIALIZATION_TIMEOUT_SECONDS * 1000;

        /// <summary>The owner-thread grace period after cooperative fatal cancellation is requested.</summary>
        public const int FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS = 1000;

        /// <summary>The absolute process-level deadline for fatal cleanup.</summary>
        public const int FATAL_CLEANUP_DEADLINE_MILLISECONDS = 5000;

        /// <summary>
        /// Root ID -> Child Root
        /// </summary>
        private ConcurrentDictionary<int, Root> _children = new ConcurrentDictionary<int, Root>();

        // IDs remain reserved until their scheduler has removed all queued references.
        private readonly HashSet<int> _retiredRootIds = new HashSet<int>();
        
        /// <summary>
        /// Queued Root ID For Update
        /// </summary>
        private Queue<int> _updateQueue = new Queue<int>();
        
        /// <summary>
        /// Queued Root ID for add to child
        /// </summary>
        private ConcurrentQueue<int> _addQueue = new ConcurrentQueue<int>();

        // Keys are Roots still initializing; values own their cancellation tokens and timeout timers.
        private readonly Dictionary<Root, RootInitializationOperation> _activeInitializations =
            new Dictionary<Root, RootInitializationOperation>();

        // Request ID -> owner-local Root initialization completion.
        private readonly Dictionary<long, ETTask> _pendingRootCreations = new Dictionary<long, ETTask>();
        private long _nextRootCreationRequestId;

        private Action<Exception> _fatalFailureHandler;
        private Action _fatalCleanupHandler;
        private Exception _fatalException;
        private RootShutdownResult _shutdownResult;
        private readonly List<Action> _sharedDependencyReleaseCallbacks = new List<Action>();
        private readonly HashSet<long> _claimedLifecycleRequests = new HashSet<long>();
        private readonly object _fatalStateLock = new object();
        private int _isStopping;
        private int _fatalCancellationRequested;
        private long _fatalCancellationRequestedTimestamp;
        private int _fatalCancellationGraceWarningLogged;
        private int _fatalCleanupCompleted;
        private int _ownerThreadId;
        //private readonly ConcurrentQueue<Action> _ownerActions = new ConcurrentQueue<Action>();
        private readonly Dictionary<ERootSchedulingMode, IRootScheduler> _rootSchedulers =
            new Dictionary<ERootSchedulingMode, IRootScheduler>();
        private readonly object _schedulingLock = new object();
        private RootSynchronizationContext _synchronizationContext = new RootSynchronizationContext();
        private RootOwnerMailbox _managerMailbox;
        // Owner thread id -> that owner's mailbox.
        private readonly ConcurrentDictionary<int, RootOwnerMailbox> _ownerMailboxes =
            new ConcurrentDictionary<int, RootOwnerMailbox>();
        // Root id -> the removal request RootManager currently holds for it.
        private readonly Dictionary<int, RootLifecycleRequestRecord> _removalRequests =
            new Dictionary<int, RootLifecycleRequestRecord>();
        private long _nextLifecycleRequestId;
        private long _nextRootRegistrationToken;
        // Root id -> token of the currently registered Root; removed when that Root retires.
        private readonly ConcurrentDictionary<int, long> _rootRegistrationTokens =
            new ConcurrentDictionary<int, long>();
        // Root ids whose CreateRoot call has not completed yet; removal requests are rejected for them.
        private readonly HashSet<int> _creatingRoots = new HashSet<int>();
        // Registration token -> in-flight RequestRemove request id. One request owns a token until it settles.
        private readonly ConcurrentDictionary<long, long> _activeRemovalClaims =
            new ConcurrentDictionary<long, long>();
        
        private int idGenerator = 10000000;
        
        /// <summary>Captures the thread that owns Root updates and fatal cleanup.</summary>
        public void Init()
        {
            _ownerThreadId = Environment.CurrentManagedThreadId;
            _managerMailbox = new RootOwnerMailbox(_ownerThreadId);
            _ownerMailboxes[_ownerThreadId] = _managerMailbox;
            _rootSchedulers.Add(ERootSchedulingMode.MainThread,
                RootSchedulerFactory.Create(this, ERootSchedulingMode.MainThread, _ownerThreadId, ReportFatal));
            _rootSchedulers.Add(ERootSchedulingMode.DedicatedThread,
                RootSchedulerFactory.Create(this ,ERootSchedulingMode.DedicatedThread, _ownerThreadId, ReportFatal));
        }

        /// <summary>Whether the manager has irreversibly stopped normal Root work.</summary>
        public bool IsStopping => Volatile.Read(ref _isStopping) != 0;

        /// <summary>The first fatal failure reported by this manager.</summary>
        public Exception FatalException => Volatile.Read(ref _fatalException);

        /// <summary>Whether owner-thread fatal cleanup completed.</summary>
        public bool FatalCleanupCompleted => Volatile.Read(ref _fatalCleanupCompleted) != 0;

        /// <summary>Runs a short publication action atomically with respect to fatal state transitions.</summary>
        /// <param name="action">The action to run while the manager is not stopping.</param>
        /// <returns>True when the action ran; otherwise, the manager was already stopping.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="action"/> is null.</exception>
        public bool TryRunIfNotStopping(Action action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }
            lock (_fatalStateLock)
            {
                if (IsStopping)
                {
                    return false;
                }

                action();
                return true;
            }
        }

        /// <summary>Whether cooperative cancellation has exceeded its one-second grace period.</summary>
        public bool FatalCancellationGraceExpired
        {
            get
            {
                long timestamp = Volatile.Read(ref _fatalCancellationRequestedTimestamp);
                return timestamp != 0 && TimeSpan.FromSeconds(
                    (double)(Stopwatch.GetTimestamp() - timestamp) / Stopwatch.Frequency)
                    >= TimeSpan.FromMilliseconds(FATAL_CANCELLATION_GRACE_PERIOD_MILLISECONDS);
            }
        }

        /// <summary>Configures process-level fatal reporting and cleanup completion callbacks.</summary>
        /// <param name="fatalFailureHandler">Called once with the first fatal exception.</param>
        /// <param name="fatalCleanupHandler">Called after owner-thread cleanup has completed.</param>
        /// <exception cref="ArgumentNullException">A callback is null.</exception>
        /// <exception cref="InvalidOperationException">Roots have already been created or a lifecycle is configured.</exception>
        public void ConfigureFatalLifecycle(Action<Exception> fatalFailureHandler, Action fatalCleanupHandler)
        {
            if (fatalFailureHandler == null)
            {
                throw new ArgumentNullException(nameof(fatalFailureHandler));
            }
            if (fatalCleanupHandler == null)
            {
                throw new ArgumentNullException(nameof(fatalCleanupHandler));
            }
            if (getRootsSnapshot().Length != 0 || _fatalFailureHandler != null)
            {
                throw new InvalidOperationException("Fatal lifecycle callbacks must be configured before Root creation.");
            }

            _fatalFailureHandler = fatalFailureHandler;
            _fatalCleanupHandler = fatalCleanupHandler;
        }

        /// <summary>Registers a callback that releases a shared dependency after every Root owner has exited.</summary>
        /// <param name="release">The callback that releases the dependency; called at most once on a successful shutdown.</param>
        /// <exception cref="ArgumentNullException"><paramref name="release"/> is null.</exception>
        /// <exception cref="InvalidOperationException">Shutdown has already begun.</exception>
        public void RegisterSharedDependencyRelease(Action release)
        {
            if (release == null)
            {
                throw new ArgumentNullException(nameof(release));
            }
            lock (_fatalStateLock)
            {
                if (IsStopping)
                {
                    throw new InvalidOperationException(
                        "Shared dependency releases must be registered before Root shutdown begins.");
                }
                _sharedDependencyReleaseCallbacks.Add(release);
            }
        }

        /// <summary>Requests irreversible fatal stopping while preserving the first failure.</summary>
        /// <param name="exception">The fatal cause.</param>
        /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
        public void ReportFatal(Exception exception)
        {
            if (exception == null)
            {
                throw new ArgumentNullException(nameof(exception));
            }
            lock (_fatalStateLock)
            {
                if (_shutdownResult != null && _shutdownResult.Succeeded)
                {
                    Log.Error($"Late fatal report after successful Root shutdown: {exception}");
                    return;
                }
                if (FatalException != null)
                {
                    return;
                }

                Volatile.Write(ref _fatalException, exception);
                ProcessMessageManager.Instance?.StopAcceptingMessages();
                Volatile.Write(ref _isStopping, 1);
            }

            _fatalFailureHandler?.Invoke(exception);
        }

        /// <summary>Stops all Roots on the manager owner against one shared five-second deadline.</summary>
        /// <returns>The terminal shutdown result; the same result is returned by repeated calls.</returns>
        /// <exception cref="InvalidOperationException">Called from another thread.</exception>
        public RootShutdownResult Shutdown()
        {
            AssertOwnerThread();
            lock (_fatalStateLock)
            {
                if (_shutdownResult != null)
                {
                    return _shutdownResult;
                }
                if (FatalException != null)
                {
                    _shutdownResult = RootShutdownResult.failed(FatalException);
                    return _shutdownResult;
                }

                Volatile.Write(ref _isStopping, 1);
                ProcessMessageManager.Instance?.StopAcceptingMessages();
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                // Keep pumping the manager owner so already claimed lifecycle work can settle.
                while (true)
                {
                    pumpShutdownOwner();
                    if (FatalException != null)
                    {
                        return failShutdown(FatalException);
                    }
                    if (stopwatch.ElapsedMilliseconds >= FATAL_CLEANUP_DEADLINE_MILLISECONDS)
                    {
                        return failShutdownTimeout();
                    }
                    if (!hasInFlightLifecycleWork())
                    {
                        break;
                    }
                    Thread.Sleep(1);
                }

                List<IRootScheduler> schedulers;
                lock (_schedulingLock)
                {
                    schedulers = new List<IRootScheduler>(_rootSchedulers.Values);
                }
                foreach (IRootScheduler scheduler in schedulers)
                {
                    scheduler.StopAll();
                }

                // Join is polled at zero timeout; no blocking JoinAll may stall the manager mailbox.
                while (true)
                {
                    pumpShutdownOwner();
                    if (FatalException != null)
                    {
                        return failShutdown(FatalException);
                    }

                    bool allJoined = true;
                    foreach (IRootScheduler scheduler in schedulers)
                    {
                        if (!scheduler.JoinAll(0))
                        {
                            allJoined = false;
                        }
                    }
                    if (stopwatch.ElapsedMilliseconds >= FATAL_CLEANUP_DEADLINE_MILLISECONDS)
                    {
                        return failShutdownTimeout();
                    }
                    if (allJoined)
                    {
                        break;
                    }
                    Thread.Sleep(1);
                }

                pumpShutdownOwner();
                if (FatalException != null)
                {
                    return failShutdown(FatalException);
                }

                List<Exception> cleanupFailures = new List<Exception>();
                foreach (Root root in getRootsSnapshot())
                {
                    if (root.IsDisposed)
                    {
                        continue;
                    }
                    if (root.SchedulingMode == ERootSchedulingMode.DedicatedThread)
                    {
                        cleanupFailures.Add(new InvalidOperationException(
                            $"{describeRoot(root)} was not disposed on its owner before shutdown join completed."));
                        continue;
                    }

                    try
                    {
                        root.Dispose();
                    }
                    catch (Exception cleanupException)
                    {
                        cleanupFailures.Add(cleanupException);
                    }
                }

                if (FatalException != null)
                {
                    return failShutdown(combineShutdownFailures(FatalException, cleanupFailures));
                }

                try
                {
                    lock (_children)
                    {
                        _children.Clear();
                        _retiredRootIds.Clear();
                    }
                    _updateQueue.Clear();
                    lock (_addQueue)
                    {
                        _addQueue.Clear();
                    }
                }
                catch (Exception cleanupException)
                {
                    cleanupFailures.Add(cleanupException);
                }

                Exception sharedDependencyFailure = releaseSharedDependencies();
                if (sharedDependencyFailure != null)
                {
                    cleanupFailures.Add(sharedDependencyFailure);
                }

                lock (_fatalStateLock)
                {
                    if (_shutdownResult != null)
                    {
                        return _shutdownResult;
                    }
                    if (FatalException != null)
                    {
                        _shutdownResult = RootShutdownResult.failed(
                            combineShutdownFailures(FatalException, cleanupFailures));
                    }
                    else if (cleanupFailures.Count != 0)
                    {
                        _shutdownResult = RootShutdownResult.failed(new AggregateException(
                            "One or more Root shutdown cleanup steps failed.", cleanupFailures));
                    }
                    else
                    {
                        _managerMailbox.close(new TaskAbortedException("The RootManager has shut down."));
                        _shutdownResult = RootShutdownResult.success();
                    }
                    return _shutdownResult;
                }
            }
            catch (Exception exception)
            {
                lock (_fatalStateLock)
                {
                    if (_shutdownResult != null)
                    {
                        return _shutdownResult;
                    }
                    List<Exception> extraFailures = new List<Exception> { exception };
                    _shutdownResult = FatalException != null
                        ? RootShutdownResult.failed(combineShutdownFailures(FatalException, extraFailures))
                        : RootShutdownResult.failed(exception);
                    return _shutdownResult;
                }
            }
        }

        private void pumpShutdownOwner()
        {
            _synchronizationContext.Drain();
            pumpManagerMailbox();
            if (FatalException != null)
            {
                return;
            }

            // In-progress Timer/RPC work needs a frame tick, not only a context drain. Continue
            // owner updates until StopAll so already admitted work can finish within the deadline.
            TimeInfo.Instance.Update();
            _currentFrameSnapshot = createFrameSnapshot();
            UpdateTiming(ERootUpdatePhase.EarlyUpdate);
            UpdateTiming(ERootUpdatePhase.Update);
            UpdateTiming(ERootUpdatePhase.LateUpdate);
        }

        private bool hasInFlightLifecycleWork()
        {
            return _claimedLifecycleRequests.Count != 0
                || _pendingRootCreations.Count != 0
                || _removalRequests.Count != 0;
        }

        private RootShutdownResult failShutdown(Exception failure)
        {
            lock (_fatalStateLock)
            {
                if (_shutdownResult != null)
                {
                    return _shutdownResult;
                }
                _shutdownResult = RootShutdownResult.failed(failure);
                return _shutdownResult;
            }
        }

        private RootShutdownResult failShutdownTimeout()
        {
            RootShutdownLiveOwner[] liveOwners = getLiveShutdownOwners();
            foreach (RootShutdownLiveOwner owner in liveOwners)
            {
                Log.Error($"Root shutdown timeout left a live owner: {owner.Description}, thread {owner.OwnerThreadId}.");
            }

            TimeoutException timeout = new TimeoutException(
                $"Root shutdown did not complete within {FATAL_CLEANUP_DEADLINE_MILLISECONDS} ms; " +
                $"{liveOwners.Length} owner(s) still live.");
            lock (_fatalStateLock)
            {
                if (_shutdownResult != null)
                {
                    return _shutdownResult;
                }
                if (FatalException != null)
                {
                    _shutdownResult = RootShutdownResult.failed(
                        combineShutdownFailures(FatalException, new[] { timeout }), true, liveOwners);
                }
                else
                {
                    _shutdownResult = RootShutdownResult.failed(timeout, true, liveOwners);
                }
                return _shutdownResult;
            }
        }

        private RootShutdownLiveOwner[] getLiveShutdownOwners()
        {
            Dictionary<int, RootShutdownLiveOwner> liveOwners = new Dictionary<int, RootShutdownLiveOwner>();
            foreach (Root root in getRootsSnapshot())
            {
                if (root.IsDisposed)
                {
                    continue;
                }
                liveOwners[root.Id] = new RootShutdownLiveOwner(root.Id, root.OwnerThreadId, describeRoot(root));
            }

            lock (_schedulingLock)
            {
                foreach (IRootScheduler scheduler in _rootSchedulers.Values)
                {
                    foreach (int rootId in scheduler.GetLiveOwnerRootIds())
                    {
                        if (liveOwners.ContainsKey(rootId))
                        {
                            continue;
                        }
                        Root root = Get(rootId);
                        liveOwners[rootId] = new RootShutdownLiveOwner(rootId, root?.OwnerThreadId ?? 0,
                            root == null ? $"Root {rootId}" : describeRoot(root));
                    }
                }
            }
            return new List<RootShutdownLiveOwner>(liveOwners.Values).ToArray();
        }

        private static Exception combineShutdownFailures(Exception primary, IList<Exception> additionalFailures)
        {
            if (additionalFailures == null || additionalFailures.Count == 0)
            {
                return primary;
            }
            List<Exception> failures = new List<Exception> { primary };
            failures.AddRange(additionalFailures);
            return new AggregateException("Root shutdown encountered multiple failures.", failures);
        }

        private Exception releaseSharedDependencies()
        {
            Action[] callbacks;
            lock (_fatalStateLock)
            {
                callbacks = _sharedDependencyReleaseCallbacks.ToArray();
                _sharedDependencyReleaseCallbacks.Clear();
            }

            List<Exception> failures = null;
            foreach (Action callback in callbacks)
            {
                try
                {
                    callback();
                }
                catch (Exception exception)
                {
                    failures ??= new List<Exception>();
                    failures.Add(exception);
                }
            }
            if (failures == null)
            {
                return null;
            }
            return failures.Count == 1
                ? failures[0]
                : new AggregateException("One or more shared dependency releases failed.", failures);
        }

        protected  override void Destroy()
        {
            List<IRootScheduler> schedulers;
            lock (_schedulingLock)
            {
                schedulers = new List<IRootScheduler>(_rootSchedulers.Values);
                foreach (IRootScheduler scheduler in schedulers)
                {
                    scheduler.StopAll();
                }
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            bool allJoined = true;
            foreach (IRootScheduler scheduler in schedulers)
            {
                int remaining = Math.Max(0, FATAL_CLEANUP_DEADLINE_MILLISECONDS - (int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue));
                if (!scheduler.JoinAll(remaining))
                {
                    allJoined = false;
                }
            }
            if (!allJoined)
            {
                Log.Error("One or more Dedicated Root owner threads did not exit before shutdown join timeout.");
                return;
            }

            foreach (Root root in getRootsSnapshot())
            {
                if (!root.IsDisposed)
                {
                    if (root.SchedulingMode == ERootSchedulingMode.DedicatedThread)
                    {
                        throw new InvalidOperationException($"Dedicated Root {root.Id} was not disposed on its owner.");
                    }

                    root.Dispose();
                }
            }
            lock (_children)
            {
                _children.Clear();
                _retiredRootIds.Clear();
            }
            lock (_schedulingLock)
            {
                _rootSchedulers.Clear();
            }
        }
        
        internal void EarlyUpdate()
        {
            AssertOwnerThread();
            _synchronizationContext.Drain();
            pumpManagerMailbox();
            // while (_ownerActions.TryDequeue(out Action action))
            // {
            //     action();
            // }

            if (completeFatalCleanupIfStopping())
            {
                return;
            }

            _currentFrameSnapshot = createFrameSnapshot();
            UpdateTiming(ERootUpdatePhase.EarlyUpdate);
        }
        
        internal void Update()
        {
            AssertOwnerThread();
            if (completeFatalCleanupIfStopping())
            {
                return;
            }

            UpdateTiming(ERootUpdatePhase.Update);
        }

        internal void LateUpdate()
        {
            AssertOwnerThread();
            if (completeFatalCleanupIfStopping())
            {
                return;
            }

            UpdateTiming(ERootUpdatePhase.LateUpdate);
        }

        private RootFrameSnapshot _currentFrameSnapshot;

        internal void AssertOwnerThread()
        {
            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                throw new InvalidOperationException(
                    $"RootManager is owned by thread {_ownerThreadId}; current thread is {Environment.CurrentManagedThreadId}.");
            }
        }

        internal void registerOwnerMailbox(RootOwnerMailbox mailbox)
        {
            _ownerMailboxes[mailbox.OwnerThreadId] = mailbox;
        }

        internal void unregisterOwnerMailbox(RootOwnerMailbox mailbox)
        {
            if (_ownerMailboxes.TryGetValue(mailbox.OwnerThreadId, out RootOwnerMailbox current) &&
                ReferenceEquals(current, mailbox))
            {
                _ownerMailboxes.TryRemove(mailbox.OwnerThreadId, out _);
            }
        }

        internal void notifyDedicatedRootDisposed(int rootId)
        {
            if (!_managerMailbox.TryPost(new RootDisposedMessage(rootId)))
            {
                Log.Warning($"Discarded Dedicated Root {rootId} disposal because the RootManager mailbox is closed.");
            }
        }

        private RootOwnerMailbox getCallerMailbox()
        {
            int threadId = Environment.CurrentManagedThreadId;
            if (threadId == _ownerThreadId)
            {
                return _managerMailbox;
            }

            if (_ownerMailboxes.TryGetValue(threadId, out RootOwnerMailbox mailbox) && !mailbox.IsClosed)
            {
                return mailbox;
            }

            throw new InvalidOperationException(
                "Top-level Root lifecycle requests require a Root owner mailbox on the calling thread.");
        }

        private static RootFrameSnapshot createFrameSnapshot()
        {
            TimeInfo timeInfo = TimeInfo.Instance;
            return new RootFrameSnapshot(timeInfo.FrameTime, timeInfo.RealTimeSecondSinceStartup,
                timeInfo.ServerFrameTime());
        }

        private void UpdateTiming(ERootUpdatePhase phase)
        {
            foreach (var kv in _rootSchedulers)
            {
                var scheduler = kv.Value;
                scheduler.Dispatch(phase, _currentFrameSnapshot);
            }
        }

        private bool completeFatalCleanupIfStopping()
        {
            if (!IsStopping || FatalException == null)
            {
                return false;
            }

            CompleteFatalCleanupOnOwnerThread();
            return true;
        }


        /// <summary>Creates and initializes a Root with a generated identifier and the specified scheduling mode.</summary>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for this Root.</param>
        /// <param name="useInitializationGate">Whether to mount the Server initialization gate before invoking the handler. DedicatedThread Roots require it; MainThread Roots retain the ungated compatibility path.</param>
        /// <returns>The generated identifier after initialization succeeds.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="ArgumentException"><paramref name="schedulingMode"/> is DedicatedThread and <paramref name="useInitializationGate"/> is false.</exception>
        /// <exception cref="InvalidOperationException">Called from another thread, or the generated identifier is already registered or retiring.</exception>
        /// <exception cref="TaskAbortedException">The Server is stopping or initialization was canceled.</exception>
        public async ETTask<int> Create(int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            AssertOwnerThread();
            IRootScheduler rootScheduler = getRootScheduler(schedulingMode);
            assertDedicatedRootIsGated(schedulingMode, useInitializationGate);
            throwIfStoppingForCreation();
            int id = Interlocked.Increment(ref idGenerator);
            return await CreateRoot(id, zone, sceneType, name, rootScheduler, useInitializationGate);
        }


        /// <summary>Creates and initializes a Root using the specified owner scheduling mode.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for this Root.</param>
        /// <param name="useInitializationGate">Whether to mount the Server initialization gate before invoking the handler. DedicatedThread Roots require it; MainThread Roots retain the ungated compatibility path.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="ArgumentException"><paramref name="schedulingMode"/> is DedicatedThread and <paramref name="useInitializationGate"/> is false.</exception>
        /// <exception cref="InvalidOperationException">Called from another thread, or <paramref name="id"/> is already registered or retiring.</exception>
        /// <exception cref="TaskAbortedException">The Server is stopping or initialization was canceled.</exception>
        public async ETTask<int> Create(int id, int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode = ERootSchedulingMode.MainThread, bool useInitializationGate = false)
        {
            AssertOwnerThread();
            IRootScheduler rootScheduler = getRootScheduler(schedulingMode);
            assertDedicatedRootIsGated(schedulingMode, useInitializationGate);
            throwIfStoppingForCreation();
            return await CreateRoot(id, zone, sceneType, name, rootScheduler, useInitializationGate);
        }

        /// <summary>Requests creation of a top-level Root from the current owner thread through the RootManager owner mailbox.</summary>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for the created Root.</param>
        /// <param name="useInitializationGate">Whether to mount the Server initialization gate before invoking the handler. DedicatedThread Roots require it.</param>
        /// <returns>The owner-local task completes on the calling owner with the generated Root identifier once the Root is Ready. Before claim, stopping the calling owner faults the wait with <see cref="TaskAbortedException"/> and starts no Root; after claim, the wait can fault the same way while RootManager continues the claimed operation. Creation failures fault the task with the original exception. Calling while RootManager is stopping faults the wait with <see cref="TaskAbortedException"/> before a claim.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="ArgumentException"><paramref name="schedulingMode"/> is DedicatedThread and <paramref name="useInitializationGate"/> is false.</exception>
        /// <exception cref="InvalidOperationException">The calling thread has no open Root owner mailbox.</exception>
        /// <remarks>The created top-level Root is owned by RootManager, not by the requester.</remarks>
        public ETTask<int> RequestCreate(int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            return requestCreate(0, zone, sceneType, name, schedulingMode, useInitializationGate, true);
        }

        /// <summary>Requests creation of a top-level Root with the specified identifier through the RootManager owner mailbox.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for the created Root.</param>
        /// <param name="useInitializationGate">Whether to mount the Server initialization gate before invoking the handler. DedicatedThread Roots require it.</param>
        /// <returns>The owner-local task completes on the calling owner with the specified Root identifier once the Root is Ready. Before claim, stopping the calling owner faults the wait with <see cref="TaskAbortedException"/> and starts no Root; after claim, the wait can fault the same way while RootManager continues the claimed operation. Creation failures fault the task with the original exception. Calling while RootManager is stopping faults the wait with <see cref="TaskAbortedException"/> before a claim.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="ArgumentException"><paramref name="schedulingMode"/> is DedicatedThread and <paramref name="useInitializationGate"/> is false.</exception>
        /// <exception cref="InvalidOperationException">The calling thread has no open Root owner mailbox.</exception>
        /// <remarks>The created top-level Root is owned by RootManager, not by the requester.</remarks>
        public ETTask<int> RequestCreate(int id, int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode = ERootSchedulingMode.MainThread, bool useInitializationGate = false)
        {
            return requestCreate(id, zone, sceneType, name, schedulingMode, useInitializationGate, false);
        }

        /// <summary>Requests removal of a top-level Root from the current owner thread through the RootManager owner mailbox.</summary>
        /// <param name="id">The registered top-level Root identifier.</param>
        /// <returns>The owner-local task completes on the calling owner when RootManager finishes the removal. A Root id that is not registered when the request is made faults it with <see cref="InvalidOperationException"/> (including an id awaiting retirement). A Root that is still being created faults it with <see cref="InvalidOperationException"/>. A Root that was registered then and is removed by another path before this request is processed completes successfully without touching any replacement Root. A second RequestRemove for the same registered Root, whether the first is still in flight or already completed its removal, faults it with <see cref="InvalidOperationException"/>. Calling while RootManager is stopping faults the wait with <see cref="TaskAbortedException"/> before a claim. Before claim, stopping the calling owner faults the wait with <see cref="TaskAbortedException"/> and starts no removal; after claim, the wait can fault the same way while RootManager continues the claimed removal.</returns>
        /// <exception cref="InvalidOperationException">The calling thread has no open Root owner mailbox.</exception>
        public ETTask RequestRemove(int id)
        {
            RootOwnerMailbox mailbox = getCallerMailbox();
            if (IsStopping)
            {
                return faultedTask(new TaskAbortedException("Root removal was rejected because the Server is stopping."));
            }

            long requestId = Interlocked.Increment(ref _nextLifecycleRequestId);
            RootLifecycleRequestRecord request = new RootLifecycleRequestRecord(requestId,
                ERootLifecycleRequestKind.Remove, mailbox, id, false, 0, ELogicSceneType.None, string.Empty,
                ERootSchedulingMode.MainThread, false);
            request.ObservedRegistrationToken = getRootRegistrationToken(id);
            if (request.ObservedRegistrationToken != 0 &&
                !_activeRemovalClaims.TryAdd(request.ObservedRegistrationToken, requestId))
            {
                return faultedTask(new InvalidOperationException($"Root {id} is already being removed."));
            }
            ETTask wait = ETTask.Create();
            mailbox.addRemovePending(requestId, request, wait);
            if (!_managerMailbox.TryPost(new RootLifecycleRequestMessage(request)))
            {
                mailbox.failPending(requestId,
                    new TaskAbortedException("Root removal was rejected because the RootManager mailbox is closed."));
                releaseRemovalClaim(request);
            }
            return wait;
        }

        private ETTask<int> requestCreate(int id, int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode, bool useInitializationGate, bool generateId)
        {
            RootOwnerMailbox mailbox = getCallerMailbox();
            getRootScheduler(schedulingMode);
            assertDedicatedRootIsGated(schedulingMode, useInitializationGate);
            if (IsStopping)
            {
                return faultedCreateTask(createStoppingException());
            }

            long requestId = Interlocked.Increment(ref _nextLifecycleRequestId);
            RootLifecycleRequestRecord request = new RootLifecycleRequestRecord(requestId,
                ERootLifecycleRequestKind.Create, mailbox, id, generateId, zone, sceneType, name,
                schedulingMode, useInitializationGate);
            ETTask<int> wait = ETTask<int>.Create();
            mailbox.addCreatePending(requestId, request, wait);
            if (!_managerMailbox.TryPost(new RootLifecycleRequestMessage(request)))
            {
                mailbox.failPending(requestId,
                    new TaskAbortedException("Root creation was rejected because the RootManager mailbox is closed."));
            }
            return wait;
        }

        private static ETTask<int> faultedCreateTask(Exception exception)
        {
            ETTask<int> task = ETTask<int>.Create();
            task.SetException(exception);
            return task;
        }

        private static ETTask faultedTask(Exception exception)
        {
            ETTask task = ETTask.Create();
            task.SetException(exception);
            return task;
        }

        private static void assertDedicatedRootIsGated(ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            if (schedulingMode == ERootSchedulingMode.DedicatedThread && !useInitializationGate)
            {
                throw new ArgumentException(
                    "DedicatedThread Roots require the initialization gate.", nameof(useInitializationGate));
            }
        }

        private void throwIfStoppingForCreation()
        {
            if (IsStopping)
            {
                throw createStoppingException();
            }
        }

        private static TaskAbortedException createStoppingException()
        {
            return new TaskAbortedException("Root creation was rejected because the Server is stopping.");
        }

        private IRootScheduler getRootScheduler(ERootSchedulingMode schedulingMode)
        {
            lock (_schedulingLock)
            {
                if (_rootSchedulers.TryGetValue(schedulingMode, out IRootScheduler rootScheduler))
                {
                    return rootScheduler;
                }
            }

            if (Enum.IsDefined(typeof(ERootSchedulingMode), schedulingMode))
            {
                throw new InvalidOperationException("The Root scheduler is not available.");
            }

            throw new ArgumentOutOfRangeException(nameof(schedulingMode), schedulingMode, "Unsupported Root scheduling mode.");
        }

        private async ETTask<int> CreateRoot(int id, int zone, ELogicSceneType sceneType, string name,
            IRootScheduler rootScheduler, bool useInitializationGate)
        {
            throwIfStoppingForCreation();
            var root = new Root(id, zone, sceneType, name);
            Log.Info($"======================== Start root[{root.Scene.Name}] with ID {id} ==========================");

            RootInitializationOperation initialization = null;
            long requestId = ++_nextRootCreationRequestId;
            ETTask completion = ETTask.Create();
            bool admitted = false;
            bool creatingRootAdded = false;
            bool fatalClassificationStarted = false;
            try
            {
                // Admission, registration, and start share _fatalStateLock with ReportFatal;
                // this synchronous closure captures only this call's locals and is not stored.
                bool accepted = TryRunIfNotStopping(() =>
                {
                    lock (_children)
                    {
                        if (_retiredRootIds.Contains(id) || !_children.TryAdd(id, root))
                        {
                            throw new InvalidOperationException($"Root {id} is already registered, initializing, or retiring.");
                        }
                        _rootRegistrationTokens[id] = Interlocked.Increment(ref _nextRootRegistrationToken);
                    }
                    admitted = true;
                    rootScheduler.AddRoot(id);

                    if (useInitializationGate)
                    {
                        initialization = new RootInitializationOperation(this, root);
                        lock (_activeInitializations)
                        {
                            _activeInitializations.Add(root, initialization);
                        }
                    }

                    _pendingRootCreations.Add(requestId, completion);
                    RootCreationRequestMessage creation = new RootCreationRequestMessage(root, sceneType,
                        initialization?.CancellationToken, useInitializationGate, requestId, _managerMailbox);
                    _creatingRoots.Add(id);
                    creatingRootAdded = true;
                    fatalClassificationStarted = true;
                    LogThreadInfo($"Step1:  Creating root[{root.Scene.Name}] with ID {id}");
                    if (rootScheduler is DedicatedThreadScheduler dedicatedScheduler)
                    {
                        dedicatedScheduler.startRootCreation(id, creation);
                    }
                    else
                    {
                        rootScheduler.Start(id, async _ => await initializeCreatedRoot(creation), null);
                    }
                });
                if (!accepted)
                {
                    throw createStoppingException();
                }

                LogThreadInfo($"Step2:  Awaiting initialization for root[{root.Scene.Name}] with ID {id}");
                await completion;
                LogThreadInfo($"Step6:  After awaiting initialization for root[{root.Scene.Name}] with ID {id}");
                
                
                
                if (initialization?.CancellationToken.IsCancel() == true)
                {
                    throw new TaskAbortedException("Root initialization was canceled.", initialization.CancellationToken);
                }
            }
            catch (Exception e)
            {
                if (useInitializationGate && fatalClassificationStarted)
                {
                    ReportFatal(e);
                    if (admitted && root.OwnerThreadId == 0)
                    {
                        Log.Error(new InvalidOperationException(
                            $"{describeRoot(root)} failed before an owner thread was assigned while handling " +
                            $"{e.GetType().FullName}: {e.Message}.",
                            e));
                        abortUnstartedRootRegistration(id, root, rootScheduler);
                    }
                }

                throw;
            }
            finally
            {
                if (creatingRootAdded)
                {
                    _creatingRoots.Remove(id);
                }
                _pendingRootCreations.Remove(requestId);
                if (initialization != null)
                {
                    LogThreadInfo($"Step7:  completed finalization for root[{root.Scene.Name}] with ID {id}");
                    initialization.Complete();
                    lock (_activeInitializations)
                    {
                        _activeInitializations.Remove(root);
                    }
                }
            }

            Log.Info($"======================== End root[{root.Scene.Name}] with ID {id} ==========================");
            return id;
        }

        private void abortUnstartedRootRegistration(int id, Root root, IRootScheduler rootScheduler)
        {
            try
            {
                rootScheduler.Stop(id);
                if (!rootScheduler.Join(id, FATAL_CLEANUP_DEADLINE_MILLISECONDS))
                {
                    Log.Error($"{describeRoot(root)} did not exit after its failed start.");
                    return;
                }

                lock (_children)
                {
                    if (_children.TryGetValue(id, out Root current) && ReferenceEquals(current, root))
                    {
                        _children.TryRemove(id, out _);
                        _rootRegistrationTokens.TryRemove(id, out _);
                    }
                }
                root.DisposeUnassigned();
            }
            catch (Exception cleanupException)
            {
                // exception-rule: R2 — this is an already-fatal rollback; continue aborting the
                // unstarted registration, record the secondary failure, and preserve the primary.
                recordFatalCleanupFailure(root, cleanupException);
            }
        }

        internal static async ETTask initializeCreatedRoot(RootCreationRequestMessage request)
        {
            Exception failure = null;
            try
            {
                LogThreadInfo($"Step3:  Starting initialization for root[{request.Root.Scene.Name}] with ID {request.Root.Id}");

                if (request.UseInitializationGate)
                {
                    request.Root.BeginInitialization();
                }
                await EventSystem.Instance.Invoke<Invoke_RootInit, ETTask>((long)request.SceneType, new Invoke_RootInit()
                {
                    Root = request.Root,
                    CancellationToken = request.CancellationToken,
                });

                request.Root.CompleteInitialization();
                LogThreadInfo($"Step4:  Completed initialization for root[{request.Root.Scene.Name}] with ID {request.Root.Id}");
            }
            catch (Exception initException)
            {
                failure = initException;
                try
                {
                    request.Root.FailInitialization();
                }
                catch (Exception failureException)
                {
                    failure = new AggregateException("Root initialization and failure handling both failed.",
                        initException, failureException);
                }
            }

            request.ManagerMailbox.TryPost(new RootCreationCompletedMessage(request.RequestId, failure));
        }

        private void completeRootCreation(long requestId, Exception failure)
        {
            AssertOwnerThread();
            if (!_pendingRootCreations.Remove(requestId, out ETTask completion))
            {
                Log.Warning($"Discarded duplicate or late Root creation result for request {requestId}.");
                return;
            }

            if (failure != null)
            {
                completion.SetException(failure);
                return;
            }

            completion.SetResult();
        }

        private void pumpManagerMailbox()
        {
            while (_managerMailbox.TryDequeue(out RootOwnerMailboxMessage message))
            {
                switch (message)
                {
                    case RootLifecycleRequestMessage request:
                        onTopLevelLifecycleRequest(request.Request);
                        break;
                    case RootLifecycleResultMessage result:
                        _managerMailbox.completePending(result);
                        break;
                    case RootCreationCompletedMessage completed:
                        completeRootCreation(completed.RequestId, completed.Error);
                        break;
                    case RootDisposedMessage disposed:
                        onDedicatedRootDisposed(disposed.RootId);
                        break;
                }
            }
        }

        private void onTopLevelLifecycleRequest(RootLifecycleRequestRecord request)
        {
            if (IsStopping)
            {
                postLifecycleResult(request, 0,
                    new TaskAbortedException("Root lifecycle request was rejected because the Server is stopping."));
                return;
            }

            if (!request.tryClaim())
            {
                Log.Warning($"Discarded cancelled, duplicate or late top-level Root lifecycle request {request.RequestId}.");
                releaseRemovalClaim(request);
                return;
            }
            _claimedLifecycleRequests.Add(request.RequestId);

            try
            {
                if (request.Kind == ERootLifecycleRequestKind.Create)
                {
                    executeCreateRequest(request).Coroutine();
                }
                else
                {
                    beginRemoveRequest(request);
                }
            }
            catch (Exception exception)
            {
                postLifecycleResult(request, 0, exception);
            }
        }

        private async ETTask executeCreateRequest(RootLifecycleRequestRecord request)
        {
            try
            {
                int rootId = request.GenerateId
                    ? await Create(request.Zone, request.SceneType, request.Name,
                        request.SchedulingMode, request.UseInitializationGate)
                    : await Create(request.RequestedId, request.Zone, request.SceneType, request.Name,
                        request.SchedulingMode, request.UseInitializationGate);
                postLifecycleResult(request, rootId, null);
            }
            catch (Exception exception)
            {
                postLifecycleResult(request, 0, exception);
            }
        }

        private void beginRemoveRequest(RootLifecycleRequestRecord request)
        {
            int id = request.RequestedId;
            if (_removalRequests.ContainsKey(id))
            {
                postLifecycleResult(request, 0,
                    new InvalidOperationException($"Root {id} is already being removed."));
                return;
            }

            Root root = Get(id);
            if (root == null || getRootRegistrationToken(id) != request.ObservedRegistrationToken)
            {
                postLifecycleResult(request, 0,
                    request.ObservedRegistrationToken == 0
                        ? new InvalidOperationException($"Root {id} is not registered.")
                        : null);
                return;
            }

            if (_creatingRoots.Contains(id))
            {
                postLifecycleResult(request, 0,
                    new InvalidOperationException($"Root {id} is still being created."));
                return;
            }

            IRootScheduler scheduler;
            lock (_schedulingLock)
            {
                scheduler = _rootSchedulers[root.SchedulingMode];
            }

            _removalRequests.Add(id, request);
            try
            {
                scheduler.Stop(id);
            }
            catch (Exception exception)
            {
                _removalRequests.Remove(id);
                postLifecycleResult(request, 0, exception);
                return;
            }

            if (root.SchedulingMode == ERootSchedulingMode.MainThread)
            {
                _removalRequests.Remove(id);
                try
                {
                    if (!root.IsDisposed)
                    {
                        root.Dispose();
                    }
                    retireRemovedRoot(root, scheduler);
                    postLifecycleResult(request, 0, null);
                }
                catch (Exception exception)
                {
                    postLifecycleResult(request, 0, exception);
                }
            }
        }

        private void onDedicatedRootDisposed(int rootId)
        {
            if (!_removalRequests.Remove(rootId, out RootLifecycleRequestRecord request))
            {
                return;
            }

            Root root = Get(rootId);
            if (root == null || getRootRegistrationToken(rootId) != request.ObservedRegistrationToken)
            {
                postLifecycleResult(request, 0, null);
                return;
            }

            IRootScheduler scheduler;
            lock (_schedulingLock)
            {
                scheduler = _rootSchedulers[root.SchedulingMode];
            }
            try
            {
                retireRemovedRoot(root, scheduler);
                postLifecycleResult(request, 0, null);
            }
            catch (Exception exception)
            {
                postLifecycleResult(request, 0, exception);
            }
        }

        private long getRootRegistrationToken(int id)
        {
            lock (_children)
            {
                return _rootRegistrationTokens.TryGetValue(id, out long token) ? token : 0;
            }
        }

        private void retireRemovedRoot(Root root, IRootScheduler scheduler)
        {
            lock (_children)
            {
                if (_children.TryGetValue(root.Id, out Root current) && ReferenceEquals(root, current))
                {
                    _retiredRootIds.Add(root.Id);
                    _children.Remove(root.Id, out _);
                    scheduler.Retire(root.Id);
                    _rootRegistrationTokens.TryRemove(root.Id, out _);
                }
            }
        }

        private void releaseRemovalClaim(RootLifecycleRequestRecord request)
        {
            if (request.Kind != ERootLifecycleRequestKind.Remove ||
                request.ObservedRegistrationToken == 0 ||
                !_activeRemovalClaims.TryGetValue(request.ObservedRegistrationToken, out long claimedRequestId) ||
                claimedRequestId != request.RequestId)
            {
                return;
            }

            _activeRemovalClaims.TryRemove(request.ObservedRegistrationToken, out _);
        }

        private void postLifecycleResult(RootLifecycleRequestRecord request, int value, Exception failure)
        {
            _claimedLifecycleRequests.Remove(request.RequestId);
            if (request.Kind == ERootLifecycleRequestKind.Remove)
            {
                releaseRemovalClaim(request);
            }

            if (!request.ReplyMailbox.TryPost(
                    new RootLifecycleResultMessage(request.RequestId, value, failure)))
            {
                Log.Warning(
                    $"Discarded top-level Root lifecycle result {request.RequestId} because the caller owner mailbox is closed.");
            }
        }

        private void CompleteFatalCleanupOnOwnerThread()
        {
            if (_ownerThreadId != Environment.CurrentManagedThreadId)
            {
                Log.Error("Fatal Root cleanup was requested from a non-owner thread.");
                return;
            }

            Log.Info($"[FatalCleanup]:Start Cleanup.");
            
            
            Log.Info($"[FatalCleanup]:Start cancel active root initializations.");
            
            RootInitializationOperation[] activeInitializations;
            lock (_activeInitializations)
            {
                activeInitializations = _activeInitializations.Values.ToArray();
            }

            if (Interlocked.Exchange(ref _fatalCancellationRequested, 1) == 0)
            {
                Volatile.Write(ref _fatalCancellationRequestedTimestamp, Stopwatch.GetTimestamp());
                foreach (RootInitializationOperation initialization in activeInitializations)
                {
                    initialization.RequestCancellation();
                }

                // Same-owner cancellation posts initialization outcomes back to the manager.
                _synchronizationContext.Drain();
                pumpManagerMailbox();
            }

            lock (_activeInitializations)
            {
                activeInitializations = _activeInitializations.Values.ToArray();
            }
            if (activeInitializations.Length != 0)
            {
                Log.Info($"[FatalCleanup]: Cancel active root initializations still incomplete.");
                
                if (FatalCancellationGraceExpired && Interlocked.Exchange(ref _fatalCancellationGraceWarningLogged, 1) == 0)
                {
                    foreach (RootInitializationOperation initialization in activeInitializations)
                    {
                        Log.Warning(
                            $"{describeRoot(initialization.Root)} did not stop within the fatal cancellation grace period; resources remain live until process termination.");
                    }
                }

                return;
            }

            Log.Info($"[FatalCleanup]: Cancel active root initializations completed.");
            
            
            if (Interlocked.CompareExchange(ref _fatalCleanupCompleted, 1, 0) != 0)
            {
                Log.Info($"[FatalCleanup]: Cleanup Already Completed.");
                return;
            }

            Log.Info($"[FatalCleanup]: Remove Roots");
            foreach (Root root in getRootsSnapshot())
            {
                try
                {
                    Remove(root.Id);
                }
                catch (Exception cleanupException)
                {
                    recordFatalCleanupFailure(root, cleanupException);
                }
            }

            Log.Info($"[FatalCleanup]: Remove Waiting Queues");
            _updateQueue.Clear();
            lock (_addQueue)
            {
                _addQueue.Clear();
            }
            
            Log.Info($"[FatalCleanup]: Cleanup completed.");
            _fatalCleanupHandler?.Invoke();
        }

        private static string describeRoot(Root root)
        {
            return $"Root {root.Id} (type {root.Scene.SceneType}, name {root.Scene.Name})";
        }

        private void recordFatalCleanupFailure(Root root, Exception cleanupException)
        {
            Log.Error(new InvalidOperationException(
                $"Fatal cleanup for {describeRoot(root)} (scheduling {root.SchedulingMode}) failed while handling " +
                $"{FatalException.GetType().FullName}: {FatalException.Message}.",
                cleanupException));
        }
        
        /// <summary>Stops and removes a Root; its identifier remains reserved until scheduler cleanup.</summary>
        /// <param name="id">The registered Root identifier.</param>
        /// <exception cref="InvalidOperationException">Called from another thread.</exception>
        public void Remove(int id)
        {
            AssertOwnerThread();
            var root = Get(id);
            if (root != null)
            {
                IRootScheduler scheduler;
                lock (_schedulingLock)
                {
                    scheduler = _rootSchedulers[root.SchedulingMode];
                }
                scheduler.Stop(id);
                if (!scheduler.Join(id, FATAL_CLEANUP_DEADLINE_MILLISECONDS))
                {
                    Log.Error(
                        $"{describeRoot(root)} did not exit before the shutdown join timeout.");
                    return;
                }

                if (!root.IsDisposed)
                {
                    if (root.SchedulingMode == ERootSchedulingMode.DedicatedThread)
                    {
                        throw new InvalidOperationException($"Dedicated Root {id} was not disposed on its owner.");
                    }

                    root.Dispose();
                }
                retireRemovedRoot(root, scheduler);
            }
        }

        internal void completeRootRetirement(int id)
        {
            lock (_children)
            {
                if (!_retiredRootIds.Remove(id))
                {
                    throw new InvalidOperationException($"Root {id} is not awaiting scheduler retirement.");
                }
            }
        }

        /// <summary>Finds a registered Root by its identifier.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <returns>The registered Root, or null if it is absent.</returns>
        public Root Get(int id)
        {
            lock (_children)
            {
                _children.TryGetValue(id, out var root);
                return root;
            }
        }

        private Root[] getRootsSnapshot()
        {
            lock (_children)
            {
                return _children.Values.ToArray();
            }
        }
        
        private static void LogThreadInfo(string msg)
        {
            Log.Info($"{msg} t={Thread.CurrentThread.ManagedThreadId} pool={Thread.CurrentThread.IsThreadPoolThread} ctx={SynchronizationContext.Current?.GetType().Name ?? "null"}");
        }

        private sealed class RootInitializationOperation
        {
            private readonly RootManager _manager;
            private readonly Root _root;
            private readonly SynchronizationContext _ownerContext;
            private int _isComplete;
            // This timer reports fatal timeout independently of Root updates, which initialization may stall.
            private readonly System.Threading.Timer _timeoutTimer;

            public RootInitializationOperation(RootManager manager, Root root)
            {
                _manager = manager;
                _root = root;
                _ownerContext = root.RootContext;
                CancellationToken = new ETCancellationToken();
                _timeoutTimer = new System.Threading.Timer(onTimeout, this, ROOT_INITIALIZATION_TIMEOUT_MILLISECONDS,
                    Timeout.Infinite);
            }

            public ETCancellationToken CancellationToken { get; }
            public Root Root => _root;

            public void RequestCancellation()
            {
                if (_ownerContext == null)
                {
                    throw new InvalidOperationException($"Root {_root.Id} has no owner context for cancellation.");
                }

                if (Environment.CurrentManagedThreadId == _root.OwnerThreadId)
                {
                    RootOwnerSynchronizationContext.Run(_ownerContext, CancellationToken.Cancel);
                    return;
                }

                if (_manager.getRootScheduler(_root.SchedulingMode) is DedicatedThreadScheduler dedicatedScheduler)
                {
                    dedicatedScheduler.requestInitializationCancellation(_root.Id, CancellationToken);
                    return;
                }

                _ownerContext.Post(_ => CancellationToken.Cancel(), null);
            }

            public void Complete()
            {
                Interlocked.Exchange(ref _isComplete, 1);
                _timeoutTimer.Dispose();
            }

            private static void onTimeout(object state)
            {
                RootInitializationOperation operation = (RootInitializationOperation)state;
                if (Interlocked.CompareExchange(ref operation._isComplete, 1, 0) == 0)
                {
                    operation._manager.ReportFatal(new TaskTimeoutException(
                        $"Root {operation._root.RootAddress} initialization exceeded " +
                        $"{ROOT_INITIALIZATION_TIMEOUT_SECONDS} seconds."));
                }
            }
        }
    }

    internal enum ERootLifecycleRequestKind
    {
        Create,
        Remove,
    }

    internal sealed class RootLifecycleRequestRecord
    {
        private const int PENDING_STATE = 0;
        private const int CLAIMED_STATE = 1;
        private const int CANCELLED_BEFORE_CLAIM_STATE = 2;
        private int _state;

        /// <summary>Captures the arguments and shared claim state of one top-level Root lifecycle request.</summary>
        public RootLifecycleRequestRecord(long requestId, ERootLifecycleRequestKind kind,
            RootOwnerMailbox replyMailbox, int requestedId, bool generateId, int zone,
            ELogicSceneType sceneType, string name, ERootSchedulingMode schedulingMode,
            bool useInitializationGate)
        {
            RequestId = requestId;
            Kind = kind;
            ReplyMailbox = replyMailbox;
            RequestedId = requestedId;
            GenerateId = generateId;
            Zone = zone;
            SceneType = sceneType;
            Name = name;
            SchedulingMode = schedulingMode;
            UseInitializationGate = useInitializationGate;
        }

        /// <summary>The lifecycle request id this record or envelope belongs to.</summary>
        public long RequestId { get; }
        /// <summary>Whether the request creates or removes a top-level Root.</summary>
        public ERootLifecycleRequestKind Kind { get; }
        /// <summary>Mailbox of the initiating owner that receives the lifecycle result.</summary>
        public RootOwnerMailbox ReplyMailbox { get; }
        /// <summary>Explicit Root id requested; ignored when GenerateId is true.</summary>
        public int RequestedId { get; }
        /// <summary>Whether RootManager generates the id rather than using RequestedId.</summary>
        public bool GenerateId { get; }
        /// <summary>Zone for a Root creation request.</summary>
        public int Zone { get; }
        /// <summary>Initialization handler scene type for a Root creation request.</summary>
        public ELogicSceneType SceneType { get; }
        /// <summary>Diagnostic Root name for a Root creation request.</summary>
        public string Name { get; }
        /// <summary>Scheduling mode for a Root creation request.</summary>
        public ERootSchedulingMode SchedulingMode { get; }
        /// <summary>Whether a Root creation request mounts the initialization gate.</summary>
        public bool UseInitializationGate { get; }
        internal long ObservedRegistrationToken { get; set; }

        internal bool tryClaim()
        {
            return Interlocked.CompareExchange(ref _state, CLAIMED_STATE, PENDING_STATE) == PENDING_STATE;
        }

        internal bool tryCancelBeforeClaim()
        {
            return Interlocked.CompareExchange(ref _state, CANCELLED_BEFORE_CLAIM_STATE, PENDING_STATE) == PENDING_STATE;
        }
    }

    internal abstract class RootOwnerMailboxMessage
    {
    }

    internal sealed class RootLifecycleRequestMessage : RootOwnerMailboxMessage
    {
        /// <summary>Wraps a top-level Root lifecycle request for the RootManager owner mailbox.</summary>
        public RootLifecycleRequestMessage(RootLifecycleRequestRecord request)
        {
            Request = request;
        }

        /// <summary>The lifecycle request carried by this envelope.</summary>
        public RootLifecycleRequestRecord Request { get; }
    }

    internal sealed class RootLifecycleResultMessage : RootOwnerMailboxMessage
    {
        /// <summary>Carries a top-level Root lifecycle outcome back to the initiating owner.</summary>
        public RootLifecycleResultMessage(long requestId, int value, Exception error)
        {
            RequestId = requestId;
            Value = value;
            Error = error;
        }

        /// <summary>The lifecycle request id this record or envelope belongs to.</summary>
        public long RequestId { get; }
        /// <summary>Value produced by a successful lifecycle request.</summary>
        public int Value { get; }
        /// <summary>Failure of the lifecycle request, or null on success.</summary>
        public Exception Error { get; }
    }

    internal sealed class RootCreationCompletedMessage : RootOwnerMailboxMessage
    {
        /// <summary>Reports a target-owner Root initialization outcome to the RootManager owner mailbox.</summary>
        public RootCreationCompletedMessage(long requestId, Exception error)
        {
            RequestId = requestId;
            Error = error;
        }

        /// <summary>The Root creation request id for the pending completion this message reports.</summary>
        public long RequestId { get; }
        /// <summary>Failure of the Root initialization, or null on success.</summary>
        public Exception Error { get; }
    }

    internal sealed class RootCreationRequestMessage : RootOwnerMailboxMessage
    {
        /// <summary>Requests Root initialization on the Root’s newly assigned owner mailbox.</summary>
        public RootCreationRequestMessage(Root root, ELogicSceneType sceneType,
            ETCancellationToken cancellationToken, bool useInitializationGate, long requestId,
            RootOwnerMailbox managerMailbox)
        {
            Root = root;
            SceneType = sceneType;
            CancellationToken = cancellationToken;
            UseInitializationGate = useInitializationGate;
            RequestId = requestId;
            ManagerMailbox = managerMailbox;
        }

        /// <summary>The Root whose initialization this request starts on its new owner.</summary>
        public Root Root { get; }
        /// <summary>Initialization handler scene type for a Root creation request.</summary>
        public ELogicSceneType SceneType { get; }
        /// <summary>The Root initialization gate cancellation token, or null when the Root is ungated.</summary>
        public ETCancellationToken CancellationToken { get; }
        /// <summary>Whether a Root creation request mounts the initialization gate.</summary>
        public bool UseInitializationGate { get; }
        /// <summary>The Root creation request id whose completion this initialization reports to the RootManager owner mailbox.</summary>
        public long RequestId { get; }
        /// <summary>The RootManager owner mailbox that receives the completion.</summary>
        public RootOwnerMailbox ManagerMailbox { get; }
    }

    internal sealed class RootDisposedMessage : RootOwnerMailboxMessage
    {
        /// <summary>Reports that a Dedicated worker disposed its Root and is stopping.</summary>
        public RootDisposedMessage(int rootId)
        {
            RootId = rootId;
        }

        /// <summary>The disposed Root id reported by the Dedicated worker.</summary>
        public int RootId { get; }
    }

    internal sealed class RootOwnerMailbox
    {
        private sealed class PendingRequest
        {
            /// <summary>The shared request record awaiting this mailbox result.</summary>
            public RootLifecycleRequestRecord Request;
            /// <summary>The owner-local create waiter, or null for a removal wait.</summary>
            public ETTask<int> CreateWait;
            /// <summary>The owner-local removal waiter, or null for a creation wait.</summary>
            public ETTask RemoveWait;
        }

        private readonly ConcurrentQueue<RootOwnerMailboxMessage> _inbox =
            new ConcurrentQueue<RootOwnerMailboxMessage>();
        // Lifecycle request id -> pending wait owned by this mailbox's owner thread.
        private readonly Dictionary<long, PendingRequest> _pending = new Dictionary<long, PendingRequest>();
        private int _closed;

        /// <summary>Creates a mailbox whose queue and pending waits belong to the specified owner thread.</summary>
        public RootOwnerMailbox(int ownerThreadId)
        {
            OwnerThreadId = ownerThreadId;
        }

        /// <summary>The owner thread that pumps this mailbox.</summary>
        public int OwnerThreadId { get; private set; }
        /// <summary>Whether this mailbox has been closed to new messages and pending waits.</summary>
        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        internal void attachOwnerThread(int ownerThreadId)
        {
            OwnerThreadId = ownerThreadId;
        }

        /// <summary>Attempts to enqueue a message; returns false when the mailbox is closed.</summary>
        public bool TryPost(RootOwnerMailboxMessage message)
        {
            if (IsClosed)
            {
                return false;
            }

            _inbox.Enqueue(message);
            return true;
        }

        /// <summary>Removes the next message when the executing owner pumps its mailbox.</summary>
        public bool TryDequeue(out RootOwnerMailboxMessage message)
        {
            return _inbox.TryDequeue(out message);
        }

        internal void addCreatePending(long requestId, RootLifecycleRequestRecord request, ETTask<int> wait)
        {
            _pending.Add(requestId, new PendingRequest { Request = request, CreateWait = wait });
        }

        internal void addRemovePending(long requestId, RootLifecycleRequestRecord request, ETTask wait)
        {
            _pending.Add(requestId, new PendingRequest { Request = request, RemoveWait = wait });
        }

        internal void failPending(long requestId, Exception exception)
        {
            if (_pending.Remove(requestId, out PendingRequest pending))
            {
                pending.Request.tryCancelBeforeClaim();
                completePendingWait(pending, 0, exception);
            }
        }

        internal void completePending(RootLifecycleResultMessage result)
        {
            if (!_pending.Remove(result.RequestId, out PendingRequest pending))
            {
                Log.Warning($"Discarded duplicate or late top-level Root lifecycle result {result.RequestId}.");
                return;
            }

            completePendingWait(pending, result.Value, result.Error);
        }

        internal void pumpOwnerMailbox()
        {
            while (_inbox.TryDequeue(out RootOwnerMailboxMessage message))
            {
                switch (message)
                {
                    case RootLifecycleResultMessage result:
                        completePending(result);
                        break;
                    case RootCreationRequestMessage creation:
                        RootManager.initializeCreatedRoot(creation).Coroutine();
                        break;
                    default:
                        Log.Warning($"Discarded unexpected owner mailbox message {message.GetType().Name}.");
                        break;
                }
            }
        }

        internal void close(Exception exception)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
            {
                return;
            }

            if (_pending.Count == 0)
            {
                return;
            }

            PendingRequest[] pending = new PendingRequest[_pending.Count];
            _pending.Values.CopyTo(pending, 0);
            _pending.Clear();
            foreach (PendingRequest request in pending)
            {
                request.Request.tryCancelBeforeClaim();
                completePendingWait(request, 0, exception);
            }
        }

        private static void completePendingWait(PendingRequest pending, int value, Exception exception)
        {
            if (pending.CreateWait != null)
            {
                if (exception != null)
                {
                    pending.CreateWait.SetException(exception);
                }
                else
                {
                    pending.CreateWait.SetResult(value);
                }
            }
            else if (exception != null)
            {
                pending.RemoveWait.SetException(exception);
            }
            else
            {
                pending.RemoveWait.SetResult();
            }
        }
    }

}
