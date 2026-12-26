using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace ET
{
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
    internal static class ETTaskOwnerDiagnostics
    {
        internal static void Validate(int ownerThreadId, string operation)
        {
            int currentThreadId = Environment.CurrentManagedThreadId;
            if (ownerThreadId != currentThreadId)
            {
                throw new InvalidOperationException(
                    $"{operation} must run on owner thread {ownerThreadId}; current thread is {currentThreadId}.");
            }
        }
    }
#endif

    [AsyncMethodBuilder(typeof (ETAsyncTaskMethodBuilder))]
    public class ETTask: ICriticalNotifyCompletion
    {
        public static Action<Exception> ExceptionHandler;
        
        public static ETTaskCompleted CompletedTask
        {
            get
            {
                return new ETTaskCompleted();
            }
        }

        private static readonly ConcurrentQueue<ETTask> queue = new();

        /// <summary>
        /// 请不要随便使用ETTask的对象池，除非你完全搞懂了ETTask!!!
        /// 假如开启了池,await之后不能再操作ETTask，否则可能操作到再次从池中分配出来的ETTask，产生灾难性的后果
        /// SetResult的时候请现将tcs置空，避免多次对同一个ETTask SetResult
        /// </summary>
        public static ETTask Create(bool fromPool = false)
        {
            ETTask task;
            if (!fromPool)
            {
                task =  new ETTask();
            }
            else if (!queue.TryDequeue(out task))
            {
                task = new ETTask() { fromPool = true };
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            task.ownerThreadId = Environment.CurrentManagedThreadId;
#endif
            return task;
        }

        private void Recycle()
        {
            if (!this.fromPool)
            {
                return;
            }
            
            this.state = AwaiterStatus.Pending;
            this.callback = null;
            // 太多了
            if (queue.Count > 1000)
            {
                return;
            }
            queue.Enqueue(this);
        }

        private bool fromPool;
        private AwaiterStatus state;
        private object callback; // Action or ExceptionDispatchInfo
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
        private int ownerThreadId = Environment.CurrentManagedThreadId;
#endif

        private ETTask()
        {
        }
        
        [DebuggerHidden]
        private async ETVoid InnerCoroutine()
        {
            await this;
        }

        [DebuggerHidden]
        public void Coroutine()
        {
            InnerCoroutine().Coroutine();
        }

        [DebuggerHidden]
        public ETTask GetAwaiter()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask.GetAwaiter");
#endif
            return this;
        }

        
        public bool IsCompleted
        {
            [DebuggerHidden]
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
                ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask.IsCompleted");
#endif
                return this.state != AwaiterStatus.Pending;
            }
        }

        [DebuggerHidden]
        public void UnsafeOnCompleted(Action action)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask.UnsafeOnCompleted");
#endif
            if (this.state != AwaiterStatus.Pending)
            {
                action?.Invoke();
                return;
            }

            this.callback = action;
        }

        [DebuggerHidden]
        public void OnCompleted(Action action)
        {
            this.UnsafeOnCompleted(action);
        }

        [DebuggerHidden]
        public void GetResult()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask.GetResult");
#endif
            switch (this.state)
            {
                case AwaiterStatus.Succeeded:
                    this.Recycle();
                    break;
                case AwaiterStatus.Faulted:
                    ExceptionDispatchInfo c = this.callback as ExceptionDispatchInfo;
                    this.callback = null;
                    this.Recycle();
                    c?.Throw();
                    break;
                default:
                    throw new NotSupportedException("ETTask does not allow call GetResult directly when task not completed. Please use 'await'.");
            }
        }

        [DebuggerHidden]
        public void SetResult()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask.SetResult");
#endif
            if (this.state != AwaiterStatus.Pending)
            {
                throw new InvalidOperationException("TaskT_TransitionToFinal_AlreadyCompleted");
            }

            this.state = AwaiterStatus.Succeeded;

            Action c = this.callback as Action;
            this.callback = null;
            c?.Invoke();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [DebuggerHidden]
        public void SetException(Exception e)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask.SetException");
