using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using ET;
using Bliss.Core;
using Bliss.CharacterMovement;
using Bliss.Id;

namespace Bliss
{
    /// <summary>Tracks the independent cancellation budget for a Map enter retry operation.</summary>
    public sealed class MapEnterDeadline : Entity, IUpdate, IDestroy
    {
        /// <summary>The elapsed time since the Map enter operation started.</summary>
        public Stopwatch Elapsed;

        /// <summary>The maximum duration of the Map enter operation in milliseconds.</summary>
        public long TimeoutMilliseconds;

        /// <summary>The cancellation source shared by the Map enter pending operations.</summary>
        public ETCancellationToken Cancellation;

        /// <summary>Whether the Map enter deadline has expired.</summary>
        public bool TimedOut;

        /// <summary>The elapsed millisecond at which the pending retry may resume.</summary>
        public long RetryAtMilliseconds;

        /// <summary>The pending retry delay, or null when no retry is waiting.</summary>
        public ETTask RetryWait;
    }

    /// <summary>Updates Map enter retry waits and the 60-second deadline on the scene update thread.</summary>
    [EntitySystemOf(typeof(MapEnterDeadline))]
    public static partial class MapEnterDeadlineSystems
    {
        private static void Destroy(this MapEnterDeadline self)
        {
            self.Cancellation?.Cancel();
        }

        private static void Update(this MapEnterDeadline self)
        {
            long elapsed = self.Elapsed.ElapsedMilliseconds;
            if (self.TimedOut)
            {
                return;
            }
            if (elapsed >= self.TimeoutMilliseconds)
            {
                self.TimedOut = true;
                self.Cancellation.Cancel();
                return;
            }
            if (self.RetryWait != null && elapsed >= self.RetryAtMilliseconds)
            {
                ETTask wait = self.RetryWait;
                self.RetryWait = null;
                wait.SetResult();
            }
        }
    }

    public  static class MapHelper
    {
        private const int INITIAL_RETRY_DELAY_MS = 250;
        private const int MAX_RETRY_DELAY_MS = 2000;
        private const float MIN_RETRY_JITTER = 0.75f;
        private const int ENTER_MAP_TIMEOUT_MS = 60000;

        /// <summary>Enters a Map, retrying only explicit target-RootNotReady responses.</summary>
        /// <param name="clientScene">The client scene that owns the Gate session.</param>
        /// <param name="mapId">The configured destination Map identifier.</param>
        /// <param name="ctx">The UI operation cancellation token.</param>
        /// <returns>True when the Map scene transition completes; false for an immediate business error or canceled wait.</returns>
        /// <exception cref="ArgumentNullException">The client scene is null.</exception>
        /// <exception cref="TaskAbortedException">The caller canceled the operation or destroyed the scene.</exception>
        /// <exception cref="TaskTimeoutException">The operation exceeded its 60-second budget.</exception>
        public static async ETTask<bool> EnterMap(LogicScene clientScene, int mapId, ETCancellationToken ctx)
        {
            if (clientScene == null)
            {
                throw new ArgumentNullException(nameof(clientScene));
            }
            ClientSessionComponent sessionComponent = clientScene.GetComponent<ClientSessionComponent>();
            Session session = sessionComponent == null ? null : (Session)sessionComponent.Session;
            if (session == null)
            {
                return false;
            }
            if (ctx != null && ctx.IsCancel())
            {
                throw new TaskAbortedException("Enter Map canceled.", ctx);
            }

            Stopwatch elapsed = Stopwatch.StartNew();
            ETCancellationToken operation = new ETCancellationToken();
            MapEnterDeadline deadline = clientScene.AddChild<MapEnterDeadline>();
            deadline.Elapsed = elapsed;
            deadline.TimeoutMilliseconds = ENTER_MAP_TIMEOUT_MS;
            deadline.Cancellation = operation;

            void CancelOperation()
            {
                operation.Cancel();
            }

            void CheckStopped()
            {
                if (ctx != null && ctx.IsCancel())
                {
                    throw new TaskAbortedException("Enter Map canceled.", ctx);
                }
                if (deadline.IsDisposed)
                {
                    throw new TaskAbortedException("Enter Map canceled because its scene was destroyed.", operation);
                }
                if (deadline.TimedOut || elapsed.ElapsedMilliseconds >= ENTER_MAP_TIMEOUT_MS)
                {
                    throw new TaskTimeoutException("Enter Map exceeded its 60-second budget.");
                }
                if (session.IsDisposed)
                {
                    throw new RpcException(ConnectionError.ERR_RpcFail, "Gate session was closed.");
                }
            }

            ctx?.Add(CancelOperation);
            ExceptionDispatchInfo failure = null;
            bool enteredMap = false;
            try
            {
                try
                {
                    enteredMap = await EnterMapAttempts(
                        clientScene, session, mapId, operation, deadline, CheckStopped);
                }
                catch (OperationCanceledException exception) when (
                    exception is TaskAbortedException aborted && aborted.ETCancellationToken == operation)
                {
                    if (ctx != null && ctx.IsCancel())
                    {
                        throw new TaskAbortedException("Enter Map canceled.", exception, ctx);
                    }
                    if (deadline.IsDisposed)
                    {
                        throw new TaskAbortedException("Enter Map canceled because its scene was destroyed.", exception, operation);
                    }
                    if (deadline.TimedOut || elapsed.ElapsedMilliseconds >= ENTER_MAP_TIMEOUT_MS)
                    {
                        throw new TaskTimeoutException("Enter Map exceeded its 60-second budget.", exception);
                    }
                    throw;
                }
                catch (RpcException exception) when (
                    (ctx != null && ctx.IsCancel()) ||
                    deadline.IsDisposed ||
                    elapsed.ElapsedMilliseconds >= ENTER_MAP_TIMEOUT_MS)
                {
                    if (ctx != null && ctx.IsCancel())
                    {
                        throw new TaskAbortedException("Enter Map canceled.", exception, ctx);
                    }
                    if (deadline.IsDisposed)
                    {
                        throw new TaskAbortedException("Enter Map canceled because its scene was destroyed.", exception, operation);
                    }
                    throw new TaskTimeoutException("Enter Map exceeded its 60-second budget.", exception);
                }
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }

            List<Exception> cleanupFailures = new List<Exception>();
            try
            {
                ctx?.Remove(CancelOperation);
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
            }
            try
            {
                deadline.Dispose();
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
            }
            if (cleanupFailures.Count > 0)
            {
                if (failure != null)
                {
                    cleanupFailures.Insert(0, failure.SourceException);
                }
                throw new AggregateException("Enter Map operation cleanup failed.", cleanupFailures);
            }
            failure?.Throw();
            return enteredMap;
        }

