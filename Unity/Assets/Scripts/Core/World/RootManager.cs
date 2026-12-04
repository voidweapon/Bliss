using System;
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
        private Dictionary<int, Root> _children = new Dictionary<int, Root>();
        
        /// <summary>
        /// Queued Root ID For Update
        /// </summary>
        private Queue<int> _updateQueue = new Queue<int>();
        
        /// <summary>
        /// Queued Root ID for add to child
        /// </summary>
        private Queue<int> _addQueue = new Queue<int>();

        // Keys are Roots still initializing; values own their cancellation tokens and timeout timers.
        private readonly Dictionary<Root, RootInitializationOperation> _activeInitializations =
            new Dictionary<Root, RootInitializationOperation>();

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
        private readonly Dictionary<ELogicSceneType, ERootSchedulingMode> _rootSchedulingModes =
            new Dictionary<ELogicSceneType, ERootSchedulingMode>();
        private readonly Dictionary<int, IRootScheduler> _rootSchedulers =
            new Dictionary<int, IRootScheduler>();
        private readonly object _schedulingLock = new object();
        
        private int idGenerator = 10000000;
        
        /// <summary>Captures the thread that owns Root updates and fatal cleanup.</summary>
        public void Init()
        {
            _ownerThreadId = Environment.CurrentManagedThreadId;
        }

        /// <summary>Whether the manager has irreversibly stopped normal Root work.</summary>
        public bool IsStopping => Volatile.Read(ref _isStopping) != 0;

        /// <summary>The first fatal failure reported by this manager.</summary>
        public Exception FatalException => Volatile.Read(ref _fatalException);

        /// <summary>Whether owner-thread fatal cleanup completed.</summary>
        public bool FatalCleanupCompleted => Volatile.Read(ref _fatalCleanupCompleted) != 0;

        /// <summary>
        /// Configures the fallback scheduling mode for Roots created without an explicit mode.
        /// </summary>
        /// <param name="sceneType">The single scene type whose Roots use the fallback mode.</param>
        /// <param name="schedulingMode">The fallback owner scheduling mode.</param>
        /// <exception cref="ArgumentException"><paramref name="sceneType"/> is not a single scene type.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="InvalidOperationException">A Root has already been created.</exception>
        public void ConfigureRootScheduling(ELogicSceneType sceneType, ERootSchedulingMode schedulingMode)
        {
            if (((long)sceneType & ((long)sceneType - 1L)) != 0)
            {
                throw new ArgumentException("Root scheduling requires one explicit scene type.", nameof(sceneType));
            }
            validateRootSchedulingMode(schedulingMode);
            if (_children.Count != 0)
            {
                throw new InvalidOperationException("Root scheduling must be configured before Root creation.");
            }

            lock (_schedulingLock)
            {
                _rootSchedulingModes[sceneType] = schedulingMode;
            }
        }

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
            if (_children.Count != 0 || _fatalFailureHandler != null)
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
                    scheduler.Stop();
                }
            }

            foreach (IRootScheduler scheduler in schedulers)
            {
                if (!scheduler.Join(FATAL_CLEANUP_DEADLINE_MILLISECONDS))
                {
                    if (Log.Logger != null)
                    {
                        Log.Error($"Dedicated Root owner thread {scheduler.OwnerThreadId} did not exit before shutdown join timeout.");
                    }
                    foreach (Root root in new Dictionary<int, Root>(_children).Values)
                    {
                        if (root.SchedulingMode == ERootSchedulingMode.DedicatedThread)
                        {
                            return;
                        }
                    }
                }
            }

            foreach (var kv in new Dictionary<int, Root>(_children))
            {
                kv.Value.Dispose();
            }
            _children.Clear();
            _rootSchedulers.Clear();
        }
        
        internal void EarlyUpdate()
        {
            if (completeFatalCleanupIfStopping())
            {
                return;
            }

            _currentFrameSnapshot = createFrameSnapshot();
            UpdateTiming(ERootUpdatePhase.EarlyUpdate);
        }
        
        internal void Update()
        {
            if (completeFatalCleanupIfStopping())
            {
                return;
            }

            UpdateTiming(ERootUpdatePhase.Update);
        }

        internal void LateUpdate()
        {
            if (completeFatalCleanupIfStopping())
            {
                return;
            }

            UpdateTiming(ERootUpdatePhase.LateUpdate);
        }

        private RootFrameSnapshot _currentFrameSnapshot;

        private static RootFrameSnapshot createFrameSnapshot()
        {
            TimeInfo timeInfo = TimeInfo.Instance;
            return new RootFrameSnapshot(timeInfo.FrameTime, timeInfo.RealTimeSecondSinceStartup,
                timeInfo.ServerFrameTime());
        }

        private void UpdateTiming(ERootUpdatePhase phase)
        {
            int count = _updateQueue.Count;
            for (int i = 0; i < count; i++)
            {
                if (IsStopping)
                {
                    break;
                }

                var rootId =  _updateQueue.Dequeue();
                var item  = Get(rootId);
                
                if (item == null)
                {
                    continue;
                }

                IRootScheduler scheduler;
                lock (_schedulingLock)
                {
                    if (!_rootSchedulers.TryGetValue(rootId, out scheduler))
                    {
                        throw new InvalidOperationException($"Root {rootId} has no scheduler.");
                    }
                }

                if (item.IsDisposed)
                {
                    continue;
                }
                
                try
                {
                    scheduler.Dispatch(item, phase, _currentFrameSnapshot);
                }
                catch (Exception exception)
                {
                    if (item.InitializationState != ERootInitializationState.Unmanaged)
                    {
                        ReportFatal(exception);
                    }

                    throw;
                }
                finally
                {
                    // A propagated update failure must not silently remove a live Root from later frames.
                    _updateQueue.Enqueue(rootId);
                }
            }

            if (completeFatalCleanupIfStopping())
            {
                return;
            }
            
            while (_addQueue.Count > 0)
            {
                var rootId =  _addQueue.Dequeue();
                _updateQueue.Enqueue(rootId);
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


        /// <summary>Creates and initializes a Root without a Server initialization gate.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        public ETTask<int> Create(int id, int zone, ELogicSceneType sceneType, string name)
        {
            return Create(id, zone, sceneType, name, getRootSchedulingMode(sceneType), false);
        }

        /// <summary>Creates and initializes a Root, optionally gating its Server initialization.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="useInitializationGate">Whether to mount the initialization gate before invoking the handler.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        /// <exception cref="TaskAbortedException">The Server is stopping or initialization was canceled.</exception>
        public ETTask<int> Create(int id, int zone, ELogicSceneType sceneType, string name,
            bool useInitializationGate)
        {
            return Create(id, zone, sceneType, name, getRootSchedulingMode(sceneType), useInitializationGate);
        }

        /// <summary>Creates and initializes a Root using the specified owner scheduling mode.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for this Root.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        public ETTask<int> Create(int id, int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode)
        {
            return Create(id, zone, sceneType, name, schedulingMode, false);
        }

        /// <summary>Creates and initializes a Root using the specified owner scheduling mode.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for this Root.</param>
        /// <param name="useInitializationGate">Whether to mount the Server initialization gate before invoking the handler.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="TaskAbortedException">The Server is stopping or initialization was canceled.</exception>
        public ETTask<int> Create(int id, int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            validateRootSchedulingMode(schedulingMode);
            return createRoot(id, zone, sceneType, name, schedulingMode, useInitializationGate);
        }

        private static void validateRootSchedulingMode(ERootSchedulingMode schedulingMode)
        {
            if (!Enum.IsDefined(typeof(ERootSchedulingMode), schedulingMode))
            {
                throw new ArgumentOutOfRangeException(nameof(schedulingMode), schedulingMode,
                    "The Root scheduling mode is not supported.");
            }
        }

        private ERootSchedulingMode getRootSchedulingMode(ELogicSceneType sceneType)
        {
            lock (_schedulingLock)
            {
                return _rootSchedulingModes.TryGetValue(sceneType, out ERootSchedulingMode schedulingMode)
                    ? schedulingMode
                    : ERootSchedulingMode.MainThread;
            }
        }

        private async ETTask<int> createRoot(int id, int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            if (IsStopping)
            {
                throw new TaskAbortedException("Root creation was rejected because the Server is stopping.");
            }

            if (schedulingMode == ERootSchedulingMode.DedicatedThread)
            {
                return await createDedicated(id, zone, sceneType, name, useInitializationGate);
            }

            IRootScheduler scheduler = RootSchedulerFactory.Create(schedulingMode, id, name, _ownerThreadId,
                ReportFatal);
            var root = new Root(id, zone, sceneType, name);
            root.AssignScheduling(schedulingMode, scheduler.OwnerThreadId);
            root.AssignActualOwnerThreadId(scheduler.ActualOwnerThreadId);
            lock (_schedulingLock)
            {
                _rootSchedulers.Add(id, scheduler);
            }
            _children.Add(id, root);
            _addQueue.Enqueue(id);
            RootInitializationOperation initialization = null;
            if (useInitializationGate)
            {
                initialization = new RootInitializationOperation(this, root);
                _activeInitializations.Add(root, initialization);
            }
            
            try
            {
                if (useInitializationGate)
                {
                    root.BeginInitialization();
                }

                Log.Info($"[{name}][{sceneType}]:Create Scene Id={id} Zone={zone}");
                await EventSystem.Instance.Invoke<Invoke_RootInit, ETTask>((long)sceneType, new Invoke_RootInit()
                {
                    Root = root,
                    CancellationToken = initialization?.CancellationToken,
                });
                if (initialization?.CancellationToken.IsCancel() == true)
                {
                    throw new TaskAbortedException("Root initialization was canceled.", initialization.CancellationToken);
                }

                root.CompleteInitialization();
            }
            catch (Exception exception)
            {
                root.FailInitialization();
                if (useInitializationGate)
                {
                    ReportFatal(exception);
                }

                throw;
            }
            finally
            {
                if (initialization != null)
                {
                    initialization.Complete();
                    _activeInitializations.Remove(root);
                }
            }
            
            return id;
        }

        private void CompleteFatalCleanupOnOwnerThread()
        {
            if (_ownerThreadId != Environment.CurrentManagedThreadId)
            {
                Log.Error("Fatal Root cleanup was requested from a non-owner thread.");
                return;
            }

            if (Interlocked.Exchange(ref _fatalCancellationRequested, 1) == 0)
            {
                Volatile.Write(ref _fatalCancellationRequestedTimestamp, Stopwatch.GetTimestamp());
                foreach (RootInitializationOperation initialization in _activeInitializations.Values.ToArray())
                {
                    initialization.CancellationToken.Cancel();
                }
            }

            if (_activeInitializations.Count != 0)
            {
                if (FatalCancellationGraceExpired && Interlocked.Exchange(ref _fatalCancellationGraceWarningLogged, 1) == 0)
                {
                    foreach (RootInitializationOperation initialization in _activeInitializations.Values)
                    {
                        Log.Warning(
                            $"Root {initialization.Root.RootAddress} did not stop within the fatal cancellation grace period; resources remain live until process termination.");
                    }
                }

                return;
            }

            if (Interlocked.CompareExchange(ref _fatalCleanupCompleted, 1, 0) != 0)
            {
                return;
            }

            foreach (Root root in new List<Root>(_children.Values))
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

            _updateQueue.Clear();
            _addQueue.Clear();
            _fatalCleanupHandler?.Invoke();
        }
        
        /// <summary>Creates and initializes a Root with a generated identifier and no Server gate.</summary>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        public ETTask<int> Create(int zone, ELogicSceneType sceneType, string name)
        {
            return Create(zone, sceneType, name, getRootSchedulingMode(sceneType), false);
        }

        /// <summary>Creates and initializes a Root with a generated identifier.</summary>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="useInitializationGate">Whether to mount the initialization gate before invoking the handler.</param>
        /// <returns>The identifier after initialization succeeds.</returns>
        public ETTask<int> Create(int zone, ELogicSceneType sceneType, string name,
            bool useInitializationGate)
        {
            return Create(zone, sceneType, name, getRootSchedulingMode(sceneType), useInitializationGate);
        }

        /// <summary>Creates and initializes a Root with a generated identifier and the specified scheduling mode.</summary>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for this Root.</param>
        /// <returns>The generated identifier after initialization succeeds.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        public ETTask<int> Create(int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode)
        {
            return Create(zone, sceneType, name, schedulingMode, false);
        }

        /// <summary>Creates and initializes a Root with a generated identifier and the specified scheduling mode.</summary>
        /// <param name="zone">The Root zone.</param>
        /// <param name="sceneType">The initialization handler's scene type.</param>
        /// <param name="name">The Root name.</param>
        /// <param name="schedulingMode">The owner scheduling mode for this Root.</param>
        /// <param name="useInitializationGate">Whether to mount the Server initialization gate before invoking the handler.</param>
        /// <returns>The generated identifier after initialization succeeds.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="schedulingMode"/> is unsupported.</exception>
        /// <exception cref="TaskAbortedException">The Server is stopping or initialization was canceled.</exception>
        public ETTask<int> Create(int zone, ELogicSceneType sceneType, string name,
            ERootSchedulingMode schedulingMode, bool useInitializationGate)
        {
            validateRootSchedulingMode(schedulingMode);
            int id = ++idGenerator;
            return createRoot(id, zone, sceneType, name, schedulingMode, useInitializationGate);
        }

        private ETTask<int> createDedicated(int id, int zone, ELogicSceneType sceneType, string name,
            bool useInitializationGate)
        {
            int callerThreadId = Environment.CurrentManagedThreadId;
            SynchronizationContext callerContext = SynchronizationContext.Current;
            ETTask<int> result = ETTask<int>.Create();
            IRootScheduler rootScheduler = RootSchedulerFactory.Create(ERootSchedulingMode.DedicatedThread,
                id, name, callerThreadId, ReportFatal);
            if (rootScheduler is not IRootWorkerScheduler scheduler)
            {
                throw new InvalidOperationException("Dedicated scheduling requires a worker scheduler.");
            }
            lock (_schedulingLock)
            {
                _rootSchedulers.Add(id, scheduler);
            }

            try
            {
                scheduler.Start(() => initializeDedicated(scheduler, id, zone, sceneType, name,
                    useInitializationGate, callerThreadId, callerContext, result));
            }
            catch
            {
                lock (_schedulingLock)
                {
                    _rootSchedulers.Remove(id);
                }
                throw;
            }
            return result;
        }

        private async void initializeDedicated(IRootWorkerScheduler scheduler, int id, int zone,
            ELogicSceneType sceneType, string name, bool useInitializationGate, int callerThreadId,
            SynchronizationContext callerContext, ETTask<int> result)
        {
            Root root = null;
            RootInitializationOperation initialization = null;
            try
            {
                root = new Root(id, zone, sceneType, name);
                root.AssignScheduling(ERootSchedulingMode.DedicatedThread, scheduler.OwnerThreadId);
                root.AssignActualOwnerThreadId(scheduler.ActualOwnerThreadId);
                scheduler.SetRoot(root);
                lock (_children)
                {
                    _children.Add(id, root);
                }
                lock (_addQueue)
                {
                    _addQueue.Enqueue(id);
                }

                if (useInitializationGate)
                {
                    initialization = new RootInitializationOperation(this, root);
                    lock (_activeInitializations)
                    {
                        _activeInitializations.Add(root, initialization);
                    }
                    root.BeginInitialization();
                }

                await EventSystem.Instance.Invoke<Invoke_RootInit, ETTask>((long)sceneType,
                    new Invoke_RootInit
                    {
                        Root = root,
                        CancellationToken = initialization?.CancellationToken,
                    });
                if (initialization?.CancellationToken.IsCancel() == true)
                {
                    throw new TaskAbortedException("Root initialization was canceled.",
                        initialization.CancellationToken);
                }
                root.CompleteInitialization();
                initialization?.Complete();

                postTaskResult(callerThreadId, callerContext, result, id, null);
            }
            catch (Exception exception)
            {
                root?.FailInitialization();
                if (useInitializationGate)
                {
                    initialization?.Complete();
                    lock (_activeInitializations)
                    {
                        _activeInitializations.Remove(root);
                    }
                    lock (_children)
                    {
                        _children.Remove(id);
                    }
                    ReportFatal(exception);
                }
                postTaskResult(callerThreadId, callerContext, result, id, exception);
            }
        }

        private static void postTaskResult(int callerThreadId, SynchronizationContext callerContext,
            ETTask<int> result, int id, Exception exception)
        {
            Action complete = () =>
            {
                if (exception == null)
                {
                    result.SetResult(id);
                }
                else
                {
                    result.SetException(exception);
                }
            };

            if (Environment.CurrentManagedThreadId == callerThreadId || callerContext == null)
            {
                complete();
            }
            else
            {
                callerContext.Post(static state => ((Action)state)(), complete);
            }
        }

        /// <summary>Stops and removes a Root by identifier.</summary>
        /// <param name="id">The registered Root identifier.</param>
        public void Remove(int id)
        {
            IRootScheduler scheduler;
            lock (_schedulingLock)
            {
                _rootSchedulers.TryGetValue(id, out scheduler);
            }
            if (scheduler != null)
            {
                scheduler.Stop();
                if (!scheduler.Join(FATAL_CLEANUP_DEADLINE_MILLISECONDS))
                {
                    Log.Error($"Dedicated Root {id} did not exit before shutdown join timeout.");
                    return;
                }
                lock (_schedulingLock)
                {
                    _rootSchedulers.Remove(id);
                }
            }
            if (_children.Remove(id, out var root))
            {
                root.Dispose();
            }
        }

        /// <summary>Finds a registered Root by its identifier.</summary>
        /// <param name="id">The Root identifier.</param>
        /// <returns>The registered Root, or null if it is absent.</returns>
        public Root Get(int id)
        {
            _children.TryGetValue(id, out var root);
            return root;
        }

        private sealed class RootInitializationOperation
        {
            private readonly RootManager _manager;
            private readonly Root _root;
            private int _isComplete;
            // This timer reports fatal timeout independently of Root updates, which initialization may stall.
            private readonly System.Threading.Timer _timeoutTimer;

            public RootInitializationOperation(RootManager manager, Root root)
            {
                _manager = manager;
                _root = root;
                CancellationToken = new ETCancellationToken();
                _timeoutTimer = new System.Threading.Timer(onTimeout, this, ROOT_INITIALIZATION_TIMEOUT_MILLISECONDS,
                    Timeout.Infinite);
            }

            public ETCancellationToken CancellationToken { get; }
            public Root Root => _root;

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