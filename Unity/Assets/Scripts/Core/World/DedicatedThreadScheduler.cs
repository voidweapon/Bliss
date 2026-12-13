using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using ET;

namespace Bliss
{
    internal sealed class DedicatedThreadScheduler : IRootScheduler
    {
        private readonly Dictionary<int, DedicatedRootWorker> _workers = new Dictionary<int, DedicatedRootWorker>();
        /// <summary>
        /// Queued Root ID For Update
        /// </summary>
        private Queue<int> _updateQueue = new Queue<int>();

        /// <summary>
        /// Queued Root ID for add to child
        /// </summary>
        private Queue<int> _addQueue = new Queue<int>();

        // IDs awaiting removal from both scheduler queues.
        private readonly ConcurrentQueue<int> _retiredRoots = new ConcurrentQueue<int>();
        
        private readonly Action<Exception> _onFailure;
        private readonly RootManager _rootManager;

        public DedicatedThreadScheduler(RootManager rootManager, Action<Exception> onFailure)
        {
            _rootManager = rootManager ?? throw new ArgumentNullException(nameof(rootManager));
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
                _rootManager.completeRootRetirement(retiredRootId);
            }

            int count = _updateQueue.Count;
            for (int i = 0; i < count; i++)
            {
                var rootId = _updateQueue.Dequeue();
                var root = _rootManager.Get(rootId);
                if (root == null || root.IsDisposed)
                {
                    continue;
                }

                var worker = getWorker(rootId);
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

        public void Stop(int rootId)
        {
            getWorker(rootId).Stop();
        }

        public bool Join(int rootId, int timeoutMilliseconds)
        {
            DedicatedRootWorker worker = getWorker(rootId);
            if (!worker.Join(timeoutMilliseconds))
            {
                return false;
            }

            lock (_workers)
            {
                if (_workers.TryGetValue(rootId, out DedicatedRootWorker current) && ReferenceEquals(worker, current))
                {
                    _workers.Remove(rootId);
                }
            }
            return true;
        }

        public void StopAll()
        {
            foreach (KeyValuePair<int, DedicatedRootWorker> entry in getWorkersSnapshot())
            {
                entry.Value.Stop();
            }
        }

        public bool JoinAll(int timeoutMilliseconds)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            bool allJoined = true;
            foreach (KeyValuePair<int, DedicatedRootWorker> entry in getWorkersSnapshot())
            {
                int remaining = Math.Max(0, timeoutMilliseconds - (int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue));
                if (!Join(entry.Key, remaining))
                {
                    allJoined = false;
                }
            }
            return allJoined;
        }
        
        public void AddRoot(int rootId)
        {
            lock (_addQueue)
            {
                var root = _rootManager.Get(rootId);
                var work = new DedicatedRootWorker(rootId, root.Scene.Name, _onFailure);
                work.SetRoot(root);
                _workers.Add(rootId, work);
                _addQueue.Enqueue(rootId);
                Log.Info($"Added root with ID {rootId} to the dedicated thread scheduler.");
            }
        }

        public void Start(int rootId, SendOrPostCallback initialize, object state)
        {
            DedicatedRootWorker worker = getWorker(rootId);
            worker.Start(initialize, state);
        }

        internal void requestInitializationCancellation(int rootId, ETCancellationToken cancellationToken)
        {
            getWorker(rootId).requestInitializationCancellation(cancellationToken);
        }

        public void Retire(int rootId)
        {
            _retiredRoots.Enqueue(rootId);
        }

        private DedicatedRootWorker getWorker(int rootId)
        {
            lock (_workers)
            {
                return _workers.TryGetValue(rootId, out DedicatedRootWorker worker)
                    ? worker
                    : throw new InvalidOperationException($"Dedicated Root {rootId} has no worker.");
            }
        }

        private KeyValuePair<int, DedicatedRootWorker>[] getWorkersSnapshot()
        {
            lock (_workers)
            {
                KeyValuePair<int, DedicatedRootWorker>[] workers = new KeyValuePair<int, DedicatedRootWorker>[_workers.Count];
                int index = 0;
                foreach (KeyValuePair<int, DedicatedRootWorker> entry in _workers)
                {
                    workers[index++] = entry;
                }
                return workers;
            }
        }
    }