        private static async ETTask<bool> EnterMapAttempts(LogicScene clientScene, Session session, int mapId,
            ETCancellationToken operation, MapEnterDeadline deadline, Action checkStopped)
        {
            int retryDelay = INITIAL_RETRY_DELAY_MS;
            while (true)
            {
                checkStopped();
                G2C_EnterMap g2cEnterMap = await session.Call(new C2G_EnterMap
                {
                    MapId = mapId,
                }, operation) as G2C_EnterMap;
                checkStopped();

                if (g2cEnterMap == null)
                {
                    throw new InvalidOperationException("Enter Map returned an invalid response.");
                }
                if (g2cEnterMap.Error == ErrorCode.ERR_Success)
                {
                    break;
                }
                if (g2cEnterMap.Error != ErrorCode.ERR_ROOT_NOT_READY)
                {
                    Log.Error($"进入地图失败: {g2cEnterMap.Error}");
                    NotifyEnterMapCanceled(clientScene);
                    return false;
                }

                checkStopped();
                long jitteredDelay = (long)(retryDelay *
                    (MIN_RETRY_JITTER + RandomGenerator.RandFloat() * (1f - MIN_RETRY_JITTER)));
                await WaitRetry(deadline, jitteredDelay, operation);
                checkStopped();
                retryDelay = Math.Min(retryDelay * 2, MAX_RETRY_DELAY_MS);
            }

            //等待场景切换完成信号
            var waitChangeScene = await clientScene.GetComponent<ObjectWait>()
                .Wait<Wait_FinishChangeLevelScene>(operation);
            checkStopped();
            if (waitChangeScene.Error != WaitTypeError.Success)
            {
                return false;
            }
            Log.Info($"进入地图{mapId}成功");
            return true;
        }

        private static void NotifyEnterMapCanceled(LogicScene clientScene)
        {
            clientScene.GetComponent<ObjectWait>()?.Notify(new Wait_CreateMyUnit { Error = WaitTypeError.Cancel });
            clientScene.GetComponent<ObjectWait>()?.Notify(new Wait_LoadLevelSceneView { Error = WaitTypeError.Cancel });
            clientScene.GetComponent<ObjectWait>()?.Notify(new Wait_CreateLevelScene { Error = WaitTypeError.Cancel });
            clientScene.GetComponent<CurrentSceneComponent>()?.CurrentScene?.Dispose();
        }

