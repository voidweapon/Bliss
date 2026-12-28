using static Bliss.GameplayIntegrationTest.IntegrationRootTestHelper;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Exercises a production cross-Root business flow on MainThread and DedicatedThread owners.</summary>
[NonParallelizable]
public sealed class DualSchedulingBusinessTests : MoverIntegrationTestBase
{
    private const int SENDER_ROOT_ID = 9301;
    private const int TARGET_GATE_ROOT_ID = 9302;
    private const string ACCOUNT = "dual-scheduling-account";

    /// <summary>The production Gate login-token flow reaches its owner and mutates its Gate session keys.</summary>
    [TestCase(ERootSchedulingMode.MainThread)]
    [TestCase(ERootSchedulingMode.DedicatedThread)]
    public void CrossRootGateLoginTokenCompletesOnOwner(ERootSchedulingMode mode)
    {
        ILogger previousLogger = Log.Logger;
        Log.Logger = new RecordingLogger();
        Options options = new Options { Process = ROOT_ZONE };
        ProcessMessageManager messages = new ProcessMessageManager();
        MessageOpcodeManager opcodes = new MessageOpcodeManager();
        LogMsg logMessages = new LogMsg();
        MessageDispatcher dispatcher = new MessageDispatcher();
        RootManager manager = new RootManager();
        ServerScene? gateScene = null;
        Root? sender = null;
        Root? target = null;
        using ManualResetEventSlim callDone = new(false);
        try
        {
            registerSingleton.Invoke(options, null);
            registerSingleton.Invoke(messages, null);
            opcodes.Init();
            registerSingleton.Invoke(opcodes, null);
            logMessages.Init();
            registerSingleton.Invoke(logMessages, null);
            dispatcher.Init();
            registerSingleton.Invoke(dispatcher, null);
            MemoryPackSerializerRegister.Init();
            TimeInfo.Instance.Init();
            TimeInfo.Instance.Update();
            manager.Init();
            registerSingleton.Invoke(manager, null);

            async ETTask InitializeSender(Root root)
            {
                root.Scene.AddComponent<NetworkEntityManagerComponent>();
                root.Scene.AddComponent<TimerComponent>();
                root.Scene.AddComponent<ProcessInnerMessageProxy>();
                root.Scene.AddComponent<MailBoxComponent, EMailBoxType>(EMailBoxType.UnOrderedMessage);
                root.Scene.AddComponent<MessageSender>();
                await ETTask.CompletedTask;
            }

            TestRootInit.CustomInitialization = InitializeSender;
            completeRootCreation(manager.Create(SENDER_ROOT_ID, ROOT_ZONE, ELogicSceneType.None,
                nameof(CrossRootGateLoginTokenCompletesOnOwner), mode, useInitializationGate: true));
            TestRootInit.CustomInitialization = null;
            sender = manager.Get(SENDER_ROOT_ID);
            Assert.That(sender, Is.Not.Null);

            int port = getAvailableUdpPort();
            gateScene = createServerScene(TARGET_GATE_ROOT_ID,
                (int)(mode == ERootSchedulingMode.DedicatedThread
                    ? EServerRootSchedulingMode.DedicatedThread : EServerRootSchedulingMode.MainThread),
                nameof(ELogicSceneType.Gate), "DualSchedulingGate", port);
            ConfigManager.Instance.Tables.TbServerScene.DataMap.Add(TARGET_GATE_ROOT_ID, gateScene);
            ConfigManager.Instance.Tables.TbServerScene.DataList.Add(gateScene);
            completeRootCreation(manager.Create(TARGET_GATE_ROOT_ID, ROOT_ZONE, ELogicSceneType.Gate,
                "DualSchedulingGate", mode, useInitializationGate: true));
            target = manager.Get(TARGET_GATE_ROOT_ID);
            Assert.That(target, Is.Not.Null);

            Assert.That(sender!.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(target!.InitializationState, Is.EqualTo(ERootInitializationState.Ready));
            Assert.That(sender.SchedulingMode, Is.EqualTo(mode));
            Assert.That(target.SchedulingMode, Is.EqualTo(mode));
            Assert.That(sender.RootAddress, Is.Not.EqualTo(target.RootAddress));
            if (mode == ERootSchedulingMode.DedicatedThread)
            {
                Assert.That(sender.OwnerThreadId, Is.Not.EqualTo(target.OwnerThreadId));
                Assert.That(sender.OwnerThreadId, Is.Not.EqualTo(Environment.CurrentManagedThreadId));
                Assert.That(target.OwnerThreadId, Is.Not.EqualTo(Environment.CurrentManagedThreadId));
            }
            else
            {
                Assert.That(sender.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
                Assert.That(target.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            }

            R2G_LoginTokenRequest request = new() { Account = ACCOUNT, Password = "synthetic-password" };
            IResponse? response = null;
            Exception? callFailure = null;
            async ETTask CallOnOwner()
            {
                try
                {
                    response = await sender.Scene.GetComponent<MessageSender>().Call(
                        new ActorAddress(target.RootAddress), request, needException: false);
                }
                catch (Exception error)
                {
                    callFailure = error;
                }
                finally
                {
                    callDone.Set();
                }
            }
            getRootOwnerContext(sender).Post(_ =>
            {
                _ = CallOnOwner();
            }, null);
            pumpUntil(() => callDone.IsSet, MESSAGE_TEST_TIMEOUT_SECONDS,
                "The production Gate login token response did not return to the sender owner.");
            Assert.That(callFailure, Is.Null);
            Assert.That(response, Is.InstanceOf<G2R_LoginTokenResponse>());
            G2R_LoginTokenResponse tokenResponse = (G2R_LoginTokenResponse)response!;
            Assert.That(tokenResponse.Error, Is.EqualTo(ErrorCode.ERR_Success));
            Assert.That(tokenResponse.RpcId, Is.EqualTo(request.RpcId));

            bool stateRead = false;
            string? observedAccount = null;
            int tokenCount = -1;
            getRootOwnerContext(target).Post(_ =>
            {
                Dictionary<long, string> tokens = target.Scene
                    .GetComponent<GateSessionKeyComponent>().SessionTokens;
                tokenCount = tokens.Count;
                observedAccount = tokens.TryGetValue(tokenResponse.Token, out string? account) ? account : null;
                Volatile.Write(ref stateRead, true);
            }, null);
            pumpUntil(() => Volatile.Read(ref stateRead), MESSAGE_TEST_TIMEOUT_SECONDS,
                "The target Gate owner did not observe the login token state.");
            Assert.That(tokenCount, Is.EqualTo(1));
            Assert.That(observedAccount, Is.EqualTo(ACCOUNT));

            DualSchedulingGatePingHandler.Count = 0;
            getRootOwnerContext(sender).Post(_ =>
            {
                sender.Scene.GetComponent<MessageSender>().Send(
                    new ActorAddress(target.RootAddress), new PingMessage());
            }, null);
            pumpUntil(() => Volatile.Read(ref DualSchedulingGatePingHandler.Count) == 1,
                MESSAGE_TEST_TIMEOUT_SECONDS, "The Gate owner did not run the one-way test probe.");
            Assert.That(Volatile.Read(ref DualSchedulingGatePingHandler.ThreadId), Is.EqualTo(target.OwnerThreadId));
            Assert.That(Volatile.Read(ref DualSchedulingGatePingHandler.RootId), Is.EqualTo(target.Id));
            if (mode == ERootSchedulingMode.DedicatedThread)
            {
                Assert.That(Volatile.Read(ref DualSchedulingGatePingHandler.ThreadId),
                    Is.Not.EqualTo(Environment.CurrentManagedThreadId));
            }
            pumpFrame();
            Assert.That(Volatile.Read(ref DualSchedulingGatePingHandler.Count), Is.EqualTo(1));
            bool stateReadAfterFrame = false;
            int tokenCountAfterFrame = -1;
            getRootOwnerContext(target).Post(_ =>
            {
                tokenCountAfterFrame = target.Scene.GetComponent<GateSessionKeyComponent>().SessionTokens.Count;
                Volatile.Write(ref stateReadAfterFrame, true);
            }, null);
            pumpUntil(() => Volatile.Read(ref stateReadAfterFrame), MESSAGE_TEST_TIMEOUT_SECONDS,
                "The target Gate owner did not re-read the session tokens after the extra frame.");
            Assert.That(tokenCountAfterFrame, Is.EqualTo(1));
        }
        finally
        {
            TestRootInit.CustomInitialization = null;
            manager.Dispose();
            DualSchedulingGatePingHandler.Count = 0;
            DualSchedulingGatePingHandler.ThreadId = 0;
            DualSchedulingGatePingHandler.RootId = 0;
            if (gateScene is not null)
            {
                ConfigManager.Instance.Tables.TbServerScene.DataMap.Remove(TARGET_GATE_ROOT_ID);
                ConfigManager.Instance.Tables.TbServerScene.DataList.Remove(gateScene);
            }
            dispatcher.Dispose();
            logMessages.Dispose();
            opcodes.Dispose();
            messages.Dispose();
            options.Dispose();
            Log.Logger = previousLogger;
        }
    }

    /// <summary>Records that a Gate owner executed a test-only one-way message.</summary>
    [MessageHandler(ELogicSceneType.Gate)]
    public sealed class DualSchedulingGatePingHandler : MessageHandler<LogicScene, PingMessage>
    {
        /// <summary>Number of messages delivered to Gate roots.</summary>
        public static int Count;

        /// <summary>Thread that delivered the last message.</summary>
        public static int ThreadId;

        /// <summary>Root that received the last message.</summary>
        public static int RootId;

        /// <inheritdoc />
        protected override async ETTask Run(LogicScene scene, PingMessage message)
        {
            Volatile.Write(ref ThreadId, Environment.CurrentManagedThreadId);
            Volatile.Write(ref RootId, scene.Root.Id);
            Interlocked.Increment(ref Count);
            await ETTask.CompletedTask;
        }
    }
}
