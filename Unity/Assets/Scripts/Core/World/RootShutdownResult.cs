using System;
using System.Collections.Generic;

namespace Bliss
{
    /// <summary>Describes a Root owner still running when shutdown reaches its join deadline.</summary>
    public sealed class RootShutdownLiveOwner
    {
        internal RootShutdownLiveOwner(int rootId, int ownerThreadId, string description)
        {
            RootId = rootId;
            OwnerThreadId = ownerThreadId;
            Description = description;
        }

        /// <summary>The Root whose owner thread was still live.</summary>
        public int RootId { get; }
        /// <summary>The managed thread id of the owner that was still live, when known.</summary>
        public int OwnerThreadId { get; }
        /// <summary>The Root id, type and name used for shutdown diagnostics.</summary>
        public string Description { get; }
    }

    /// <summary>The terminal result of a normal RootManager shutdown attempt.</summary>
    public sealed class RootShutdownResult
    {
        private RootShutdownResult(bool succeeded, bool timedOut, Exception failure,
            IReadOnlyList<RootShutdownLiveOwner> liveOwners)
        {
            Succeeded = succeeded;
            TimedOut = timedOut;
            Failure = failure;
            LiveOwners = liveOwners;
        }

        /// <summary>Whether every owner exited, Root cleanup completed and shared dependencies were released.</summary>
        public bool Succeeded { get; }
        /// <summary>Whether shutdown reached its shared five-second deadline with owners still live.</summary>
        public bool TimedOut { get; }
        /// <summary>The fatal or cleanup failure that made shutdown fail, or null on success.</summary>
        public Exception Failure { get; }
        /// <summary>The owners still live when a timeout result was produced.</summary>
        public IReadOnlyList<RootShutdownLiveOwner> LiveOwners { get; }

        internal static RootShutdownResult success()
        {
            return new RootShutdownResult(true, false, null, Array.Empty<RootShutdownLiveOwner>());
        }

        internal static RootShutdownResult failed(Exception failure, bool timedOut = false,
            IReadOnlyList<RootShutdownLiveOwner> liveOwners = null)
        {
            if (failure == null)
            {
                throw new ArgumentNullException(nameof(failure));
            }
            return new RootShutdownResult(false, timedOut, failure,
                liveOwners ?? Array.Empty<RootShutdownLiveOwner>());
        }
    }
}