#endif
            if (this.state != AwaiterStatus.Pending)
            {
                throw new InvalidOperationException("TaskT_TransitionToFinal_AlreadyCompleted");
            }

            this.state = AwaiterStatus.Faulted;

            Action c = this.callback as Action;
            this.callback = ExceptionDispatchInfo.Capture(e);
            c?.Invoke();
        }
    }

    [AsyncMethodBuilder(typeof (ETAsyncTaskMethodBuilder<>))]
    public class ETTask<T>: ICriticalNotifyCompletion
    {
        private static readonly ConcurrentQueue<ETTask<T>> queue = new();
        
        /// <summary>
        /// 请不要随便使用ETTask的对象池，除非你完全搞懂了ETTask!!!
        /// 假如开启了池,await之后不能再操作ETTask，否则可能操作到再次从池中分配出来的ETTask，产生灾难性的后果
        /// SetResult的时候请现将tcs置空，避免多次对同一个ETTask SetResult
        /// </summary>
        public static ETTask<T> Create(bool fromPool = false)
        {
            ETTask<T> task;
            
            if (!fromPool)
            {
                task = new ETTask<T>();
            }
            else if (!queue.TryDequeue(out task))
            {
                task = new ETTask<T>() {fromPool = true}; 
            }
            
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            task.ownerThreadId = Environment.CurrentManagedThreadId;
#endif
            return task;
        }
        
        private void Recycle()
        {
            if (!this.fromPool)
            {
                return;
            }
            this.callback = null;
            this.value = default;
            this.state = AwaiterStatus.Pending;
            // 太多了
            if (queue.Count > 1000)
            {
                return;
            }
            queue.Enqueue(this);
        }

        private bool fromPool;
        private AwaiterStatus state;
        private T value;
        private object callback; // Action or ExceptionDispatchInfo
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
        private int ownerThreadId = Environment.CurrentManagedThreadId;
#endif

        private ETTask()
        {
        }

        [DebuggerHidden]
        private async ETVoid InnerCoroutine()
        {
            await this;
        }

        [DebuggerHidden]
        public void Coroutine()
        {
            InnerCoroutine().Coroutine();
        }

        [DebuggerHidden]
        public ETTask<T> GetAwaiter()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask<T>.GetAwaiter");
#endif
            return this;
        }

        [DebuggerHidden]
        public T GetResult()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask<T>.GetResult");
#endif
            switch (this.state)
            {
                case AwaiterStatus.Succeeded:
                    T v = this.value;
                    this.Recycle();
                    return v;
                case AwaiterStatus.Faulted:
                    ExceptionDispatchInfo c = this.callback as ExceptionDispatchInfo;
                    this.callback = null;
                    this.Recycle();
                    c?.Throw();
                    return default;
                default:
                    throw new NotSupportedException("ETask does not allow call GetResult directly when task not completed. Please use 'await'.");
            }
        }


        public bool IsCompleted
        {
            [DebuggerHidden]
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
                ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask<T>.IsCompleted");
#endif
                return state != AwaiterStatus.Pending;
            }
        } 

        [DebuggerHidden]
        public void UnsafeOnCompleted(Action action)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask<T>.UnsafeOnCompleted");
#endif
            if (this.state != AwaiterStatus.Pending)
            {
                action?.Invoke();
                return;
            }

            this.callback = action;
        }

        [DebuggerHidden]
        public void OnCompleted(Action action)
        {
            this.UnsafeOnCompleted(action);
        }

        [DebuggerHidden]
        public void SetResult(T result)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask<T>.SetResult");
#endif
            if (this.state != AwaiterStatus.Pending)
            {
                throw new InvalidOperationException("TaskT_TransitionToFinal_AlreadyCompleted");
            }

            this.state = AwaiterStatus.Succeeded;

            this.value = result;

            Action c = this.callback as Action;
            this.callback = null;
            c?.Invoke();
        }
        
        [DebuggerHidden]
        public void SetException(Exception e)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || BLISS_ETTASK_OWNER_DIAGNOSTICS
            ETTaskOwnerDiagnostics.Validate(this.ownerThreadId, "ETTask<T>.SetException");
#endif
            if (this.state != AwaiterStatus.Pending)
            {
                throw new InvalidOperationException("TaskT_TransitionToFinal_AlreadyCompleted");
            }

            this.state = AwaiterStatus.Faulted;

            Action c = this.callback as Action;
            this.callback = ExceptionDispatchInfo.Capture(e);
            c?.Invoke();
        }
    }
}