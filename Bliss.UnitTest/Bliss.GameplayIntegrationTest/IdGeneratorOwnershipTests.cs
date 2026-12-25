using Bliss.Id;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises process-wide ID generator initialization, configuration and frame-time safety.</summary>
[NonParallelizable]
public sealed class IdGeneratorOwnershipTests
{
    private const int WORKER_COUNT = 8;
    private const int IDS_PER_WORKER = 256;
    private const long FIXED_FRAME_TIME = 1_700_000_000_000;
    private const long OVERFLOWING_FRAME_TIME = 2_900_000_000_000;
    private const int CONFIGURED_PROCESS = 4;
    private const int CONCURRENCY_TIMEOUT_MILLISECONDS = 5000;
    private const int REALTIME_OBSERVATION_MILLISECONDS = 20;

    private static readonly TimeSpan concurrencyTimeout = TimeSpan.FromMilliseconds(CONCURRENCY_TIMEOUT_MILLISECONDS);
    private static readonly FieldInfo instanceField = typeof(IdGenerator).GetField("_instance",
        BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("IdGenerator._instance was not found.");
    private static readonly FieldInfo instanceConstructionField = typeof(IdGenerator).GetField(
        "_instanceConstructionCount", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("IdGenerator._instanceConstructionCount was not found.");
    private static readonly PropertyInfo frameTimeProperty = typeof(TimeInfo).GetProperty(nameof(TimeInfo.FrameTime))
        ?? throw new InvalidOperationException("TimeInfo.FrameTime was not found.");
    private static readonly PropertyInfo realTimeProperty =
        typeof(TimeInfo).GetProperty(nameof(TimeInfo.RealTimeSecondSinceStartup))
        ?? throw new InvalidOperationException("TimeInfo.RealTimeSecondSinceStartup was not found.");
    private static int previousConstructionCount;

    /// <summary>Concurrent first access must publish exactly one process-wide generator.</summary>
    [Test]
    public void IdGeneratorInstanceInitializationIsThreadSafe()
    {
        object? previous = resetInstance();
        int constructionsBefore = getInstanceConstructionCount();
        using CountdownEvent hookArrived = new CountdownEvent(WORKER_COUNT);
        using ManualResetEventSlim allowPublish = new ManualResetEventSlim(false);
        Exception? controllerFailure = null;
        int hookCalls = 0;
        IdGenerator?[] observed = new IdGenerator?[WORKER_COUNT];
        Thread controller = new Thread(() =>
        {
            if (!hookArrived.Wait(concurrencyTimeout))
            {
                controllerFailure = new TimeoutException("Not all concurrent observers reached the first-access seam.");
            }
            allowPublish.Set();
        });
        try
        {
            IdGenerator.instanceFirstAccessHook = () =>
            {
                Interlocked.Increment(ref hookCalls);
                hookArrived.Signal();
                allowPublish.Wait(concurrencyTimeout);
            };
            controller.Start();
            runConcurrently(index => observed[index] = IdGenerator.Instance);
            Assert.That(controller.Join(concurrencyTimeout), Is.True,
                "The first-access seam controller did not finish.");
            Assert.That(controllerFailure, Is.Null);
            Assert.That(hookCalls, Is.EqualTo(WORKER_COUNT),
                "Every concurrent observer must reach the instance-publish seam before any construction succeeds.");
            IdGenerator first = observed[0]!;
            for (int index = 1; index < observed.Length; index++)
            {
                Assert.That(observed[index], Is.SameAs(first),
                    "Concurrent first access must observe one published IdGenerator instance.");
            }
            Assert.That(getInstanceConstructionCount(), Is.EqualTo(constructionsBefore + 1),
                "Exactly one construction may follow the synchronized first-access seam.");
            Assert.That(first.GenerateId(FIXED_FRAME_TIME), Is.GreaterThan(0));
        }
        finally
        {
            allowPublish.Set();
            IdGenerator.instanceFirstAccessHook = null;
            controller.Join(concurrencyTimeout);
            restoreInstance(previous);
        }
    }

    /// <summary>Concurrent GenerateId and GenerateInstanceId calls must not repeat an ID and all carry the frozen process.</summary>
    [Test]
    public void IdGeneratorConcurrentGenerationKeepsIdsUnique()
    {
        object? previous = resetInstance();
        try
        {
            IdGenerator generator = IdGenerator.Instance;
            generator.ConfigureProcess(CONFIGURED_PROCESS);
            long[][] ids = new long[WORKER_COUNT][];
            long[][] instanceIds = new long[WORKER_COUNT][];
            runConcurrently(index =>
            {
                ids[index] = new long[IDS_PER_WORKER];
                instanceIds[index] = new long[IDS_PER_WORKER];
                for (int item = 0; item < IDS_PER_WORKER; item++)
                {
                    ids[index][item] = generator.GenerateId(FIXED_FRAME_TIME);
                    instanceIds[index][item] = generator.GenerateInstanceId(FIXED_FRAME_TIME);
                }
            });

            HashSet<long> uniqueIds = new HashSet<long>();
            HashSet<long> uniqueInstanceIds = new HashSet<long>();
            foreach (long[] workerIds in ids)
            {
                foreach (long id in workerIds)
                {
                    uniqueIds.Add(id);
                    Assert.That(new IdStruct(id).Process, Is.EqualTo((short)CONFIGURED_PROCESS));
                }
            }
            foreach (long[] workerIds in instanceIds)
            {
                foreach (long id in workerIds)
                {
                    uniqueInstanceIds.Add(id);
                }
            }
            Assert.That(uniqueIds, Has.Count.EqualTo(WORKER_COUNT * IDS_PER_WORKER));
            Assert.That(uniqueInstanceIds, Has.Count.EqualTo(WORKER_COUNT * IDS_PER_WORKER));
        }
        finally
        {
            restoreInstance(previous);
        }
    }

    /// <summary>Process configuration is validated, one-shot, encoded, and its mask keeps Process intact under overflowing time values.</summary>
    [Test]
    public void IdGeneratorProcessConfigurationIsOneShotAndEncoded()
    {
        object? previous = resetInstance();
        try
        {
            IdGenerator generator = IdGenerator.Instance;
            Assert.That(generator.Process, Is.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => generator.ConfigureProcess(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => generator.ConfigureProcess(IdGenerator.Mask14bit + 1));
            Assert.That(generator.Process, Is.Zero);
            generator.ConfigureProcess(CONFIGURED_PROCESS);
            Assert.That(generator.Process, Is.EqualTo(CONFIGURED_PROCESS));
            Assert.Throws<InvalidOperationException>(() => generator.ConfigureProcess(CONFIGURED_PROCESS));
            Assert.Throws<InvalidOperationException>(() => generator.ConfigureProcess(CONFIGURED_PROCESS + 1));
            Assert.That(generator.Process, Is.EqualTo(CONFIGURED_PROCESS));

            long id = generator.GenerateId(OVERFLOWING_FRAME_TIME);
            Assert.That(new IdStruct(id).Process, Is.EqualTo((short)CONFIGURED_PROCESS),
                "Time bits above 30 must be masked rather than spill into the Process field.");
            Assert.That(new IdStruct(id).Time, Is.EqualTo(expectedTimeSince2022(OVERFLOWING_FRAME_TIME)));
            long instanceId = generator.GenerateInstanceId(OVERFLOWING_FRAME_TIME);
            Assert.That(new InstanceIdStruct(instanceId).Time,
                Is.EqualTo(expectedFullTimeSince2022(OVERFLOWING_FRAME_TIME)),
                "Instance IDs keep their documented 32-bit Time field.");
            Assert.Throws<InvalidOperationException>(() => generator.ConfigureProcess(CONFIGURED_PROCESS));
        }
        finally
        {
            restoreInstance(previous);
        }
    }

    /// <summary>After either generation method starts, late Process configuration is rejected.</summary>
    [Test]
    public void IdGeneratorProcessConfigurationIsFrozenAfterFirstUse()
    {
        object? previous = resetInstance();
        try
        {
            IdGenerator idGenerator = IdGenerator.Instance;
            idGenerator.GenerateId(FIXED_FRAME_TIME);
            Assert.Throws<InvalidOperationException>(() => idGenerator.ConfigureProcess(CONFIGURED_PROCESS));
            Assert.That(idGenerator.Process, Is.Zero);
        }
        finally
        {
            restoreInstance(previous);
        }

        previous = resetInstance();
        try
        {
            IdGenerator instanceIdGenerator = IdGenerator.Instance;
            instanceIdGenerator.GenerateInstanceId(FIXED_FRAME_TIME);
            Assert.Throws<InvalidOperationException>(() => instanceIdGenerator.ConfigureProcess(CONFIGURED_PROCESS));
            Assert.That(instanceIdGenerator.Process, Is.Zero);
        }
        finally
        {
            restoreInstance(previous);
        }
    }

    /// <summary>Concurrent ConfigureProcess and first generation have one linearized outcome.</summary>
    [Test]
    public void IdGeneratorConcurrentConfigureAndFirstUseAreLinearized()
    {
        object? previous = resetInstance();
        try
        {
            IdGenerator generator = IdGenerator.Instance;
            int configureSucceeded = 0;
            int configureRejected = 0;
            long[] ids = new long[WORKER_COUNT];
            runConcurrently(index =>
            {
                if (index == 0)
                {
                    try
                    {
                        generator.ConfigureProcess(CONFIGURED_PROCESS);
                        Interlocked.Exchange(ref configureSucceeded, 1);
                    }
                    catch (InvalidOperationException)
                    {
                        Interlocked.Exchange(ref configureRejected, 1);
                    }
                }
                else
                {
                    ids[index] = generator.GenerateId(FIXED_FRAME_TIME);
                }
            });
            Assert.That(configureSucceeded + configureRejected, Is.EqualTo(1),
                "ConfigureProcess must either succeed once or be rejected by an earlier generation.");
            short expectedProcess = configureSucceeded == 1 ? (short)CONFIGURED_PROCESS : (short)0;
            for (int index = 1; index < ids.Length; index++)
            {
                Assert.That(new IdStruct(ids[index]).Process, Is.EqualTo(expectedProcess),
                    "Configuration and first use must not produce mixed Process values.");
            }
        }
        finally
        {
            restoreInstance(previous);
        }
    }

    /// <summary>Outside a Root cycle, ID generation consumes the newly published frame time.</summary>
    [Test]
    public void IdGeneratorOutsideCycleUsesPublishedFrameTime()
    {
        object? previous = resetInstance();
        long previousFrameTime = TimeInfo.Instance.FrameTime;
        float previousRealTime = TimeInfo.Instance.RealTimeSecondSinceStartup;
        try
        {
            using (ManualResetEventSlim wait = new ManualResetEventSlim(false))
            {
                wait.Wait(REALTIME_OBSERVATION_MILLISECONDS);
            }
            TimeInfo.Instance.Update();
            long frameTime = TimeInfo.Instance.FrameTime;
            Assert.That(frameTime, Is.GreaterThan(previousFrameTime),
                "TimeInfo.Update must publish a newer frame time before the generation check.");
            long id = IdGenerator.Instance.GenerateId();
            Assert.That(new IdStruct(id).Time, Is.EqualTo(expectedTimeSince2022(frameTime)));
        }
        finally
        {
            frameTimeProperty.SetValue(TimeInfo.Instance, previousFrameTime);
            realTimeProperty.SetValue(TimeInfo.Instance, previousRealTime);
            restoreInstance(previous);
        }
    }

    private static void runConcurrently(Action<int> body)
    {
        using CountdownEvent ready = new CountdownEvent(WORKER_COUNT);
        using ManualResetEventSlim go = new ManualResetEventSlim(false);
        Exception?[] failures = new Exception?[WORKER_COUNT];
        Thread[] threads = new Thread[WORKER_COUNT];
        for (int index = 0; index < threads.Length; index++)
        {
            int workerIndex = index;
            threads[index] = new Thread(() =>
            {
                ready.Signal();
                try
                {
                    if (!go.Wait(concurrencyTimeout))
                    {
                        throw new TimeoutException("The concurrent worker did not receive its start signal.");
                    }
                    body(workerIndex);
                }
                catch (Exception exception)
                {
                    failures[workerIndex] = exception;
                }
            });
            threads[index].Start();
        }

        bool allReady = ready.Wait(concurrencyTimeout);
        go.Set();
        bool allJoined = true;
        foreach (Thread thread in threads)
        {
            allJoined &= thread.Join(concurrencyTimeout);
        }
        Assert.That(allReady, Is.True, "Not all concurrent workers reached the ready barrier in time.");
        Assert.That(allJoined, Is.True, "A concurrent worker did not finish in time.");
        for (int index = 0; index < failures.Length; index++)
        {
            Assert.That(failures[index], Is.Null, $"Worker {index} failed: {failures[index]}");
        }
    }

    private static uint expectedTimeSince2022(long frameTimeSince1970Ms)
    {
        return (uint)((frameTimeSince1970Ms - (epoch2022Ms() - epoch1970Ms())) / 1000) & IdGenerator.Mask30bit;
    }

    private static uint expectedFullTimeSince2022(long frameTimeSince1970Ms)
    {
        return (uint)((frameTimeSince1970Ms - (epoch2022Ms() - epoch1970Ms())) / 1000);
    }

    private static long epoch1970Ms()
    {
        return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks / TimeSpan.TicksPerMillisecond;
    }

    private static long epoch2022Ms()
    {
        return new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks / TimeSpan.TicksPerMillisecond;
    }

    private static int getInstanceConstructionCount()
    {
        return (int)(instanceConstructionField.GetValue(null)
            ?? throw new InvalidOperationException("IdGenerator._instanceConstructionCount was null."));
    }

    private static object? resetInstance()
    {
        object? previous = instanceField.GetValue(null);
        previousConstructionCount = getInstanceConstructionCount();
        instanceField.SetValue(null, null);
        return previous;
    }

    private static void restoreInstance(object? previous)
    {
        instanceField.SetValue(null, previous);
        instanceConstructionField.SetValue(null, previousConstructionCount);
    }
}