    internal sealed class DedicatedRootWorker : IRootWorkerScheduler
    {
        private const int POLL_INTERVAL_MILLISECONDS = 1;

        private readonly Thread _thread;
        private readonly object _frameLock = new object();
        private readonly ManualResetEventSlim _ownerReady = new ManualResetEventSlim(false);
        private readonly Action<Exception> _onFailure;
        private readonly ConcurrentQueue<ETCancellationToken> _initializationCancellations =
            new ConcurrentQueue<ETCancellationToken>();
        private RootFrameSnapshot _pendingFrame;
        private Root _root;
        private int _actualOwnerThreadId;
        private int _isStopping;
        private int _isJoined;
        public int ActualOwnerThreadId => Volatile.Read(ref _actualOwnerThreadId);
        public SynchronizationContext OwnerContext => _root.RootContext;
        
        public DedicatedRootWorker(int rootId, string rootName, Action<Exception> onFailure)
        {
            _onFailure = onFailure ?? throw new ArgumentNullException(nameof(onFailure));
            _thread = new Thread(run)
            {
                IsBackground = false,
                Name = $"Root-{rootId}-{rootName}",
            };
        }

        public void SetRoot(Root root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }
        
        public void Start(SendOrPostCallback initialize, object state)
        {
            _root.RootContext.Post(initialize, state);
            _thread.Start();
            _ownerReady.Wait();
        }
        

        public void Dispatch(ERootUpdatePhase phase, RootFrameSnapshot snapshot)
        {
            if (_root == null)
            {
                return;
            }

            if (phase != ERootUpdatePhase.EarlyUpdate)
            {
                return;
            }

            lock (_frameLock)
            {
                if (_pendingFrame != null)
                {
                    _root.RecordMergedPulse();
                }
                _pendingFrame = snapshot;
            }
        }

        public void Stop()
        {
            Interlocked.Exchange(ref _isStopping, 1);
        }

        internal void requestInitializationCancellation(ETCancellationToken cancellationToken)
        {
            _initializationCancellations.Enqueue(cancellationToken);
        }

        public bool Join(int timeoutMilliseconds)
        {
            if (!_thread.Join(timeoutMilliseconds))
            {
                return false;
            }

            if (Interlocked.Exchange(ref _isJoined, 1) == 0)
            {
                _ownerReady.Dispose();
            }
            return true;
        }

        private void run()
        {
            Volatile.Write(ref _actualOwnerThreadId, Environment.CurrentManagedThreadId);
            _root.AssignScheduling(ERootSchedulingMode.DedicatedThread, _actualOwnerThreadId);
            _ownerReady.Set();
            SynchronizationContext previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(_root.RootContext);
            try
            {
                while (Volatile.Read(ref _isStopping) == 0)
                {
                    while (_initializationCancellations.TryDequeue(out ETCancellationToken cancellationToken))
                    {
                        cancellationToken.Cancel();
                    }

                    RootFrameSnapshot snapshot = takePendingFrame();
                    if (snapshot == null)
                    {
                        Thread.Sleep(POLL_INTERVAL_MILLISECONDS);
                        continue;
                    }

                    Root root = _root;
                    if (root == null || root.IsDisposed)
                    {
                        continue;
                    }
                    
                    _root.RootContext.Drain();

                    try
                    {
                        root.PublishFrameSnapshot(snapshot);
                        root.EarlyUpdate();
                        root.Update();
                        root.LateUpdate();
                    }
                    catch (Exception exception)
                    {
                        _onFailure(exception);
                        Stop();
                    }
                }
                
                _root.RootContext.Close();
                _root.RootContext.Drain();
            }
            catch (Exception exception)
            {
                _onFailure(exception);
                Stop();
            }
            finally
            {
                try
                {
                    _root?.RootContext?.Close();
                    _root?.Dispose();
                }
                catch (Exception exception)
                {
                    _onFailure(exception);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }
            }
        }

        private RootFrameSnapshot takePendingFrame()
        {
            lock (_frameLock)
            {
                RootFrameSnapshot snapshot = _pendingFrame;
                _pendingFrame = null;
                return snapshot;
            }
        }
    }
}
