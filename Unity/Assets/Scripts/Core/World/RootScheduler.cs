using System;
using System.Collections.Generic;
using System.Threading;

namespace Bliss
{
    internal enum ERootUpdatePhase
    {
        EarlyUpdate,
        Update,
        LateUpdate,
    }

    internal sealed class RootOwnerSynchronizationContext : SynchronizationContext
    {
        private readonly Action<Action> _post;

        public RootOwnerSynchronizationContext(Action<Action> post)
        {
            _post = post ?? throw new ArgumentNullException(nameof(post));
        }

        public override void Post(SendOrPostCallback callback, object state)
        {
            if (callback == null)
            {
                throw new ArgumentNullException(nameof(callback));
            }
            _post(() => Run(this, () => callback(state)));
        }

        public override void Send(SendOrPostCallback callback, object state)
        {
            throw new NotSupportedException("Synchronous dispatch to a Root owner is not supported.");
        }

        public static void Run(SynchronizationContext context, Action action)
        {
            SynchronizationContext previous = Current;
            SetSynchronizationContext(context);
            try
            {
                action();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public static T Run<T>(SynchronizationContext context, Func<T> action)
        {
            SynchronizationContext previous = Current;
            SetSynchronizationContext(context);
            try
            {
                return action();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    internal interface IRootScheduler
    {
        void Dispatch(ERootUpdatePhase phase, RootFrameSnapshot snapshot);
        void Stop(int rootId);
        bool Join(int rootId, int timeoutMilliseconds);
        void StopAll();
        bool JoinAll(int timeoutMilliseconds);
        /// <summary>Returns the Root ids of owners the scheduler still holds, for timeout diagnostics.</summary>
        int[] GetLiveOwnerRootIds();
        void AddRoot(int rootId);
        void Start(int rootId, SendOrPostCallback initialize, object state);
        void Retire(int rootId);
    }

    internal static class RootSchedulerQueue
    {
        public static void Remove(Queue<int> queue, int rootId)
        {
            int count = queue.Count;
            for (int i = 0; i < count; i++)
            {
                int queuedId = queue.Dequeue();
                if (queuedId != rootId)
                {
                    queue.Enqueue(queuedId);
                }
            }
        }
    }

    internal interface IRootWorkerScheduler
    {
        int ActualOwnerThreadId { get; }
        void SetRoot(Root root);
        public void Start(SendOrPostCallback initialize, object state);
        void Dispatch(ERootUpdatePhase phase, RootFrameSnapshot snapshot);
        void Stop();
        bool Join(int timeoutMilliseconds);
    }

    internal static class RootSchedulerFactory
    {
        public static IRootScheduler Create(RootManager rootManager, ERootSchedulingMode mode, int mainThreadId, Action<Exception> onFailure)
        {
            return mode switch
            {
                ERootSchedulingMode.MainThread => new MainThreadRootScheduler(rootManager, mainThreadId, onFailure),
                ERootSchedulingMode.DedicatedThread => new DedicatedThreadScheduler(rootManager, onFailure),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported Root scheduling mode."),
            };
        }
    }
}