        private static async ETTask WaitRetry(MapEnterDeadline deadline, long delay,
            ETCancellationToken operation)
        {
            ETTask wait = ETTask.Create();
            deadline.RetryAtMilliseconds = deadline.Elapsed.ElapsedMilliseconds + delay;
            deadline.RetryWait = wait;

            void CancelWait()
            {
                if (deadline.RetryWait == wait)
                {
                    deadline.RetryWait = null;
                    wait.SetResult();
                }
            }

            try
            {
                operation.Add(CancelWait);
                await wait;
            }
            finally
            {
                operation.Remove(CancelWait);
            }
        }
        
        /// <summary>Creates the client GameplayWorld and its gameplay managers.</summary>
        /// <param name="clientScene">The client scene that owns the World.</param>
        /// <returns>The initialized GameplayWorld.</returns>
        public static async ETTask<GameplayWorld> CreateGameplayWorld(LogicScene clientScene)
        {
            var gameplayWorld = GameplayWorldFactory.Create(
                clientScene,
                GameplayWorldFactory.DEFAULT_WORLD_ID,
                IdGenerator.Instance.GenerateInstanceId(),
                GameplayWorldFactory.DEFAULT_WORLD_NAME);
            gameplayWorld.AddComponent<UnitManager>();
            gameplayWorld.AddComponent<BulletManager>();
            gameplayWorld.AddComponent<SceneActorManager>();
            gameplayWorld.AddComponent<AoiManagerComponent>();
            gameplayWorld.AddComponent<KinematicMoverManager, KinematicMoverManagerSettings>(new KinematicMoverManagerSettings()
            {
                AutoSimulation = true,
                Interpolate = true,
                InterpolateMotor = true,
                InterpolateMover = true,
            });
            await EventSystem.Instance.PushAsync((LogicScene)gameplayWorld, new Event_AfterCreateGameplayWorld());
                
            var currentSceneCmp = clientScene.AddComponent<CurrentSceneComponent>();
            currentSceneCmp.GameplayWorld = gameplayWorld;
            
            return gameplayWorld;
        }

