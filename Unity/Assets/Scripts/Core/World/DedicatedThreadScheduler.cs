using System;
using System.Threading;

namespace Bliss
{
    internal sealed class DedicatedThreadScheduler : IRootWorkerScheduler
    {
        private const int POLL_INTERVAL_MILLISECONDS = 1;

        private readonly Thread _thread;
        private readonly object _frameLock = new object();
        private readonly ManualResetEventSlim _ownerReady = new ManualResetEventSlim(false);
        private readonly Action<Exception> _onFailure;
        private RootFrameSnapshot _pendingFrame;
        private Root _root;
        private Action _initialize;
        private int _actualOwnerThreadId;
        private int _isStopping;
        private int _isJoined;

        public DedicatedThreadScheduler(int rootId, string rootName, Action<Exception> onFailure)
        {
            _onFailure = onFailure ?? throw new ArgumentNullException(nameof(onFailure));
            _thread = new Thread(run)
            {
                IsBackground = false,
                Name = $"Root-{rootId}-{rootName}",
            };
        }

        public int OwnerThreadId => ActualOwnerThreadId;
        public int ActualOwnerThreadId => Volatile.Read(ref _actualOwnerThreadId);

        public void SetRoot(Root root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }

        public void Start(Action initialize)
        {
            _initialize = initialize ?? throw new ArgumentNullException(nameof(initialize));
            _thread.Start();
            _ownerReady.Wait();
        }

        public void Dispatch(Root root, ERootUpdatePhase phase, RootFrameSnapshot snapshot)
        {
            if (!ReferenceEquals(root, _root))
            {
                throw new InvalidOperationException("A dedicated scheduler can only dispatch its own Root.");
            }

            if (phase != ERootUpdatePhase.EarlyUpdate)
            {
                return;
            }

            lock (_frameLock)
            {
                if (_pendingFrame != null)
                {
                    root.RecordMergedPulse();
                }
                _pendingFrame = snapshot;
            }
        }

        public void Stop()
        {
            Interlocked.Exchange(ref _isStopping, 1);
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
            _ownerReady.Set();
            try
            {
                _initialize();
                while (Volatile.Read(ref _isStopping) == 0)
                {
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
            }
            catch (Exception exception)
            {
                _onFailure(exception);
                Stop();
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
