using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Bliss.Base;
using ET;

namespace Bliss
{
    internal sealed class MainThreadRootScheduler : IRootScheduler
    {
        /// <summary>
        /// Key  Root ID 
        /// </summary>
        private readonly Dictionary<int, MainThreadRootWorker> _workers = new Dictionary<int, MainThreadRootWorker>();

        /// <summary>
        /// Queued Root ID For Update
        /// </summary>
        private Queue<int> _updateQueue = new Queue<int>();

        /// <summary>
        /// Queued Root ID for add to child
        /// </summary>
        private Queue<int> _addQueue = new Queue<int>();

        // IDs awaiting removal from both scheduler queues and the worker registry.
        private readonly ConcurrentQueue<int> _retiredRoots = new ConcurrentQueue<int>();

        private readonly int _ownerThreadId;
        private readonly RootManager _rootManager;
        private readonly Action<Exception> _onFailure;
        private RootSynchronizationContext _synchronizationContext = new RootSynchronizationContext();

        public MainThreadRootScheduler(RootManager rootManager, int ownerThreadId, Action<Exception> onFailure)
        {
            _rootManager = rootManager ?? throw new ArgumentNullException(nameof(rootManager));
            _ownerThreadId = ownerThreadId;
            _onFailure = onFailure ?? throw new ArgumentNullException(nameof(onFailure));
        }

        public void Dispatch(ERootUpdatePhase phase, RootFrameSnapshot snapshot)
        {
            while (_retiredRoots.TryDequeue(out int retiredRootId))
            {
                RootSchedulerQueue.Remove(_updateQueue, retiredRootId);
                lock (_addQueue)
                {
                    RootSchedulerQueue.Remove(_addQueue, retiredRootId);
                }
                lock (_workers)
                {
                    if (!_workers.Remove(retiredRootId))
                    {
                        throw new InvalidOperationException($"Main-thread Root {retiredRootId} has no worker.");
                    }
                }
                _rootManager.completeRootRetirement(retiredRootId);
            }

            SynchronizationContext previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(_synchronizationContext);
                _synchronizationContext.Drain();

                int count = _updateQueue.Count;
                for (int i = 0; i < count; i++)
                {
                    var rootId = _updateQueue.Dequeue();
                    var root = _rootManager.Get(rootId);
                    if (root == null || root.IsDisposed)
                    {
                        continue;
                    }

                    var worker = GetWorker(rootId);
                    try
                    {
                        worker.Dispatch(phase, snapshot);
                    }
                    catch (Exception exception)
                    {
                        if (root.InitializationState != ERootInitializationState.Unmanaged)
                        {
                            _onFailure(exception);
                        }

                        throw;
                    }
                    finally
                    {
                        // A propagated update failure must not silently remove a live Root from later frames.
                        _updateQueue.Enqueue(rootId);
                    }
                }

                if (phase == ERootUpdatePhase.LateUpdate)
                {
                    lock (_addQueue)
                    {
                        while (_addQueue.Count > 0)
                        {
                            var rootId = _addQueue.Dequeue();
                            _updateQueue.Enqueue(rootId);
                        }
                    }
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public void Stop(int rootId)
        {
            GetWorker(rootId).Stop();
        }

        public bool Join(int rootId, int timeoutMilliseconds)
        {
            return true;
        }

        public void StopAll()
        {
            foreach (var entry in GetWorkersSnapshot())
            {
                entry.Value.Stop();
            }
        }

        public bool JoinAll(int timeoutMilliseconds)
        {
            return true;
        }

        /// <summary>The main-thread scheduler owns no joinable worker Roots; RootManager reports those roots itself.</summary>
        /// <returns>An empty array; live MainThread roots are included from RootManager's live-root snapshot.</returns>
        public int[] GetLiveOwnerRootIds()
        {
            return Array.Empty<int>();
        }

        public void AddRoot(int rootId)
        {
            lock (_addQueue)
            {
                var work = new MainThreadRootWorker(_ownerThreadId);
                work.SetRoot(_rootManager.Get(rootId));
                lock (_workers)
                {
                    _workers.Add(rootId, work);
                }
                _addQueue.Enqueue(rootId);
                Log.Info($"Added root with ID {rootId} to the main thread scheduler.");
            }
        }
        
        public void Start(int rootId, SendOrPostCallback initialize, object state)
        {
            GetWorker(rootId).Start(initialize, state);
        }

        public void Retire(int rootId)
        {
            _retiredRoots.Enqueue(rootId);
        }

        private MainThreadRootWorker GetWorker(int rootId)
        {
            lock (_workers)
            {
                return _workers.TryGetValue(rootId, out MainThreadRootWorker worker)
                    ? worker
                    : throw new InvalidOperationException($"Main-thread Root {rootId} has no worker.");
            }
        }
        
        private KeyValuePair<int, MainThreadRootWorker>[] GetWorkersSnapshot()
        {
            lock (_workers)
            {
                KeyValuePair<int, MainThreadRootWorker>[] workers = new KeyValuePair<int, MainThreadRootWorker>[_workers.Count];
                int index = 0;
                foreach (KeyValuePair<int, MainThreadRootWorker> entry in _workers)
                {
                    workers[index++] = entry;
                }
                return workers;
            }
        }
    }
    
    internal sealed class MainThreadRootWorker : IRootWorkerScheduler
    {
        public int ActualOwnerThreadId { get; }
        private Root _root;
        private bool _isStopping;
        public SynchronizationContext OwnerContext => _root.RootContext;
        
        public MainThreadRootWorker(int ownerThreadId)
        {
            ActualOwnerThreadId = ownerThreadId;
        }

        public void SetRoot(Root root)
        {
            ExceptionThrowHelper.ThrowIfNull(root);
            _root = root;
        }
        
        
        public void Start(SendOrPostCallback initialize, object state)
        {
            _root.AssignScheduling(ERootSchedulingMode.MainThread, Environment.CurrentManagedThreadId);
            _root.RootContext.Post(initialize, state);
        }
 

        public void Dispatch(ERootUpdatePhase phase, RootFrameSnapshot snapshot)
        {
            if (Environment.CurrentManagedThreadId != ActualOwnerThreadId)
            {
                throw new InvalidOperationException($"Main-thread Root {ActualOwnerThreadId} was dispatched outside its owner thread.");
            }
            
            SynchronizationContext previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(_root.RootContext);

                if (_isStopping)
                {
                    return;
                }

                using (TimeInfo.Instance.UseFrameSnapshot(snapshot.FrameTime, snapshot.RealTimeSecondSinceStartup, snapshot.ServerFrameTime))
                {
                    if (phase == ERootUpdatePhase.EarlyUpdate)
                    {
                        _root.PublishFrameSnapshot(snapshot);
                        _root.RootContext.Drain();
                    }

                    switch (phase)
                    {
                        case ERootUpdatePhase.EarlyUpdate:
                            _root.EarlyUpdate();
                            break;
                        case ERootUpdatePhase.Update:
                            _root.Update();
                            break;
                        case ERootUpdatePhase.LateUpdate:
                            _root.LateUpdate();
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(phase), phase, "Unknown Root update phase.");
                    }
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

        }

        public void Stop()
        {
            _isStopping = true;
        }

        public bool Join(int timeoutMilliseconds)
        {
            return true;
        }
    }
}