        /// <summary>
        /// Prepares and enables a destination LevelScene, then completes client scene-transition cleanup.
        /// </summary>
        /// <param name="clientScene">The client scene coordinating the map transition.</param>
        /// <param name="gameplayWorld">The GameplayWorld that owns the destination LevelScene.</param>
        /// <param name="levelConfigId">The destination Level configuration identifier.</param>
        /// <param name="levelId">The destination LevelScene identifier within the GameplayWorld.</param>
        public static async ETTask ChangeMap(LogicScene clientScene, GameplayWorld gameplayWorld, int levelConfigId, long levelId)
        {
            var waitChangeLevelViewTcs = clientScene.GetComponent<ObjectWait>().Wait<Wait_LoadLevelSceneView>();
            var waitCreateMyUnitTcs =  clientScene.GetComponent<ObjectWait>().Wait<Wait_CreateMyUnit>();

            await EventSystem.Instance.PushAsync(clientScene, new Event_StartChangeLevelScene());
            var currentSceneComponent = clientScene.GetComponent<CurrentSceneComponent>();
            currentSceneComponent.CurrentScene?.Dispose();
            
            var unitManager = gameplayWorld.GetComponent<UnitManager>();
            
            //Create Level Scene
            LevelConfig levelConfig = ConfigManager.Instance.Tables.TbLevelConfig.GetOrDefault(levelConfigId);
            LogicScene levelScene;
            try
            {
                levelScene = await LevelSceneFactory.Create(gameplayWorld, gameplayWorld, levelConfigId, levelId, levelConfig.Name);
            }
            catch (Exception exception)
            {
                Log.Error(exception);
                currentSceneComponent.CurrentScene = null;
                ObjectWait objectWait = clientScene.GetComponent<ObjectWait>();
                objectWait.Notify(new Wait_CreateLevelScene { Error = WaitTypeError.Cancel });
                objectWait.Notify(new Wait_CreateMyUnit { Error = WaitTypeError.Cancel });
                objectWait.Notify(new Wait_LoadLevelSceneView { Error = WaitTypeError.Cancel });
                objectWait.Notify(new Wait_FinishChangeLevelScene { Error = WaitTypeError.Cancel });
                await EventSystem.Instance.PushAsync(clientScene, new Event_EndChangeLevelScene());
                return;
            }

            currentSceneComponent.CurrentScene = levelScene;
            clientScene.GetComponent<ObjectWait>().Notify(new Wait_CreateLevelScene());
            
            
            //等待CreateMyUnit的消息
            var waitCreateMyUnit = await waitCreateMyUnitTcs;
            if (waitCreateMyUnit.Error != WaitTypeError.Success)
            {
                levelScene.Dispose();
                currentSceneComponent.CurrentScene = null;
                clientScene.GetComponent<ObjectWait>().Notify(
                    new Wait_LoadLevelSceneView { Error = WaitTypeError.Cancel });
                clientScene.GetComponent<ObjectWait>().Notify(
                    new Wait_FinishChangeLevelScene { Error = WaitTypeError.Cancel });
                await EventSystem.Instance.PushAsync(clientScene, new Event_EndChangeLevelScene());
                return;
            }
            
            M2C_CreateMyUnit m2CCreateMyUnit = waitCreateMyUnit.Message;
            //从服务过来的NetRole,在本地需要对调一下
            (m2CCreateMyUnit.Unit.LocalRole, m2CCreateMyUnit.Unit.RemoteRole) = (m2CCreateMyUnit.Unit.RemoteRole, m2CCreateMyUnit.Unit.LocalRole);
            long previousObserveUnitId = unitManager.ObserveUnitId;
            Unit localUnit = null;
            try
            {
                DTOUnitInfo unitInfo = m2CCreateMyUnit.Unit;
                localUnit = UnitHelper.CreateMinimalUnit(
                    levelScene,
                    unitInfo.ConfigId,
                    unitInfo.UnitId,
                    unitInfo.LocalRole,
                    unitInfo.RemoteRole,
                    unitInfo.Position,
                    unitInfo.Rotation);
                await LevelSceneFactory.Enable(
                    levelScene,
                    localUnit);
            }
            catch (Exception exception)
            {
                List<Exception> cleanupExceptions = new List<Exception>();
                try
                {
                    if (!levelScene.IsDisposed)
                    {
                        levelScene.Dispose();
                    }
                }
                catch (Exception cleanupException)
                {
                    cleanupExceptions.Add(cleanupException);
                }

                try
                {
                    unitManager.ObserveUnitId = previousObserveUnitId;
                }
                catch (Exception cleanupException)
                {
                    cleanupExceptions.Add(cleanupException);
                }

                cleanupExceptions.Insert(0, exception);
                Exception failure = cleanupExceptions.Count == 1
                    ? exception
                    : new AggregateException("LevelScene enabling and client-unit cleanup failed.", cleanupExceptions);
                Log.Error(failure);
                currentSceneComponent.CurrentScene = null;
                ObjectWait objectWait = clientScene.GetComponent<ObjectWait>();
                objectWait.Notify(new Wait_LoadLevelSceneView { Error = WaitTypeError.Cancel });
                objectWait.Notify(new Wait_FinishChangeLevelScene { Error = WaitTypeError.Cancel });
                await EventSystem.Instance.PushAsync(clientScene, new Event_EndChangeLevelScene());
                return;
            }

            clientScene.GetComponent<ObjectWait>().Notify(new Wait_LoadLevelSceneView());
            try
            {
                await EventSystem.Instance.PushRequiredAsync(clientScene, new Event_AfterEnableLevelScene());
            }
            catch (Exception exception)
            {
                Log.Error(exception);
            }

            var waitChangeLevelView = await waitChangeLevelViewTcs;
            if (waitChangeLevelView.Error != WaitTypeError.Success)
            {
                clientScene.GetComponent<ObjectWait>().Notify(
                    new Wait_FinishChangeLevelScene { Error = WaitTypeError.Cancel });
                await EventSystem.Instance.PushAsync(clientScene, new Event_EndChangeLevelScene());
                return;
            }

            
            await EventSystem.Instance.PushAsync(clientScene, new Event_EndChangeLevelScene());
            
            //通知等待场景切换的协程
            clientScene.GetComponent<ObjectWait>().Notify(new Wait_FinishChangeLevelScene());
        }

        public static Session GetPlayerSession(LogicScene levelScene)
        {
            var clientSessionCmp = GetComponentInParentScene<ClientSessionComponent>(levelScene);
            return (Session)clientSessionCmp.Session;
        }
        
        public static T GetComponentInParentScene<T>(LogicScene scene) where T : Entity
        {
            var componentRef = scene.GetComponent<ComponentRef<T>>();
            if (componentRef == null)
            {
                LogicScene tempScene = scene.Parent as LogicScene;
                while (tempScene != null)
                {
                    var com = tempScene.GetComponent<T>();
                    if (com != null)
                    {
                        componentRef = scene.AddComponent<ComponentRef<T>>();
                        componentRef.SetComponent(com);
                        break;
                    }

                    if (tempScene == tempScene.Parent)
                    {
                        break;
                    }
                    tempScene = tempScene.Parent as LogicScene;
                }
            }

            return componentRef?.Component;
        }
    }
}