using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Bliss
{
    public sealed class RootSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback callback, object state)> _queue = new ConcurrentQueue<(SendOrPostCallback callback, object state)>();
        private bool _closed;

        public override void Post(SendOrPostCallback callback, object state)
        {
            if (callback == null)
            {
                throw new ArgumentNullException(nameof(callback));
            }

            if (_closed)
            {
                throw new InvalidOperationException("The Root owner context is closed.");
            }

            _queue.Enqueue((callback, state));
        }

        public override void Send(SendOrPostCallback callback, object state)
        {
            throw new NotSupportedException("Synchronous dispatch to a Root owner is not supported.");
        }

        public void Close()
        {
            _closed = true;
        }

        public void Drain()
        {
            while (true)
            {
                (SendOrPostCallback callback, object state) work;
                if(!_queue.TryDequeue(out work))
                {
                    return;
                }
                work.callback(work.state);
            }
        }
    }
}