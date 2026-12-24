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
        
        private int idGenerator = 10000000;
        
        /// <summary>Captures the thread that owns Root updates and fatal cleanup.</summary>
        public void Init()
        {
            _ownerThreadId = Environment.CurrentManagedThreadId;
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
            if (!IsStopping)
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
            return await CreateRoot(id, zone, sceneType, name, rootScheduler, useInitializationGate);
        }

        private static void assertDedicatedRootIsGated(ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            if (schedulingMode == ERootSchedulingMode.DedicatedThread && !useInitializationGate)
            {
                throw new ArgumentException(
                    "DedicatedThread Roots require the initialization gate.", nameof(useInitializationGate));
            }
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
            var root = new Root(id, zone, sceneType, name);
            Log.Info($"======================== Start root[{root.Scene.Name}] with ID {id} ==========================");

            
            lock (_children)
            {
                if (_retiredRootIds.Contains(id) || !_children.TryAdd(id, root))
                {
                    throw new InvalidOperationException($"Root {id} is already registered, initializing, or retiring.");
                }
            }
            
            rootScheduler.AddRoot(id);
            
            RootInitializationOperation initialization = null;
            if (useInitializationGate)
            {
                initialization = new RootInitializationOperation(this, root);
                lock (_activeInitializations)
                {
                    _activeInitializations.Add(root, initialization);
                }
            }
            
            long requestId = ++_nextRootCreationRequestId;
            ETTask completion = ETTask.Create();
            _pendingRootCreations.Add(requestId, completion);
            try
            {
                LogThreadInfo($"Step1:  Creating root[{root.Scene.Name}] with ID {id}");
                
                rootScheduler.Start(id, async (_) =>
                {
                    Exception failure = null;
                    try
                    {
                        LogThreadInfo($"Step3:  Starting initialization for root[{root.Scene.Name}] with ID {id}");
                        
                        if (useInitializationGate)
                        {
                            root.BeginInitialization();
                        }
                        await EventSystem.Instance.Invoke<Invoke_RootInit, ETTask>((long)sceneType, new Invoke_RootInit()
                        {
                            Root = root,
                            CancellationToken = initialization?.CancellationToken,
                        });

                        root.CompleteInitialization();
                        LogThreadInfo($"Step4:  Completed initialization for root[{root.Scene.Name}] with ID {id}");
                        
                    }
                    catch (Exception initException)
                    {
                        failure = initException;
                        try
                        {
                            root.FailInitialization();
                        }
                        catch (Exception failureException)
                        {
                            failure = new AggregateException("Root initialization and failure handling both failed.",
                                initException, failureException);
                        }
                    }

                    _synchronizationContext.Post(_ => completeRootCreation(requestId, failure), null);
                }, null);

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
                if (useInitializationGate)
                {
                    ReportFatal(e);
                }

                throw;
            }
            finally
            {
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
                            $"Root {initialization.Root.RootAddress} did not stop within the fatal cancellation grace period; resources remain live until process termination.");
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
                    Log.Error(new InvalidOperationException(
                        $"Fatal cleanup for Root {root.RootAddress} failed while handling " +
                        $"{FatalException.GetType().FullName}: {FatalException.Message}.",
                        cleanupException));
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
                    Log.Error($"Dedicated Root {id} did not exit before shutdown join timeout.");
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
                lock (_children)
                {
                    if (_children.TryGetValue(id, out Root current) && ReferenceEquals(root, current))
                    {
                        _retiredRootIds.Add(id);
                        _children.Remove(id, out _);
                        scheduler.Retire(id);
                    }
                }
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
        
        private void LogThreadInfo(string msg)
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
}
