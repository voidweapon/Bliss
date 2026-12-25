using System;
using System.Threading;

namespace Bliss
{
    /// <summary>Carries a signal-triggered normal shutdown request to the RootManager owner thread.</summary>
    public sealed class ServerShutdownSignal
    {
        private int _requested;

        /// <summary>Whether a shutdown has been requested.</summary>
        public bool IsRequested => Volatile.Read(ref _requested) != 0;

        /// <summary>Records a shutdown request and suppresses duplicate terminal signal handling.</summary>
        /// <returns>True for the first request only.</returns>
        public bool Request()
        {
            return Interlocked.Exchange(ref _requested, 1) == 0;
        }
    }

    /// <summary>Maps a terminal normal shutdown result to the process exit and watchdog policy.</summary>
    public static class ServerShutdownPolicy
    {
        /// <summary>Returns zero only for a successful shutdown; every timeout or failure is non-zero.</summary>
        /// <param name="result">The terminal shutdown result.</param>
        /// <returns>The process exit code for the result.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
        public static int ExitCode(RootShutdownResult result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }
            return result.Succeeded ? 0 : 1;
        }

        /// <summary>Returns the failure to give the final hard-exit watchdog after a failed shutdown.</summary>
        /// <param name="result">The terminal shutdown result.</param>
        /// <returns>The concrete shutdown failure.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The shutdown succeeded and needs no watchdog.</exception>
        public static Exception WatchdogFailure(RootShutdownResult result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }
            if (result.Succeeded)
            {
                throw new InvalidOperationException("A successful shutdown does not arm the hard-exit watchdog.");
            }
            return result.Failure ?? new TimeoutException("Root shutdown failed without a recorded cause.");
        }
    }
}

namespace Bliss
{
    /// <summary>Runs one signal-triggered normal shutdown on the manager owner and publishes its exit policy.</summary>
    public sealed class ServerShutdownCoordinator
    {
        private readonly RootManager _rootManager;
        private readonly ServerShutdownSignal _signal;
        private readonly Action<int> _setExitCode;
        private readonly Action<Exception> _armWatchdog;
        private bool _completed;

        /// <summary>Creates a coordinator for one RootManager and its terminal signal.</summary>
        /// <param name="rootManager">The manager whose Shutdown runs on the calling owner thread.</param>
        /// <param name="signal">The deduplicated shutdown signal.</param>
        /// <param name="setExitCode">Applies the terminal process exit code.</param>
        /// <param name="armWatchdog">Arms the final hard-exit watchdog with a shutdown failure.</param>
        /// <exception cref="ArgumentNullException">A dependency is null.</exception>
        public ServerShutdownCoordinator(RootManager rootManager, ServerShutdownSignal signal,
            Action<int> setExitCode, Action<Exception> armWatchdog)
        {
            _rootManager = rootManager ?? throw new ArgumentNullException(nameof(rootManager));
            _signal = signal ?? throw new ArgumentNullException(nameof(signal));
            _setExitCode = setExitCode ?? throw new ArgumentNullException(nameof(setExitCode));
            _armWatchdog = armWatchdog ?? throw new ArgumentNullException(nameof(armWatchdog));
        }

        /// <summary>The terminal result after this coordinator has completed a shutdown.</summary>
        public RootShutdownResult LastResult { get; private set; }

        /// <summary>Completes the pending signal on the calling manager owner exactly once.</summary>
        /// <returns>True when this call invoked Shutdown; false when no request is pending or it already completed.</returns>
        public bool TryCompletePendingShutdown()
        {
            if (!_signal.IsRequested || _completed)
            {
                return false;
            }

            _completed = true;
            RootShutdownResult result = _rootManager.Shutdown();
            LastResult = result;
            _setExitCode(ServerShutdownPolicy.ExitCode(result));
            if (!result.Succeeded && _rootManager.FatalException == null)
            {
                _armWatchdog(ServerShutdownPolicy.WatchdogFailure(result));
            }
            return true;
        }
    }
}
