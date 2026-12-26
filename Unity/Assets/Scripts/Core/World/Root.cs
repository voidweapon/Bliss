using System;
using System.Collections.Generic;
using System.Threading;

namespace Bliss
{
    /// <summary>Scheduling mode for a top-level Root and roots created below it.</summary>
    public enum ERootSchedulingMode
    {
        /// <summary>Updates are dispatched by the World on the main thread.</summary>
        MainThread,

        /// <summary>Updates are dispatched by one long-lived dedicated thread owned by the top-level Root.</summary>
        DedicatedThread,
    }

    /// <summary>A frame-time snapshot published to a dedicated Root update cycle.</summary>
    public sealed class RootFrameSnapshot
    {
        /// <summary>Creates an immutable Root frame snapshot.</summary>
        public RootFrameSnapshot(long frameTime, float realTimeSecondSinceStartup, long serverFrameTime)
        {
            FrameTime = frameTime;
            RealTimeSecondSinceStartup = realTimeSecondSinceStartup;
            ServerFrameTime = serverFrameTime;
        }

        /// <summary>Frame timestamp in milliseconds.</summary>
        public long FrameTime { get; }

        /// <summary>Realtime seconds elapsed since process startup.</summary>
        public float RealTimeSecondSinceStartup { get; }

        /// <summary>Server frame timestamp in milliseconds.</summary>
        public long ServerFrameTime { get; }
    }

    /// <summary>Initialization status for a Root using the Server readiness gate.</summary>
    public enum ERootInitializationState
    {
        /// <summary>The Root does not use Server initialization gating.</summary>
        Unmanaged,
        /// <summary>The Root is initializing and ordinary updates are restricted.</summary>
        Initializing,
        /// <summary>The Root completed its initialization.</summary>
        Ready,
        /// <summary>The Root initialization failed and remains closed.</summary>
        Failed,
    }

    /// <summary>An immutable, atomically published view of a Root's initialization admission.</summary>
    public sealed class RootInitializationSnapshot
    {
        internal RootInitializationSnapshot(ERootInitializationState state, RootInitializationMessagePolicy messagePolicy)
        {
            State = state;
            MessagePolicy = messagePolicy;
        }

        /// <summary>The Root state when this snapshot was published.</summary>
        public ERootInitializationState State { get; }

        /// <summary>The initialization message policy associated with this state.</summary>
        public RootInitializationMessagePolicy MessagePolicy { get; }
    }

    public class Root : IDisposable
    {
        public int Id { get; private set; }
        public int Zone { get; private set; }

        public int Process => Options.Instance.Process;
        
        public RootAddress RootAddress => new RootAddress(Process, Id);
        
        
        public LogicScene Scene { get; private set; }
        
        public bool IsDisposed { get; private set; }

        private volatile RootInitializationSnapshot _initializationSnapshot =
            new RootInitializationSnapshot(ERootInitializationState.Unmanaged, RootInitializationMessagePolicy.Empty);

        /// <summary>The Root's Server initialization state, or Unmanaged for ungated Roots.</summary>
        public ERootInitializationState InitializationState
        {
            get => _initializationSnapshot.State;
            private set => _initializationSnapshot = new RootInitializationSnapshot(value, _initializationSnapshot.MessagePolicy);
        }

        /// <summary>The current atomic initialization state and message policy.</summary>
        public RootInitializationSnapshot InitializationSnapshot => _initializationSnapshot;

        /// <summary>The immutable message policy snapshot for this Root's initialization.</summary>
        public RootInitializationMessagePolicy InitializationMessagePolicy => _initializationSnapshot.MessagePolicy;

        internal void SetInitializationMessagePolicy(RootInitializationMessagePolicy policy)
        {
            assertOwnerThread();
            _initializationSnapshot = new RootInitializationSnapshot(_initializationSnapshot.State, policy);
        }

        public Root RootNode { get; private set; }
        internal RootSynchronizationContext RootContext { get; private set; }

        /// <summary>
        /// Root ID -> Child Root
        /// </summary>
        private Dictionary<int, Root> _children = new Dictionary<int, Root>();
        
        /// <summary>
        /// Queued Root ID For Update
        /// </summary>
        private Queue<int> _updateQueue = new Queue<int>();
        
