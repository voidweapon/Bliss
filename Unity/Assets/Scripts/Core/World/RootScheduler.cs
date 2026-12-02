using System;

namespace Bliss
{
    internal enum ERootUpdatePhase
    {
        EarlyUpdate,
        Update,
        LateUpdate,
    }

    internal interface IRootScheduler
    {
        int OwnerThreadId { get; }
        int ActualOwnerThreadId { get; }
        void Dispatch(Root root, ERootUpdatePhase phase, RootFrameSnapshot snapshot);
        void Stop();
        bool Join(int timeoutMilliseconds);
    }

    internal interface IRootWorkerScheduler : IRootScheduler
    {
        void SetRoot(Root root);
        void Start(Action initialize);
    }

    internal static class RootSchedulerFactory
    {
        public static IRootScheduler Create(ERootSchedulingMode mode, int rootId, string rootName,
            int mainThreadId, Action<Exception> onFailure)
        {
            return mode switch
            {
                ERootSchedulingMode.MainThread => new MainThreadRootScheduler(mainThreadId),
                ERootSchedulingMode.DedicatedThread =>
                    new DedicatedThreadScheduler(rootId, rootName, onFailure),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported Root scheduling mode."),
            };
        }
    }
}
