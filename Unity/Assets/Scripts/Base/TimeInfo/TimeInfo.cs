using System;
using System.Runtime.CompilerServices;
using System.Threading;

[assembly: InternalsVisibleTo("Core")]
[assembly: InternalsVisibleTo("Bliss.Core")]

namespace Bliss
{
    public class TimeInfo
    {
        
        private static TimeInfo instance;
        public static TimeInfo Instance
        {
            get
            {
                if (instance == null) 
                    instance = new TimeInfo(); 
                return instance;
            }
        }
        
        private DateTime dt1970;
        private DateTime dt;
        
        
        private int timeZone;
        public int TimeZone
        {
            get
            {
                return this.timeZone;
            }
            set
            {
                this.timeZone = value;
                dt = dt1970.AddHours(TimeZone);
            }
        }

        
        private long serverMinusClientTime;

        /// <summary>Gets or sets the server-minus-client clock offset used by server-time queries.</summary>
        /// <remarks>The ping path may set this value. Each access is one atomic field read/write; it is not a cross-field snapshot.</remarks>
        public long ServerMinusClientTime
        {
            private get => Volatile.Read(ref serverMinusClientTime);
            set => Volatile.Write(ref serverMinusClientTime, value);
        }

        private long frameTime;
        private float realTimeSecondSinceStartup;

        [ThreadStatic]
        private static FrameClock? activeFrameClock;

        /// <summary>Gets the frame timestamp for the current Root cycle, or the latest published value outside a cycle.</summary>
        public long FrameTime
        {
            get => activeFrameClock.HasValue ? activeFrameClock.Value.FrameTime : Volatile.Read(ref frameTime);
            private set => Volatile.Write(ref frameTime, value);
        }

        private long StartTicks;

        /// <summary>Gets real seconds since startup for the current Root cycle, or the latest published value outside a cycle.</summary>
        public float RealTimeSecondSinceStartup
        {
            get => activeFrameClock.HasValue
                ? activeFrameClock.Value.RealTimeSecondSinceStartup
                : Volatile.Read(ref realTimeSecondSinceStartup);
            private set => Volatile.Write(ref realTimeSecondSinceStartup, value);
        }

        /// <summary>Makes Root frame-time values the stable clock for this thread until the returned scope is disposed.</summary>
        /// <param name="snapshotFrameTime">Frame timestamp captured for the Root cycle.</param>
        /// <param name="snapshotRealTimeSeconds">Real seconds captured for the Root cycle.</param>
        /// <param name="snapshotServerFrameTime">Server frame timestamp captured for the Root cycle.</param>
        /// <returns>A scope that restores the previous frame clock when disposed.</returns>
        internal FrameClockScope UseFrameSnapshot(long snapshotFrameTime, float snapshotRealTimeSeconds,
            long snapshotServerFrameTime)
        {
            FrameClockScope scope = new FrameClockScope(activeFrameClock);
            activeFrameClock = new FrameClock(snapshotFrameTime, snapshotRealTimeSeconds, snapshotServerFrameTime);
            return scope;
        }

        internal readonly struct FrameClock
        {
            internal FrameClock(long frameTime, float realTimeSecondSinceStartup, long serverFrameTime)
            {
                FrameTime = frameTime;
                RealTimeSecondSinceStartup = realTimeSecondSinceStartup;
                ServerFrameTime = serverFrameTime;
            }

            internal long FrameTime { get; }
            internal float RealTimeSecondSinceStartup { get; }
            internal long ServerFrameTime { get; }
        }

        /// <summary>Restores the thread-local frame clock on scope exit, including exceptional exits.</summary>
        internal readonly struct FrameClockScope : IDisposable
        {
            private readonly FrameClock? previous;

            internal FrameClockScope(FrameClock? previous)
            {
                this.previous = previous;
            }

            /// <summary>Restores the frame clock that was active before this scope.</summary>
            public void Dispose()
            {
                activeFrameClock = previous;
            }
        }

        public void Init()
        {
            StartTicks = DateTime.UtcNow.Ticks;
        }
        
        
        public void Update()
        {
            // 赋值long型是原子操作，线程安全
            this.FrameTime = this.ClientNow();
            RealTimeSecondSinceStartup = (DateTime.UtcNow.Ticks - StartTicks) / (float)TimeSpan.TicksPerSecond;
        }
        
        /// <summary> 
        /// 根据时间戳获取时间 
        /// </summary>  
        public DateTime ToDateTime(long timeStamp)
        {
            return dt.AddTicks(timeStamp * 10000);
        }
        
        // 线程安全
        public long ClientNow()
        {
            return (DateTime.UtcNow.Ticks - this.dt1970.Ticks) / 10000;
        }
        
        public long ServerNow()
        {
            return ClientNow() + this.ServerMinusClientTime;
        }
        
        /// <summary>Gets the frame timestamp, reading the active Root cycle snapshot when one is installed.</summary>
        /// <returns>The captured frame timestamp inside a Root phase; otherwise the latest global value.</returns>
        /// <remarks>Real-time queries such as <see cref="ClientNow"/> and <see cref="ServerNow"/> stay live.</remarks>
        public long ClientFrameTime()
        {
            return this.FrameTime;
        }
        
        /// <summary>Gets the server frame timestamp for the active Root cycle snapshot, when one is installed.</summary>
        /// <returns>The captured server frame timestamp inside a Root phase; otherwise the latest global value plus the current offset.</returns>
        /// <remarks>The snapshot keeps the offset captured for that cycle. Real-time queries such as <see cref="ClientNow"/> and <see cref="ServerNow"/> stay live.</remarks>
        public long ServerFrameTime()
        {
            return activeFrameClock.HasValue
                ? activeFrameClock.Value.ServerFrameTime
                : this.FrameTime + this.ServerMinusClientTime;
        }
        
        public long Transition(DateTime d)
        {
            return (d.Ticks - dt.Ticks) / 10000;
        }
    }
}