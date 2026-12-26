using System;
using Bliss.Core;
using ET;

namespace Bliss
{
    public static class Entry
    {
        public static void Start()
        {
            Log.Info($"[HybridCLR]Loading {nameof(Entry)}  {typeof(Entry).Assembly.Location}");
            StartAsync().Coroutine();
        }

        private static async ETTask StartAsync()
        {
            try
            {
#if DOTNET
                Bliss.Server.MongoRegister.Init();
#endif
                MemoryPackSerializerRegister.Init();
                World.Instance.AddSingleton<MessageOpcodeManager>();
                World.Instance.AddSingleton<LogMsg>();
                World.Instance.AddSingleton<GameNetworkManager>();
            
                //创建支持reload的 singleton
                TypeManager.Instance.CreateAutoSingletonManager();

#if DOTNET
                Log.Info("Before RootManager Create. Current Thread ID: " + Environment.CurrentManagedThreadId);
                await RootManager.Instance.Create(0, 0, ELogicSceneType.Main, nameof(ELogicSceneType.Main),
                    useInitializationGate: true);
                Log.Info("After RootManager Create. Current Thread ID: " + Environment.CurrentManagedThreadId);
                await EventSystem.Instance.Invoke<Invoke_CreateConfiguredServerRoots, ETTask>(
                    (long)ELogicSceneType.Main, new Invoke_CreateConfiguredServerRoots());
                RootManager.Instance.TryRunIfNotStopping(
                    () => Log.Info("==============Server Init Success=============="));
#else
                await RootManager.Instance.Create(0, 0, ELogicSceneType.Main, nameof(ELogicSceneType.Main));
#endif
            }
            catch (Exception exception)
            {
#if DOTNET
                RootManager.Instance.ReportFatal(exception);
#else
                throw;
#endif
            }
        }
    }

    public struct Event_InitProcessEntry
    {
        
    }
    
    public struct Event_InitProcessEntry_Demo
    {
        
    }

#if DOTNET
    /// <summary>Requests initialization of the configured Roots after Main is ready.</summary>
    public struct Invoke_CreateConfiguredServerRoots
    {
    }
#endif
}