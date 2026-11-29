using System.Diagnostics;
using ET;

namespace Bliss
{
    /// <summary>Tracks the monotonic deadline of one client login operation.</summary>
    public sealed class LoginDeadline : Entity, IUpdate, IDestroy
    {
        /// <summary>The elapsed time since the login started.</summary>
        public Stopwatch Elapsed;

        /// <summary>The maximum duration of the login in milliseconds.</summary>
        public long TimeoutMilliseconds;

        /// <summary>The cancellation source shared by the login's pending operations.</summary>
        public ETCancellationToken Cancellation;

        /// <summary>Whether the deadline has expired.</summary>
        public bool TimedOut;

        /// <summary>The elapsed millisecond at which the pending retry may resume.</summary>
        public long RetryAtMilliseconds;

        /// <summary>The pending retry delay, or null when no retry is waiting.</summary>
        public ETTask RetryWait;
    }
}