        /// <summary>
        /// Queued Root ID for add to child
        /// </summary>
        private Queue<int> _addQueue = new Queue<int>();
        private Queue<int> _removeQueue = new Queue<int>();
        
        public EntitySystem EntitySystem { get; private set; }

        /// <summary>Immutable scheduling mode assigned when the top-level Root is created.</summary>
        public ERootSchedulingMode SchedulingMode { get; private set; } = ERootSchedulingMode.MainThread;

        /// <summary>Managed thread identifier that owns this Root and all descendant Roots.</summary>
        public int OwnerThreadId { get; private set; }

        /// <summary>Runtime managed thread identifier, when dedicated scheduling assigns an OS worker.</summary>
        public int ActualOwnerThreadId => OwnerThreadId;

        private RootFrameSnapshot frameSnapshot;
        private int mergedPulseCount;

        /// <summary>Latest frame snapshot published to this Root.</summary>
        public RootFrameSnapshot FrameSnapshot => Volatile.Read(ref frameSnapshot);

        /// <summary>Number of frame pulses merged while this Root had one already pending.</summary>
        public int MergedPulseCount => Volatile.Read(ref mergedPulseCount);

        private bool _schedulingAssigned;
        private bool _ownerContextAssigned;

        internal void AssignScheduling(ERootSchedulingMode schedulingMode, int ownerThreadId)
        {
            if (_schedulingAssigned)
            {
                throw new InvalidOperationException($"Root {Id} cannot change its owner or scheduling mode.");
            }
            _schedulingAssigned = true;
            SchedulingMode = schedulingMode;
            OwnerThreadId = ownerThreadId;
            Log.Info($"[Root] Work in Thread {ownerThreadId}");
        }

        internal void AssignOwnerContext(RootSynchronizationContext context)
        {
            if (_ownerContextAssigned)
            {
                throw new InvalidOperationException($"Root {Id} cannot change its owner context.");
            }
            _ownerContextAssigned = true;
            RootContext = context;
        }

        internal void PublishFrameSnapshot(RootFrameSnapshot snapshot)
        {
            assertOwnerThread();
            Volatile.Write(ref frameSnapshot, snapshot);
        }

        internal void RecordMergedPulse()
        {
            Interlocked.Increment(ref mergedPulseCount);
        }
        

        internal Root(int id, 
            int zone,
            ELogicSceneType sceneType, 
            string name) 
        {
            Id = id;
            Zone = zone;
            Scene = new LogicScene(this, id, ActorAddress.CFirstInstanceId, sceneType, name);
            RootNode = this;
            EntitySystem = new EntitySystem(this);
            AssignOwnerContext(new RootSynchronizationContext());
        }

        internal Root(int id, 
            int zone, 
            ELogicSceneType sceneType, 
            string name, 
            ERootSchedulingMode schedulingMode, 
            int ownerThreadId, 
            RootSynchronizationContext context)
        {
            Id = id;
            Zone = zone;
            Scene = new LogicScene(this, id, ActorAddress.CFirstInstanceId, sceneType, name);
            RootNode = this;
            EntitySystem = new EntitySystem(this);
            AssignScheduling(schedulingMode, ownerThreadId);
            AssignOwnerContext(context);
        }

        /// <summary>Begins fail-closed initialization before registering routes or listeners.</summary>
        /// <exception cref="InvalidOperationException">The Root is disposed, already initializing, or already has a gate.</exception>
        public void BeginInitialization()
        {
            assertOwnerThread();
            if (IsDisposed || InitializationState != ERootInitializationState.Unmanaged)
            {
                throw new InvalidOperationException("The Root cannot begin initialization.");
            }

            if (Scene.GetComponent<RootInitializationGateComponent>() != null)
            {
                throw new InvalidOperationException("The Root already has an initialization gate.");
            }

            InitializationState = ERootInitializationState.Initializing;
            ProcessMessageManager.Instance?.trackRoot(this);
            Scene.AddComponent<RootInitializationGateComponent>();
        }

        internal void CompleteInitialization()
        {
            assertOwnerThread();
            if (InitializationState != ERootInitializationState.Initializing)
            {
                return;
            }

            if (IsDisposed || Scene.GetComponent<RootInitializationGateComponent>() == null)
            {
                throw new InvalidOperationException("The initializing Root has no live initialization gate.");
            }

            Scene.RemoveComponent<RootInitializationGateComponent>();
            InitializationState = ERootInitializationState.Ready;
        }

