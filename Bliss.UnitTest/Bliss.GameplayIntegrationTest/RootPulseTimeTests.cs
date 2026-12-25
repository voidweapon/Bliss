using Bliss.Id;
using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises World frame-clock publication, Dedicated pulse coalescing and Timer ownership.</summary>
[NonParallelizable]
public sealed class RootPulseTimeTests : MoverIntegrationTestBase
{
    private static readonly FieldInfo idGeneratorConstructionCountField = typeof(IdGenerator).GetField(
        "_instanceConstructionCount", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("IdGenerator._instanceConstructionCount was not found.");
    private const int REALTIME_OBSERVATION_MILLISECONDS = 20;
    private const int WORLD_BLOCK_OBSERVATION_MILLISECONDS = 100;
    private const int TIMER_WAIT_MILLISECONDS = 30;
    private const int TIMER_FAR_FUTURE_MILLISECONDS = 60000;

    /// <summary>Whether the Dedicated Root worker currently holds one pending frame pulse.</summary>
    private static bool hasPendingPulse(RootManager rootManager, int rootId)
    {
        object schedulers = (typeof(RootManager).GetField("_rootSchedulers",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager._rootSchedulers was not found."))
            .GetValue(rootManager)!;
        object scheduler = ((System.Collections.IDictionary)schedulers)[ERootSchedulingMode.DedicatedThread]!;
        object workers = (scheduler.GetType().GetField("_workers", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("DedicatedThreadScheduler._workers was not found."))
            .GetValue(scheduler)!;
        object worker = ((System.Collections.IDictionary)workers)[rootId]!;
        return (worker.GetType().GetField("_pendingFrame", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("DedicatedRootWorker._pendingFrame was not found."))
            .GetValue(worker) != null;
    }

    private static void settleDedicatedPulses(RootManager manager, Root root, TestRootUpdateProbe probe)
    {
        using AutoResetEvent late = new AutoResetEvent(false);
        Action? previousLate = probe.OnLate;
        probe.OnLate = () => late.Set();
        try
        {
            World.Instance.EarlyUpdate();
            int guard = 0;
            while (true)
            {
                Assert.That(late.WaitOne(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                    "The Dedicated Root did not finish a pulse while draining pre-existing work.");
                if (!hasPendingPulse(manager, root.Id))
                {
                    return;
                }
                Assert.That(++guard, Is.LessThan(10), "Pending pulses did not drain in a bounded number of cycles.");
            }
        }
        finally
        {
            probe.OnLate = previousLate;
        }
    }

    /// <summary>MainThread phases and child Roots share the World cycle's frame clock.</summary>
    [Test]
    public void MainThreadCycleUsesOneSnapshotForAllPhasesAndChildRoots()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TestRootUpdateProbe? probe = null;
        TestRootUpdateProbe? childProbe = null;
        long earlyFrame = 0, updateFrame = 0, lateFrame = 0;
        long earlyServer = 0, updateServer = 0, lateServer = 0;
        float earlyReal = 0, updateReal = 0, lateReal = 0;
        long childEarlyFrame = 0, childUpdateFrame = 0, childLateFrame = 0;
        RootFrameSnapshot? snapshot = null;
        long liveInUpdate = 0;

        async ETTask Initialize(Root root)
        {
            probe = root.Scene.AddChild<TestRootUpdateProbe>();
            Root child = root.CreateChild(CHILD_ROOT_ID, ELogicSceneType.None, "snapshot child");
            childProbe = child.Scene.AddChild<TestRootUpdateProbe>();
            await ETTask.CompletedTask;
        }

        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(MainThreadCycleUsesOneSnapshotForAllPhasesAndChildRoots),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            Root child = root.Get(CHILD_ROOT_ID);
            TestRootUpdateProbe mainProbe = probe!;
            TestRootUpdateProbe nestedProbe = childProbe!;

            mainProbe.OnEarly = () =>
            {
                earlyFrame = TimeInfo.Instance.FrameTime;
                earlyReal = TimeInfo.Instance.RealTimeSecondSinceStartup;
                earlyServer = TimeInfo.Instance.ServerFrameTime();
                snapshot = root.FrameSnapshot;
            };
            mainProbe.OnUpdate = () =>
            {
                updateFrame = TimeInfo.Instance.FrameTime;
                updateReal = TimeInfo.Instance.RealTimeSecondSinceStartup;
                updateServer = TimeInfo.Instance.ServerFrameTime();
                liveInUpdate = TimeInfo.Instance.ClientNow();
            };
            mainProbe.OnLate = () =>
            {
                lateFrame = TimeInfo.Instance.FrameTime;
                lateReal = TimeInfo.Instance.RealTimeSecondSinceStartup;
                lateServer = TimeInfo.Instance.ServerFrameTime();
            };
            nestedProbe.OnEarly = () =>
            {
                childEarlyFrame = TimeInfo.Instance.FrameTime;
                Assert.That(child.FrameSnapshot, Is.SameAs(snapshot));
            };
            nestedProbe.OnUpdate = () => childUpdateFrame = TimeInfo.Instance.FrameTime;
            nestedProbe.OnLate = () => childLateFrame = TimeInfo.Instance.FrameTime;

            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
            World.Instance.EarlyUpdate();
            Assert.That(snapshot, Is.Not.Null, "A MainThread cycle must publish a frame snapshot.");
            Assert.That(child.FrameSnapshot, Is.SameAs(snapshot),
                "A child Root must inherit the same cycle snapshot object.");

            using (ManualResetEventSlim realtimeWait = new ManualResetEventSlim())
            {
                realtimeWait.Wait(REALTIME_OBSERVATION_MILLISECONDS);
            }
            TimeInfo.Instance.ServerMinusClientTime = 4000;
            TimeInfo.Instance.Update();
            long changedGlobal = TimeInfo.Instance.ServerFrameTime();
            Assert.That(changedGlobal, Is.Not.EqualTo(earlyServer),
                "The probe must advance the global clock between Early and Update.");
            World.Instance.Update();
            TimeInfo.Instance.ServerMinusClientTime = 8000;
            TimeInfo.Instance.Update();
            World.Instance.LateUpdate();

            Assert.That(updateFrame, Is.EqualTo(earlyFrame));
            Assert.That(lateFrame, Is.EqualTo(earlyFrame));
            Assert.That(updateReal, Is.EqualTo(earlyReal));
            Assert.That(lateReal, Is.EqualTo(earlyReal));
            Assert.That(updateServer, Is.EqualTo(earlyServer));
            Assert.That(lateServer, Is.EqualTo(earlyServer));
            Assert.That(childEarlyFrame, Is.EqualTo(earlyFrame));
            Assert.That(childUpdateFrame, Is.EqualTo(earlyFrame));
            Assert.That(childLateFrame, Is.EqualTo(earlyFrame));
            Assert.That(liveInUpdate, Is.GreaterThan(snapshot!.FrameTime),
                "ClientNow must remain a live wall-clock query during the snapshot scope.");
            Assert.That(root.FrameSnapshot, Is.SameAs(snapshot));
            Assert.That(child.FrameSnapshot, Is.SameAs(snapshot));
            Assert.That(TimeInfo.Instance.ServerFrameTime(),
                Is.EqualTo(TimeInfo.Instance.FrameTime + 8000),
                "Outside the Root phase the latest global time must be visible again.");
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            Log.Logger = previousLogger;
            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
        }
    }

    /// <summary>A Dedicated cycle keeps its frame clock while the World owner advances the global clock.</summary>
    [Test]
    public void DedicatedCycleKeepsSnapshotWhenGlobalTimeMovesAndRealTimeRemainsLive()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TestRootUpdateProbe? probe = null;
        long earlyFrame = 0, updateFrame = 0, lateFrame = 0;
        long earlyServer = 0, updateServer = 0, lateServer = 0;
        float earlyReal = 0, updateReal = 0, lateReal = 0;
        RootFrameSnapshot? snapshot = null;
        long liveInUpdate = 0;
        long liveServerInUpdate = 0;
        long generatedId = 0;
        int previousIdGeneratorConstructionCount = (int)idGeneratorConstructionCountField.GetValue(null)!;
        IdGenerator generator = (IdGenerator)Activator.CreateInstance(typeof(IdGenerator), nonPublic: true)!;

        async ETTask Initialize(Root root)
        {
            probe = root.Scene.AddChild<TestRootUpdateProbe>();
            await ETTask.CompletedTask;
        }

        using ManualResetEventSlim release = new ManualResetEventSlim();
        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedCycleKeepsSnapshotWhenGlobalTimeMovesAndRealTimeRemainsLive),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe dedicatedProbe = probe!;
            using AutoResetEvent settleLate = new AutoResetEvent(false);
            dedicatedProbe.OnLate = () => settleLate.Set();
            World.Instance.EarlyUpdate();
            int settleGuard = 0;
            while (true)
            {
                Assert.That(settleLate.WaitOne(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                    "The Dedicated Root did not finish a pulse while draining pre-existing work.");
                if (!hasPendingPulse(manager, root.Id))
                {
                    break;
                }
                Assert.That(++settleGuard, Is.LessThan(10), "Pending pulses did not drain in a bounded number of cycles.");
            }
            dedicatedProbe.OnLate = null;
            using ManualResetEventSlim earlyEntered = new ManualResetEventSlim();
            using ManualResetEventSlim lateDone = new ManualResetEventSlim();
            int blocked = 0;

            dedicatedProbe.OnEarly = () =>
            {
                if (Interlocked.Exchange(ref blocked, 1) != 0)
                {
                    return;
                }
                earlyFrame = TimeInfo.Instance.FrameTime;
                earlyReal = TimeInfo.Instance.RealTimeSecondSinceStartup;
                earlyServer = TimeInfo.Instance.ServerFrameTime();
                snapshot = root.FrameSnapshot;
                earlyEntered.Set();
                release.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
            };
            dedicatedProbe.OnUpdate = () =>
            {
                updateFrame = TimeInfo.Instance.FrameTime;
                updateReal = TimeInfo.Instance.RealTimeSecondSinceStartup;
                updateServer = TimeInfo.Instance.ServerFrameTime();
                liveInUpdate = TimeInfo.Instance.ClientNow();
                liveServerInUpdate = TimeInfo.Instance.ServerNow();
                generatedId = generator.GenerateId();
            };
            dedicatedProbe.OnLate = () =>
            {
                lateFrame = TimeInfo.Instance.FrameTime;
                lateReal = TimeInfo.Instance.RealTimeSecondSinceStartup;
                lateServer = TimeInfo.Instance.ServerFrameTime();
                lateDone.Set();
            };

            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
            World.Instance.EarlyUpdate();
            Assert.That(earlyEntered.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated Root did not enter its blocked EarlyUpdate.");
            int waitUntilNextSecond = 1000 - (int)(earlyFrame % 1000) + REALTIME_OBSERVATION_MILLISECONDS;
            using (ManualResetEventSlim realtimeWait = new ManualResetEventSlim())
            {
                realtimeWait.Wait(waitUntilNextSecond);
            }
            TimeInfo.Instance.ServerMinusClientTime = 4000;
            TimeInfo.Instance.Update();
            Assert.That(TimeInfo.Instance.FrameTime / 1000, Is.Not.EqualTo(earlyFrame / 1000),
                "The global frame time must have advanced to a different whole second before generating the ID.");
            long changedGlobal = TimeInfo.Instance.ServerFrameTime();
            Assert.That(changedGlobal, Is.Not.EqualTo(earlyServer),
                "The World owner must have advanced the global clock at the barrier.");
            release.Set();
            Assert.That(lateDone.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated cycle did not finish after the barrier was released.");

            Assert.That(updateFrame, Is.EqualTo(earlyFrame));
            Assert.That(lateFrame, Is.EqualTo(earlyFrame));
            Assert.That(updateReal, Is.EqualTo(earlyReal));
            Assert.That(lateReal, Is.EqualTo(earlyReal));
            Assert.That(updateServer, Is.EqualTo(earlyServer));
            Assert.That(lateServer, Is.EqualTo(earlyServer));
            Assert.That(liveInUpdate, Is.GreaterThan(snapshot!.FrameTime),
                "ClientNow must remain a live wall-clock query inside the snapshot scope.");
            Assert.That(liveServerInUpdate, Is.GreaterThan(snapshot.ServerFrameTime),
                "ServerNow must remain a live wall-clock query inside the snapshot scope.");
            Assert.That(new IdStruct(generatedId).Time, Is.EqualTo(expectedTimeSince2022(earlyFrame)),
                "ID generation inside the Dedicated cycle must consume the cycle's frame-time snapshot.");
            Assert.That(root.FrameSnapshot, Is.SameAs(snapshot));
            Assert.That(TimeInfo.Instance.ServerFrameTime(), Is.EqualTo(changedGlobal),
                "After the Dedicated cycle the global clock must be current again.");
            World.Instance.Update();
            World.Instance.LateUpdate();
        }
        finally
        {
            release.Set();
            idGeneratorConstructionCountField.SetValue(null, previousIdGeneratorConstructionCount);
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            Log.Logger = previousLogger;
            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
        }
    }

    /// <summary>A blocked Dedicated Root coalesces new pulses into one latest snapshot and counts replacements.</summary>
    [Test]
    public void DedicatedRootCoalescesPendingPulsesAndUsesLatestSnapshot()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TestRootUpdateProbe? probe = null;

        async ETTask Initialize(Root root)
        {
            probe = root.Scene.AddChild<TestRootUpdateProbe>();
            await ETTask.CompletedTask;
        }

        using ManualResetEventSlim release = new ManualResetEventSlim();
        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedRootCoalescesPendingPulsesAndUsesLatestSnapshot),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TestRootUpdateProbe dedicatedProbe = probe!;
            settleDedicatedPulses(manager, root, dedicatedProbe);
            Assert.That(hasPendingPulse(manager, root.Id), Is.False);
            World.Instance.Update();
            World.Instance.LateUpdate();
            int baselineUpdateCount = Volatile.Read(ref dedicatedProbe.UpdateCount);
            using ManualResetEventSlim blocked = new ManualResetEventSlim();
            using ManualResetEventSlim resumed = new ManualResetEventSlim();
            int callbacks = 0;
            dedicatedProbe.OnUpdate = () =>
            {
                int callback = Interlocked.Increment(ref callbacks);
                if (callback == 1)
                {
                    blocked.Set();
                    release.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
                }
                else if (callback == 2)
                {
                    resumed.Set();
                }
            };

            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
            World.Instance.EarlyUpdate();
            Assert.That(blocked.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated Root did not reach its blocking Update.");
            int mergedBefore = root.MergedPulseCount;
            long offset = NO_SERVER_TIME_OFFSET;
            for (int i = 0; i < 4; i++)
            {
                offset += 1000;
                TimeInfo.Instance.ServerMinusClientTime = offset;
                World.Instance.EarlyUpdate();
            }
            long latestServer = TimeInfo.Instance.ServerFrameTime();
            Assert.That(root.MergedPulseCount, Is.EqualTo(mergedBefore + 3),
                "Four pulses while blocked and empty should keep the first and replace it three times.");
            release.Set();
            Assert.That(resumed.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated Root did not consume the pending pulse after unblocking.");
            Assert.That(root.FrameSnapshot!.ServerFrameTime, Is.EqualTo(latestServer),
                "The resumed Dedicated cycle must use the latest replaced snapshot.");
            Assert.That(Volatile.Read(ref dedicatedProbe.UpdateCount), Is.EqualTo(baselineUpdateCount + 2),
                "Only the latest coalesced snapshot may execute; older pending snapshots are not replayed.");
            Assert.That(root.MergedPulseCount, Is.EqualTo(mergedBefore + 3));
            World.Instance.Update();
            World.Instance.LateUpdate();
        }
        finally
        {
            release.Set();
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            Log.Logger = previousLogger;
            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
        }
    }

    /// <summary>One blocked Dedicated owner does not stop another Dedicated Root from advancing.</summary>
    [Test]
    public void TwoDedicatedRootsProgressIndependentlyWhileOneIsSlow()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TestRootUpdateProbe? firstProbe = null;
        TestRootUpdateProbe? secondProbe = null;
        using ManualResetEventSlim firstBlocked = new ManualResetEventSlim();
        using ManualResetEventSlim releaseFirst = new ManualResetEventSlim();
        using ManualResetEventSlim firstResumed = new ManualResetEventSlim();
        using ManualResetEventSlim secondTicked = new ManualResetEventSlim();
        int firstBlockCalls = 0;

        async ETTask Initialize(Root root)
        {
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            if (root.Id == FIRST_MANAGED_ROOT_ID)
            {
                firstProbe = probe;
            }
            else
            {
                secondProbe = probe;
            }
            await ETTask.CompletedTask;
        }

        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(TwoDedicatedRootsProgressIndependentlyWhileOneIsSlow),
                ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "independent dedicated root", ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            TestRootUpdateProbe first = firstProbe!;
            TestRootUpdateProbe second = secondProbe!;
            first.OnUpdate = () =>
            {
                int calls = Interlocked.Increment(ref firstBlockCalls);
                if (calls == 1)
                {
                    firstBlocked.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
                }
                else if (calls == 2)
                {
                    firstResumed.Set();
                }
            };
            second.OnUpdate = () => secondTicked.Set();

            World.Instance.EarlyUpdate();
            Assert.That(firstBlocked.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The slow Dedicated Root did not reach its blocking Update.");
            int firstCountWhileBlocked = Volatile.Read(ref first.UpdateCount);
            int secondBaseline = Volatile.Read(ref second.UpdateCount);
            for (int pulse = 0; pulse < 3; pulse++)
            {
                secondTicked.Reset();
                World.Instance.EarlyUpdate();
                Assert.That(secondTicked.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                    "The fast Dedicated Root did not advance while the slow one was blocked.");
                Assert.That(Volatile.Read(ref first.UpdateCount), Is.EqualTo(firstCountWhileBlocked),
                    "The blocked Dedicated Root must not advance while another owner receives pulses.");
            }
            Assert.That(Volatile.Read(ref second.UpdateCount), Is.GreaterThan(secondBaseline),
                "The fast Dedicated Root must have progressed across the added World pulses.");
            releaseFirst.Set();
            Assert.That(firstResumed.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The slow Dedicated Root did not resume after the barrier was released.");
            Assert.That(Volatile.Read(ref first.UpdateCount), Is.GreaterThan(firstCountWhileBlocked));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            releaseFirst.Set();
            manager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>A World main-thread update blocking stops new Dedicated pulses after the pending one is consumed.</summary>
    [Test]
    public void BlockedWorldMainThreadStopsNewDedicatedPulses()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TestRootUpdateProbe? mainProbe = null;
        TestRootUpdateProbe? dedicatedProbe = null;
        using ManualResetEventSlim mainBlocked = new ManualResetEventSlim();
        using ManualResetEventSlim releaseMain = new ManualResetEventSlim();
        using ManualResetEventSlim dedicatedTicked = new ManualResetEventSlim();
        int blockMain = 0;

        async ETTask Initialize(Root root)
        {
            TestRootUpdateProbe probe = root.Scene.AddChild<TestRootUpdateProbe>();
            if (root.Id == FIRST_MANAGED_ROOT_ID)
            {
                mainProbe = probe;
            }
            else
            {
                dedicatedProbe = probe;
            }
            await ETTask.CompletedTask;
        }

        Thread? observer = null;
        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(BlockedWorldMainThreadStopsNewDedicatedPulses),
                ERootSchedulingMode.MainThread, useInitializationGate: true));
            completeRootCreation(manager.Create(SECOND_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                "dedicated peer", ERootSchedulingMode.DedicatedThread, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root mainRoot = manager.Get(FIRST_MANAGED_ROOT_ID);
            Root dedicatedRoot = manager.Get(SECOND_MANAGED_ROOT_ID);
            TestRootUpdateProbe main = mainProbe!;
            TestRootUpdateProbe dedicated = dedicatedProbe!;

            settleDedicatedPulses(manager, dedicatedRoot, dedicated);
            World.Instance.Update();
            World.Instance.LateUpdate();
            Assert.That(mainRoot.FrameSnapshot, Is.SameAs(dedicatedRoot.FrameSnapshot),
                "MainThread and Dedicated top-level Roots must share the same World cycle snapshot.");

            main.OnUpdate = () =>
            {
                if (Volatile.Read(ref blockMain) != 0)
                {
                    mainBlocked.Set();
                    releaseMain.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
                }
            };
            dedicated.OnUpdate = () => dedicatedTicked.Set();
            int dedicatedBaseline = Volatile.Read(ref dedicated.UpdateCount);
            bool observerSawMainBlocked = false;
            bool observerSawDedicated = false;
            Exception? observerFailure = null;
            int observedWhileBlocked = 0;
            dedicatedTicked.Reset();

            observer = new Thread(() =>
            {
                try
                {
                    observerSawMainBlocked = mainBlocked.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
                    observerSawDedicated = dedicatedTicked.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
                    if (observerSawMainBlocked && observerSawDedicated)
                    {
                        using ManualResetEventSlim quiet = new ManualResetEventSlim(false);
                        quiet.Wait(WORLD_BLOCK_OBSERVATION_MILLISECONDS);
                    }
                    observedWhileBlocked = Volatile.Read(ref dedicated.UpdateCount);
                }
                catch (Exception exception)
                {
                    observerFailure = exception;
                }
                finally
                {
                    releaseMain.Set();
                }
            });
            observer.Start();
            Volatile.Write(ref blockMain, 1);
            World.Instance.EarlyUpdate();
            World.Instance.Update();
            bool observerJoined = observer.Join(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
            if (!observerJoined)
            {
                releaseMain.Set();
                observerJoined = observer.Join(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
            }
            Assert.That(observerJoined, Is.True, "The World-block observer thread did not finish.");
            Assert.That(observerFailure, Is.Null);
            Assert.That(observerSawMainBlocked, Is.True, "The MainThread Root Update did not block the World owner.");
            Assert.That(observerSawDedicated, Is.True,
                "The Dedicated Root did not consume the already-published pulse while the World was blocked.");
            Assert.That(observedWhileBlocked, Is.GreaterThan(dedicatedBaseline));
            Assert.That(Volatile.Read(ref dedicated.UpdateCount), Is.EqualTo(observedWhileBlocked),
                "No new Dedicated pulse may arrive while the World main thread is blocked.");
            Volatile.Write(ref blockMain, 0);
            World.Instance.LateUpdate();
            dedicatedTicked.Reset();
            pumpFrame();
            Assert.That(dedicatedTicked.Wait(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS)), Is.True,
                "The Dedicated Root did not resume after the World main thread was unblocked.");
            Assert.That(Volatile.Read(ref dedicated.UpdateCount), Is.GreaterThan(observedWhileBlocked));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            releaseMain.Set();
            observer?.Join(TimeSpan.FromSeconds(MESSAGE_TEST_TIMEOUT_SECONDS));
            manager.Dispose();
            Log.Logger = previousLogger;
        }
    }


    /// <summary>Dedicated Timer work runs on its owner and non-owner Timer operations fail before state changes.</summary>
    [Test]
    public void DedicatedTimerRunsAndRejectsNonOwnerOperations()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TestRootUpdateProbe? probe = null;
        TimerComponent? timer = null;

        async ETTask Initialize(Root root)
        {
            timer = root.Scene.AddComponent<TimerComponent>();
            probe = root.Scene.AddChild<TestRootUpdateProbe>();
            await ETTask.CompletedTask;
        }

        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(DedicatedTimerRunsAndRejectsNonOwnerOperations), ERootSchedulingMode.DedicatedThread,
                useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TimerComponent rootTimer = timer!;
            TestRootUpdateProbe dedicatedProbe = probe!;
            settleDedicatedPulses(manager, root, dedicatedProbe);
            World.Instance.Update();
            World.Instance.LateUpdate();

            using ManualResetEventSlim scheduled = new ManualResetEventSlim();
            using ManualResetEventSlim successDone = new ManualResetEventSlim();
            using ManualResetEventSlim cancelDone = new ManualResetEventSlim();
            int scheduledThread = 0;
            int successThread = 0;
            int cancelThread = 0;
            bool successResult = false;
            bool cancelResult = false;
            int scheduleOnce = 0;
            long ownedTimerId = 0;
            ETCancellationToken? cancelToken = null;
            ETTask<bool>? cancelWait = null;

            async ETTask ObserveSuccess(ETTask<bool> wait)
            {
                successResult = await wait;
                successThread = Environment.CurrentManagedThreadId;
                successDone.Set();
            }

            async ETTask ObserveCancel(ETTask<bool> wait)
            {
                cancelResult = await wait;
                cancelThread = Environment.CurrentManagedThreadId;
                cancelDone.Set();
            }

            dedicatedProbe.OnUpdate = () =>
            {
                if (Interlocked.Exchange(ref scheduleOnce, 1) != 0)
                {
                    return;
                }
                scheduledThread = Environment.CurrentManagedThreadId;
                ETTask<bool> successWait = rootTimer.WaitDurationAsync(TIMER_WAIT_MILLISECONDS);
                ObserveSuccess(successWait).Coroutine();
                cancelToken = new ETCancellationToken();
                cancelWait = rootTimer.WaitDurationAsync(TIMER_FAR_FUTURE_MILLISECONDS, cancelToken);
                ObserveCancel(cancelWait).Coroutine();
                ownedTimerId = rootTimer.NewOnceTimer(TIMER_FAR_FUTURE_MILLISECONDS, 0, null);
                scheduled.Set();
            };

            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
            pumpUntil(() => scheduled.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(scheduledThread, Is.EqualTo(root.OwnerThreadId));
            Assert.That(ownedTimerId, Is.GreaterThan(0));

            InvalidOperationException foreignCreate = Assert.Throws<InvalidOperationException>(() =>
                rootTimer.NewOnceTimer(TIMER_FAR_FUTURE_MILLISECONDS, 0, null))!;
            Assert.That(foreignCreate.Message, Does.Contain(root.OwnerThreadId.ToString()));
            ETTask<bool> foreignWait = rootTimer.WaitDurationAsync(TIMER_WAIT_MILLISECONDS);
            Assert.That(foreignWait.IsCompleted, Is.True);
            Assert.Throws<InvalidOperationException>(() => foreignWait.GetResult());
            long attemptedId = ownedTimerId;
            Assert.Throws<InvalidOperationException>(() => rootTimer.CancelTimer(ref attemptedId));
            Assert.That(attemptedId, Is.EqualTo(ownedTimerId));
            Assert.That(cancelDone.IsSet, Is.False);

            cancelToken!.Cancel();
            Assert.That(cancelDone.IsSet, Is.False,
                "A cross-thread cancellation token callback must post the Timer change to its owner context.");
            pumpUntil(() => cancelDone.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(cancelResult, Is.False);
            Assert.That(cancelThread, Is.EqualTo(root.OwnerThreadId));
            pumpUntil(() => successDone.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(successResult, Is.True);
            Assert.That(successThread, Is.EqualTo(root.OwnerThreadId));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            Log.Logger = previousLogger;
            TimeInfo.Instance.ServerMinusClientTime = NO_SERVER_TIME_OFFSET;
        }
    }

    /// <summary>A MainThread Timer still waits, completes and cancels through its existing owner flow.</summary>
    [Test]
    public void MainThreadTimerBehaviorRemainsCompatible()
    {
        RootManager manager = new RootManager();
        manager.Init();
        registerSingleton.Invoke(manager, null);
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        TimerComponent? timer = null;

        async ETTask Initialize(Root root)
        {
            timer = root.Scene.AddComponent<TimerComponent>();
            await ETTask.CompletedTask;
        }

        try
        {
            TestRootInit.CustomInitialization = Initialize;
            completeRootCreation(manager.Create(FIRST_MANAGED_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(MainThreadTimerBehaviorRemainsCompatible), ERootSchedulingMode.MainThread,
                useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            Root root = manager.Get(FIRST_MANAGED_ROOT_ID);
            TimerComponent rootTimer = timer!;
            using ManualResetEventSlim completed = new ManualResetEventSlim();
            int completionThread = 0;
            bool result = false;

            async ETTask Observe(ETTask<bool> wait)
            {
                result = await wait;
                completionThread = Environment.CurrentManagedThreadId;
                completed.Set();
            }

            ETTask<bool> wait = rootTimer.WaitDurationAsync(TIMER_WAIT_MILLISECONDS);
            Observe(wait).Coroutine();
            pumpUntil(() => completed.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS);
            Assert.That(result, Is.True);
            Assert.That(completionThread, Is.EqualTo(root.OwnerThreadId));

            long timerId = rootTimer.NewOnceTimer(TIMER_FAR_FUTURE_MILLISECONDS, 0, null);
            Assert.That(rootTimer.CancelTimer(ref timerId), Is.True);
            Assert.That(timerId, Is.Zero);
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            Log.Logger = previousLogger;
        }
    }

    private static uint expectedTimeSince2022(long frameTimeSince1970Ms)
    {
        long epoch1970Ms = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks / TimeSpan.TicksPerMillisecond;
        long epoch2022Ms = new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks / TimeSpan.TicksPerMillisecond;
        return (uint)((frameTimeSince1970Ms - (epoch2022Ms - epoch1970Ms)) / 1000) & IdGenerator.Mask30bit;
    }

}
