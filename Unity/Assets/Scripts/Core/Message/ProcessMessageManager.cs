using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Bliss
{
    /// <summary>Describes whether an internal message was queued or why admission was rejected.</summary>
    public enum EProcessMessageEnqueueResult
    {
        /// <summary>The message was added to the target Root's queue.</summary>
        Enqueued,

        /// <summary>The message was rejected because the Server is stopping.</summary>
        RejectedWhileStopping,

        /// <summary>The Root is initializing or failed; an RPC rejection response may have been queued.</summary>
        RejectedRootNotReady,

        /// <summary>The message was rejected by the Root's internal initialization message policy.</summary>
        RejectedByInitializationPolicy,

        /// <summary>No live Root exists for the target identifier.</summary>
        TargetRootNotFound,

        /// <summary>A live Root exists, but its message route is not available.</summary>
        TargetRouteUnavailable,
    }

    public class ProcessMessageManager : Singleton<ProcessMessageManager>
    {
        /// <summary>Whether a message is one-way for shutdown disposition reporting.</summary>
        /// <param name="message">The internal message to classify.</param>
        /// <returns>True for a one-way message, false for a request or response carried on an RPC route.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
        public static bool IsOneWayMessage(MessageObject message)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }
            return message is not IResponse && (message is not IRequest || message is ILocationMessage);
        }

        /// <summary>Records a one-way message rejected or discarded at the shutdown boundary.</summary>
        /// <param name="root">The target Root whose shutdown discarded the message.</param>
        /// <param name="message">The discarded internal message.</param>
        /// <param name="reason">The stable shutdown disposition reason.</param>
        /// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
        public static void RecordDiscardedOneWayMessage(RootAddress root, MessageObject message, string reason)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }
            if (!IsOneWayMessage(message) || Log.Logger == null)
            {
                return;
            }
            Log.Warning($"Root {root} discarded one-way message {message.GetType().FullName} reason={reason}.");
        }

        // Root ID to the queue responsible for dispatching messages to that Root.
        private readonly ConcurrentDictionary<int, RootMessageQueue> _messageQueues = new();
        // Root ID to the live Root, including the interval before its message route is registered.
        private readonly ConcurrentDictionary<int, Root> _roots = new();
        // Serializes the final enqueue with stopping so no message is added after admission closes.
        private readonly object _enqueueAdmissionLock = new();
        private int _isStopping;

        /// <summary>Attempts to enqueue an internal message using the target Root as its sender.</summary>
        /// <param name="targetAddress">The destination Actor address.</param>
        /// <param name="message">The message to enqueue.</param>
        /// <returns>The enqueue outcome.</returns>
        public EProcessMessageEnqueueResult Enqueue(ActorAddress targetAddress, MessageObject message)
        {
            return Enqueue(targetAddress.RootAddress, targetAddress, message);
        }

        /// <summary>Captures the target Root and its route state at message receipt.</summary>
        /// <param name="rootId">The target Root identifier.</param>
        /// <returns>The admission snapshot, or null if the Root does not exist.</returns>
        public RootMessageAdmission CaptureAdmission(int rootId)
        {
            if (!_roots.TryGetValue(rootId, out Root root))
            {
                return null;
            }

            bool hasRoute = _messageQueues.TryGetValue(rootId, out RootMessageQueue queue) && queue.Root == root;
            return new RootMessageAdmission(root, root.InitializationSnapshot, hasRoute);
        }

        internal void trackRoot(Root root)
        {
            if (!_roots.TryAdd(root.Id, root) && _roots[root.Id] != root)
            {
                throw new System.InvalidOperationException($"Root {root.Id} is already registered.");
            }
        }

        internal void untrackRoot(Root root)
        {
            ((ICollection<KeyValuePair<int, Root>>)_roots).Remove(new KeyValuePair<int, Root>(root.Id, root));
        }
    
        /// <summary>Attempts to enqueue an internal message or rejects it according to Root lifecycle state.</summary>
        /// <param name="fromAddress">The Root that originated the message.</param>
        /// <param name="targetAddress">The destination Actor address.</param>
        /// <param name="message">The message to enqueue.</param>
        /// <returns>The enqueue outcome, distinguishing success from each admission rejection.</returns>
        public EProcessMessageEnqueueResult Enqueue(
            RootAddress fromAddress, ActorAddress targetAddress, MessageObject message)
        {
            if (Volatile.Read(ref _isStopping) != 0)
            {
                if (message is IResponse)
                {
                    return enqueueResponseWhileStopping(fromAddress, targetAddress, message);
                }
                RecordDiscardedOneWayMessage(targetAddress.RootAddress, message, "stopping-enqueue");
                return EProcessMessageEnqueueResult.RejectedWhileStopping;
            }

            if (RootManager.Instance?.IsStopping == true)
            {
                StopAcceptingMessages();
                if (message is IResponse)
                {
                    return enqueueResponseWhileStopping(fromAddress, targetAddress, message);
                }
                RecordDiscardedOneWayMessage(targetAddress.RootAddress, message, "stopping-enqueue");
                return EProcessMessageEnqueueResult.RejectedWhileStopping;
            }

            return enqueueMessage(fromAddress, targetAddress, message);
        }

        private EProcessMessageEnqueueResult enqueueMessage(
            RootAddress fromAddress, ActorAddress targetAddress, MessageObject message)
        {
            if(!_messageQueues.TryGetValue(targetAddress.Root, out var queue))
            {
                if (_roots.TryGetValue(targetAddress.Root, out Root targetRoot))
                {
                    ERootInitializationState state = targetRoot.InitializationState;
                    if (state == ERootInitializationState.Initializing || state == ERootInitializationState.Failed)
                    {
                        rejectMessage(targetAddress.RootAddress, fromAddress, message, ErrorCode.ERR_ROOT_NOT_READY);
                        return EProcessMessageEnqueueResult.RejectedRootNotReady;
                    }

                    return EProcessMessageEnqueueResult.TargetRouteUnavailable;
                }

                return EProcessMessageEnqueueResult.TargetRootNotFound;
            }
        
            lock (queue)
            {
                if (!queue.IsRegistered)
                {
                    return EProcessMessageEnqueueResult.TargetRouteUnavailable;
                }
                RootInitializationSnapshot snapshot = queue.Root.InitializationSnapshot;
                bool isOneWay = message is not IResponse && (message is not IRequest || message is ILocationMessage);
                bool isRpcRequest = message is IRequest && message is not ILocationMessage;
                if (snapshot.State == ERootInitializationState.Initializing && isRpcRequest)
                {
                    rejectMessage(targetAddress.RootAddress, fromAddress, message, ErrorCode.ERR_ROOT_NOT_READY);
                    return EProcessMessageEnqueueResult.RejectedRootNotReady;
                }

                if (snapshot.State != ERootInitializationState.Failed || message is IResponse)
                {
                    if (snapshot.State == ERootInitializationState.Initializing && isOneWay
                        && !snapshot.MessagePolicy.Allows(message.GetType(), ERootMessageIngress.Internal))
                    {
                        Log.Warning($"Root {targetAddress.RootAddress} rejected internal message {message.GetType().FullName} from {fromAddress}");
                        return EProcessMessageEnqueueResult.RejectedByInitializationPolicy;
                    }

                    lock (_enqueueAdmissionLock)
                    {
                        if (_isStopping != 0 || RootManager.Instance?.IsStopping == true)
                        {
                            if (message is not IResponse)
                            {
                                RecordDiscardedOneWayMessage(targetAddress.RootAddress, message, "stopping-enqueue");
                                return EProcessMessageEnqueueResult.RejectedWhileStopping;
                            }
                        }

                        queue.Messages.Enqueue(new ProcessMessageInfo()
                        {
                            TargetAddress = new ActorAddress(fromAddress, targetAddress.InstanceId),
                            MessageObject = message,
                            InitializationSnapshot = snapshot,
                        });
                    }
                    return EProcessMessageEnqueueResult.Enqueued;
                }
            }

            rejectMessage(targetAddress.RootAddress, fromAddress, message, ErrorCode.ERR_ROOT_NOT_READY);
            return EProcessMessageEnqueueResult.RejectedRootNotReady;
        }

        private EProcessMessageEnqueueResult enqueueResponseWhileStopping(
            RootAddress fromAddress, ActorAddress targetAddress, MessageObject response)
        {
            if (!_messageQueues.TryGetValue(targetAddress.Root, out RootMessageQueue queue))
            {
                return EProcessMessageEnqueueResult.TargetRootNotFound;
            }

            lock (queue)
            {
                if (!queue.IsRegistered)
                {
                    return EProcessMessageEnqueueResult.TargetRouteUnavailable;
                }
                queue.Messages.Enqueue(new ProcessMessageInfo()
                {
                    TargetAddress = new ActorAddress(fromAddress, targetAddress.InstanceId),
                    MessageObject = response,
                    InitializationSnapshot = queue.Root.InitializationSnapshot,
                });
            }
            return EProcessMessageEnqueueResult.Enqueued;
        }

        internal void discardUndeliveredForStopping(RootAddress target, ProcessMessageInfo info, string reason)
        {
            MessageObject message = info.MessageObject;
            if (message is IResponse)
            {
                return;
            }

            if (message is IRequest request && message is not ILocationMessage)
            {
                MessageObject response = (MessageObject)MessageOpcodeManager.Instance.CreateResponseBy(
                    request.GetType(), request.RpcId, ErrorCode.ERR_TASK_ABORTED);
                EProcessMessageEnqueueResult result = Enqueue(target, info.TargetAddress, response);
                if (result != EProcessMessageEnqueueResult.Enqueued)
                {
                    Log.Warning(
                        $"Root {target} could not deliver shutdown failure for message {message.GetType().FullName} " +
                        $"from {info.TargetAddress.RootAddress} reason={reason} result={result}.");
                }
                return;
            }

            RecordDiscardedOneWayMessage(target, message, reason);
        }

        internal void StopAcceptingMessages()
        {
            lock (_enqueueAdmissionLock)
            {
                Volatile.Write(ref _isStopping, 1);
            }
        }

        internal void rejectFailedMessages(Root root)
        {
            if (!_messageQueues.TryGetValue(root.Id, out RootMessageQueue queue) || queue.Root != root)
            {
                return;
            }

            List<ProcessMessageInfo> pending = new List<ProcessMessageInfo>();
            List<ProcessMessageInfo> pendingResponses = new List<ProcessMessageInfo>();
            lock (queue)
            {
                while (queue.Messages.TryDequeue(out ProcessMessageInfo message))
                {
                    if (message.MessageObject is IResponse)
                    {
                        pendingResponses.Add(message);
                        continue;
                    }

                    pending.Add(message);
                }

                foreach (ProcessMessageInfo response in pendingResponses)
                {
                    queue.Messages.Enqueue(response);
                }
            }

            foreach (ProcessMessageInfo message in pending)
            {
                rejectMessage(root.RootAddress, message.TargetAddress.RootAddress, message.MessageObject,
                    ErrorCode.ERR_ROOT_NOT_READY);
            }
        }

        private void rejectMessage(RootAddress target, RootAddress from, MessageObject message, int error)
        {
            if (message is IResponse)
            {
                return;
            }

            if (message is IRequest request && message is not ILocationMessage)
            {
                MessageObject rejection = (MessageObject)MessageOpcodeManager.Instance.CreateResponseBy(
                    request.GetType(), request.RpcId, error);
                EProcessMessageEnqueueResult enqueueResult =
                    Enqueue(target, new ActorAddress(from), rejection);
                if (enqueueResult != EProcessMessageEnqueueResult.Enqueued)
                {
                    Log.Warning(
                        $"Root {target} could not reply to {from} for rejected internal message {message.GetType().FullName}: {enqueueResult}.");
                }
                return;
            }

            Log.Warning($"Root {target} rejected internal message {message.GetType().FullName} from {from}");
        }

        public void Fetch(int processId, List<ProcessMessageInfo> list, int maxCount)
        {
            if(!_messageQueues.TryGetValue(processId, out var queue))
            {
                return;
            }

            for (int i = 0; i < maxCount; i++)
            {
                if (!queue.Messages.TryDequeue(out var info))
                {
                    break;
                }
            
                list.Add(info);
            }
        }

        /// <summary>Registers a Root as the owner of its internal message queue.</summary>
        /// <param name="root">The Root whose messages are to be routed.</param>
        /// <exception cref="System.ArgumentNullException"><paramref name="root"/> is null.</exception>
        /// <exception cref="System.InvalidOperationException">Another Root uses the identifier, or a route is already registered for it.</exception>
        public void Register(Root root)
        {
            if (root == null)
            {
                throw new System.ArgumentNullException(nameof(root));
            }
            trackRoot(root);
            if (!_messageQueues.TryAdd(root.Id, new RootMessageQueue(root)))
            {
                throw new System.InvalidOperationException($"Root {root.Id} already has a message route.");
            }
        }

        /// <summary>Removes a Root's route and rejects messages still awaiting delivery.</summary>
        /// <param name="root">The Root that owns the route.</param>
        /// <exception cref="System.ArgumentNullException"><paramref name="root"/> is null.</exception>
        public void Unregister(Root root)
        {
            unregister(root, null);
        }

        internal void Unregister(Root root, Action<IResponse> responseHandler)
        {
            unregister(root, responseHandler);
        }

        private void unregister(Root root, Action<IResponse> responseHandler)
        {
            if (root == null)
            {
                throw new System.ArgumentNullException(nameof(root));
            }
            if (!_messageQueues.TryGetValue(root.Id, out RootMessageQueue queue) || queue.Root != root)
            {
                return;
            }

            List<ProcessMessageInfo> pending = new List<ProcessMessageInfo>();
            lock (queue)
            {
                queue.IsRegistered = false;
                _messageQueues.TryRemove(root.Id, out _);
                while (queue.Messages.TryDequeue(out ProcessMessageInfo message))
                {
                    pending.Add(message);
                }
            }

            bool stopping = RootManager.Instance?.IsStopping == true;
            foreach (ProcessMessageInfo message in pending)
            {
                if (stopping)
                {
                    if (message.MessageObject is IResponse response && responseHandler != null)
                    {
                        responseHandler(response);
                        continue;
                    }
                    discardUndeliveredForStopping(root.RootAddress, message, "stopping-unregister");
                    continue;
                }

                rejectMessage(root.RootAddress, message.TargetAddress.RootAddress, message.MessageObject,
                    ErrorCode.ERR_ACTOR_NOT_FOUND);
            }
        }

        private sealed class RootMessageQueue
        {
            public RootMessageQueue(Root root)
            {
                Root = root;
            }

            public Root Root { get; }
            public bool IsRegistered { get; set; } = true;
            public ConcurrentQueue<ProcessMessageInfo> Messages { get; } = new ConcurrentQueue<ProcessMessageInfo>();
        }
    }

    /// <summary>The destination Root and routing state captured when a message arrived.</summary>
    public sealed class RootMessageAdmission
    {
        internal RootMessageAdmission(Root root, RootInitializationSnapshot snapshot, bool hasRoute)
        {
            Root = root;
            Snapshot = snapshot;
            HasRoute = hasRoute;
        }

        /// <summary>The Root instance that existed when the message arrived.</summary>
        public Root Root { get; }
        /// <summary>The Root's initialization state and policy at receipt.</summary>
        public RootInitializationSnapshot Snapshot { get; }
        /// <summary>Whether the Root's message route was registered at receipt.</summary>
        public bool HasRoute { get; }
    }

    public struct ProcessMessageInfo
    {
        public ActorAddress TargetAddress;
        public MessageObject MessageObject;
        /// <summary>The target Root's admission state at enqueue time.</summary>
        public RootInitializationSnapshot InitializationSnapshot;
    }
}