        internal void FailInitialization()
        {
            assertOwnerThread();
            if (InitializationState == ERootInitializationState.Initializing)
            {
                InitializationState = ERootInitializationState.Failed;
                ProcessMessageManager.Instance?.rejectFailedMessages(this);
            }
        }

        internal RootInitializationGateComponent GetInitializationGate()
        {
            assertOwnerThread();
            RootInitializationGateComponent gate = Scene.GetComponent<RootInitializationGateComponent>();
            if (InitializationState == ERootInitializationState.Initializing && gate == null)
            {
                throw new InvalidOperationException("The initializing Root has no initialization gate.");
            }

            return gate;
        }

        public Root CreateChild(int id, ELogicSceneType sceneType, string name)
        {
            assertOwnerThread();
            var childRoot =  new Root(id, Zone, sceneType, name, RootNode.SchedulingMode, RootNode.OwnerThreadId, RootNode.RootContext);
            childRoot.RootNode = this.RootNode;
            _children.Add(id, childRoot);
            _addQueue.Enqueue(id);
            return childRoot;
        }

        internal void assertOwnerThread()
        {
            int currentThreadId = Environment.CurrentManagedThreadId;
            if (currentThreadId != OwnerThreadId)
            {
                throw new InvalidOperationException(
                    $"Root {Id} is owned by thread {OwnerThreadId}; current thread is {currentThreadId}.");
            }
        }

        public Root Get(int id)
        {
            assertOwnerThread();
            _children.TryGetValue(id, out var child);
            return child;
        }

        public void RemoveLate(int id)
        {
            assertOwnerThread();
            _removeQueue.Enqueue(id);
        }

        internal void EarlyUpdate()
        {
            assertOwnerThread();
            EntitySystem.EarlyUpdate();
            
            UpdateTiming(TimingEarly);

            void TimingEarly(Root root)
            {
                root.EarlyUpdate();
            }
        }
        
        internal void Update()
        {
            assertOwnerThread();
            EntitySystem.Update();
            
            UpdateTiming(TimingUpdate);

            void TimingUpdate(Root root)
            {
                root.Update();
            }
        }

        internal void LateUpdate()
        {
            assertOwnerThread();
            EntitySystem.LateUpdate();
            
            UpdateTiming(TimingLate);

            void TimingLate(Root root)
            {
                root.LateUpdate();
            }
        }
        
        private void UpdateTiming(Action<Root> updateAction)
        {
            RootFrameSnapshot snapshot = FrameSnapshot;
            int count = _updateQueue.Count;
            for (int i = 0; i < count; i++)
            {
                var rootId =  _updateQueue.Dequeue();
                var item  = Get(rootId);
                
                if (item == null)
                {
                    continue;
                }

                if (item.IsDisposed)
                {
                    continue;
                }

                if (snapshot != null)
                {
                    item.PublishFrameSnapshot(snapshot);
                }
                
                try
                {
                    updateAction(item);
                }
                finally
                {
                    // Preserve child scheduling when an update reports a failure to the parent.
                    _updateQueue.Enqueue(rootId);
                }
            }
            
            while (_removeQueue.Count > 0)
            {
                var rootId =  _removeQueue.Dequeue();
                if (_children.Remove(rootId, out var child))
                {
                    child.Dispose();
                }
            }

            while (_addQueue.Count > 0)
            {
                var rootId =  _addQueue.Dequeue();
                _updateQueue.Enqueue(rootId);
            }
        }
        
        
        
        public void Dispose()
        {
            assertOwnerThread();
            disposeCore();
        }

        /// <summary>Disposes a Root that failed before a scheduler could assign an owner thread.</summary>
        internal void DisposeUnassigned()
        {
            if (OwnerThreadId != 0)
            {
                throw new InvalidOperationException($"Root {Id} already has an owner and must be disposed on that owner.");
            }

            disposeCore();
        }

        private void disposeCore()
        {
            if (IsDisposed)
            {
                return;
            }
            
            IsDisposed = true;
            ProcessMessageManager.Instance?.untrackRoot(this);

            // A parent's resources can own references used by its descendants; release children first.
            foreach (var child in _children.Values)
            {
                child.Dispose();
            }
            _children.Clear();

            Scene.Dispose();
        }
    }
}
