using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

[assembly: InternalsVisibleTo("Bliss.GameplayIntegrationTest")]

namespace Bliss.Id
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct IdStruct
    {
        public short Process;  // 14bit
        public uint Time;    // 30bit
        public uint Value;   // 20bit

        public long ToLong()
        {
            ulong result = 0;
            result |= (ushort) Process;
            result <<= 30;
            result |= Time;
            result <<= 20;
            result |= Value;
            return (long) result;
        }

        public IdStruct(uint time, short process, uint value)
        {
            Process = process;
            Time = time;
            Value = value;
        }

        public IdStruct(long id)
        {
            ulong result = (ulong) id; 
            Value = (uint) (result & IdGenerator.Mask20bit);
            result >>= 20;
            Time = (uint) result & IdGenerator.Mask30bit;
            result >>= 30;
            Process = (short) (result & IdGenerator.Mask14bit);
        }

        public override string ToString()
        {
            return $"process: {Process}, time: {Time}, value: {Value}";
        }

        public static explicit operator long(IdStruct id)
        {
            return id.ToLong();
        }
        public static explicit operator IdStruct(long id)
        {
            return new IdStruct(id);
        }
    }
    
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct InstanceIdStruct
    {
        public uint Time;  // 32bit
        public uint Value; // 32bit

        public long ToLong()
        {
            ulong result = 0;
            result |= Time;
            result <<= 32;
            result |= Value;
            return (long) result;
        }

        public InstanceIdStruct(uint time, uint value)
        {
            Time = time;
            Value = value;
        }

        public InstanceIdStruct(long id)
        {
            ulong result = (ulong) id; 
            Value = (uint)(result & uint.MaxValue);
            result >>= 32;
            Time = (uint)(result & uint.MaxValue);
        }

        public override string ToString()
        {
            return $"time: {Time}, value: {Value}";
        }
        
        public static explicit operator long(InstanceIdStruct id)
        {
            return id.ToLong();
        }
        public static explicit operator InstanceIdStruct(long id)
        {
            return new InstanceIdStruct(id);
        }
    }
    
    public class IdGenerator
    {
        private static readonly object _instanceLock = new object();
        private static IdGenerator _instance;
        private static int _instanceConstructionCount;
        // Test seam: lets a first-access regression hold observers between the null read and publication.
        internal static Action instanceFirstAccessHook;

        /// <summary>Gets the process-wide generator, publishing one instance under concurrent first access.</summary>
        public static IdGenerator Instance
        {
            get
            {
                IdGenerator instance = Volatile.Read(ref _instance);
                if (instance != null)
                {
                    return instance;
                }

                instanceFirstAccessHook?.Invoke();
                lock (_instanceLock)
                {
                    instance = _instance;
                    if (instance == null)
                    {
                        instance = new IdGenerator();
                        Volatile.Write(ref _instance, instance);
                    }
                    return instance;
                }
            }
        }

        private readonly object _configurationLock = new object();
        private int _process;
        private bool _processConfigured;
        private int _generationStarted;

        /// <summary>Gets the immutable process identifier encoded into generated IDs.</summary>
        public short Process => (short)Volatile.Read(ref _process);

        /// <summary>Configures the process identifier once, before any ID generation or Root worker starts.</summary>
        /// <param name="process">The process identifier, in the range 0 through Mask14bit.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="process"/> does not fit in 14 bits.</exception>
        /// <exception cref="InvalidOperationException">The generator was already configured or has generated an ID.</exception>
        public void ConfigureProcess(int process)
        {
            if (process < 0 || process > Mask14bit)
            {
                throw new ArgumentOutOfRangeException(nameof(process), process,
                    "The process identifier must fit in 14 bits.");
            }

            lock (_configurationLock)
            {
                if (_processConfigured || Volatile.Read(ref _generationStarted) != 0)
                {
                    throw new InvalidOperationException(
                        "IdGenerator.Process is immutable once configured or after ID generation starts.");
                }

                Volatile.Write(ref _process, process);
                _processConfigured = true;
            }
        }

        private short BeginGeneration()
        {
            lock (_configurationLock)
            {
                _generationStarted = 1;
                return (short)Volatile.Read(ref _process);
            }
        }
        
        public const int MaxZone = 1024;
        
        public const int Mask14bit = 0x3fff;
        public const int Mask30bit = 0x3fffffff;
        public const int Mask20bit = 0xfffff;
        
        private long epoch2022;
        
        private int value;
        private int instanceIdValue;
        
        private IdGenerator()
        {
            Interlocked.Increment(ref _instanceConstructionCount);
            long epoch1970Tick = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks / 10000;
            epoch2022 = new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks / 10000 - epoch1970Tick;
        }
        
        private uint TimeSince2022(long frameTimeSince1970MS)
        {
            return (uint)((frameTimeSince1970MS - epoch2022) / 1000);
        }
        
        public long GenerateId(long frameTimeSince1970MS)
        {
            short process = BeginGeneration();
            // Time is the 30-bit field below Process; keep the 32-bit helper result from spilling into it.
            uint time = TimeSince2022(frameTimeSince1970MS) & Mask30bit;
            int v = 0;
            
            // 这里必须加锁
            lock (this)
            {
                if (++value > Mask20bit - 1)
                {
                    value = 0;
                }
                v = value;
            }
            
            IdStruct idStruct = new(time, process, (uint)v);
            return idStruct.ToLong();
        }
        
        public long GenerateInstanceId(long frameTimeSince1970MS)
        {
            BeginGeneration();
            uint time = TimeSince2022(frameTimeSince1970MS);
            uint v = (uint)Interlocked.Add(ref instanceIdValue, 1);
            InstanceIdStruct instanceIdStruct = new(time, v);
            return instanceIdStruct.ToLong();
        }
    }
}