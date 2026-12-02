using System;

namespace Bliss
{
    internal sealed class MainThreadRootScheduler : IRootScheduler
    {
        private readonly int _ownerThreadId;

        public MainThreadRootScheduler(int ownerThreadId)
        {
            _ownerThreadId = ownerThreadId;
        }

        public int OwnerThreadId => _ownerThreadId;
        public int ActualOwnerThreadId => _ownerThreadId;

        public void Dispatch(Root root, ERootUpdatePhase phase, RootFrameSnapshot snapshot)
        {
            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                throw new InvalidOperationException(
                    $"Main-thread Root {root.RootAddress} was dispatched outside its owner thread.");
            }

            root.PublishFrameSnapshot(snapshot);
            switch (phase)
            {
                case ERootUpdatePhase.EarlyUpdate:
                    root.EarlyUpdate();
                    break;
                case ERootUpdatePhase.Update:
                    root.Update();
                    break;
                case ERootUpdatePhase.LateUpdate:
                    root.LateUpdate();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(phase), phase, "Unknown Root update phase.");
            }
        }

        public void Stop()
        {
        }

        public bool Join(int timeoutMilliseconds)
        {
            return true;
        }
    }
}
