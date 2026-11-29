using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Bliss.Core;
using Bliss.Core.Network;
using ET;

namespace Bliss
{
    /// <summary>Coordinates client authentication through Realm and Gate.</summary>
    public static class LoginHelper
    {
        private const int INITIAL_RETRY_DELAY_MS = 250;
        private const int MAX_RETRY_DELAY_MS = 2000;
        private const float MIN_RETRY_JITTER = 0.75f;
        private const int LOGIN_TIMEOUT_MS = 60000;

        /// <summary>Logs in through Realm and Gate, retrying explicit RootNotReady responses within a single deadline.</summary>
        /// <param name="clientScene">The client scene that owns the resulting session.</param>
        /// <param name="account">The account to authenticate.</param>
        /// <param name="password">The account password.</param>
        /// <param name="ctx">The optional cancellation source for the entire login operation.</param>
        /// <exception cref="ArgumentNullException">The client scene is null.</exception>
        /// <exception cref="InvalidOperationException">The client has no network component or another login is in progress.</exception>
        /// <exception cref="TaskAbortedException">The caller canceled the login.</exception>
        /// <exception cref="TaskTimeoutException">The login exceeded its overall deadline.</exception>
        public static ETTask Login(LogicScene clientScene, string account, string password, ETCancellationToken ctx)
        {
            if (clientScene == null)
            {
                throw new ArgumentNullException(nameof(clientScene));
            }
            NetworkComponent networkComponent = clientScene.GetComponent<NetworkComponent>()
                ?? throw new InvalidOperationException("The client scene has no network component.");
            return LoginAsync(clientScene, networkComponent, account, password, ctx);
        }

        private static async ETTask LoginAsync(LogicScene clientScene, NetworkComponent networkComponent,
            string account, string password, ETCancellationToken ctx)
        {
            if (ctx.IsCancel())
            {
                throw new TaskAbortedException("Login canceled.", ctx);
            }
            foreach (Entity child in clientScene.Children.Values)
            {
                if (child is LoginDeadline && !child.IsDisposed)
                {
                    throw new InvalidOperationException("A login is already in progress for this client.");
                }
            }
            Stopwatch elapsed = Stopwatch.StartNew();
            // ETCancellationToken has no linked source or CancelAfter; a scene entity observes the monotonic clock.
            ETCancellationToken operation = new ETCancellationToken();
            long networkInstanceId = networkComponent.InstanceId;
            LoginDeadline deadline = clientScene.AddChild<LoginDeadline>();
            deadline.Elapsed = elapsed;
            deadline.TimeoutMilliseconds = LOGIN_TIMEOUT_MS;
            deadline.Cancellation = operation;

            void CancelOperation()
            {
                operation.Cancel();
            }

            void CheckStopped()
            {
                if (ctx.IsCancel())
                {
                    throw new TaskAbortedException("Login canceled.", ctx);
                }
                if (deadline.IsDisposed)
                {
                    throw new TaskAbortedException("Login canceled because its scene was destroyed.", operation);
                }
                if (deadline.TimedOut || elapsed.ElapsedMilliseconds >= LOGIN_TIMEOUT_MS)
                {
                    throw new TaskTimeoutException("Login exceeded its 60-second deadline.");
                }
                if (networkComponent.IsDisposed || networkComponent.InstanceId != networkInstanceId)
                {
                    throw new RpcException(ConnectionError.ERR_RpcFail, "Login network was closed.");
                }
            }

            ctx?.Add(CancelOperation);
            ExceptionDispatchInfo failure = null;
            try
            {
                try
                {
                    clientScene.RemoveComponent<ClientSessionComponent>();
                    await LoginAttempts(clientScene, networkComponent, account, password, operation, deadline, CheckStopped);
                }
                catch (OperationCanceledException exception) when (
                    exception is TaskAbortedException aborted && aborted.ETCancellationToken == operation)
                {
                    if (ctx.IsCancel() || deadline.IsDisposed)
                    {
                        throw new TaskAbortedException("Login canceled.", exception, ctx.IsCancel() ? ctx : operation);
                    }
                    if (deadline.TimedOut || elapsed.ElapsedMilliseconds >= LOGIN_TIMEOUT_MS)
                    {
                        throw new TaskTimeoutException("Login exceeded its 60-second deadline.", exception);
                    }
                    throw;
                }
                catch (RpcException exception) when (
                    ctx.IsCancel() || deadline.IsDisposed || elapsed.ElapsedMilliseconds >= LOGIN_TIMEOUT_MS)
                {
                    if (ctx.IsCancel() || deadline.IsDisposed)
                    {
                        throw new TaskAbortedException("Login canceled.", exception, ctx.IsCancel() ? ctx : operation);
                    }
                    throw new TaskTimeoutException("Login exceeded its 60-second deadline.", exception);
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
                throw new AggregateException("Login operation cleanup failed.", cleanupFailures);
            }
            failure?.Throw();
        }

        private static async ETTask LoginAttempts(LogicScene clientScene, NetworkComponent networkComponent,
            string account, string password, ETCancellationToken operation, LoginDeadline deadline, Action checkStopped)
        {
            int retryDelay = INITIAL_RETRY_DELAY_MS;
            while (true)
            {
                checkStopped();
                R2C_Login r2C_Login;
                Session realmSession = networkComponent.CreateConnection(NetworkHelper.ToIPEndPoint("127.0.0.1", 30300));
                realmSession.FailPendingCallsOnDestroy = true;
                try
                {
                    r2C_Login = await realmSession.Call(new C2R_Login() { Account = account, Password = password }, operation) as R2C_Login;
                }
                catch (Exception failure)
                {
                    DisposeFailedSession(realmSession, failure);
                    throw;
                }
                realmSession.Dispose();

                checkStopped();
                if (r2C_Login == null)
                {
                    throw new InvalidOperationException("Realm login returned an invalid response.");
                }

                if (r2C_Login.Error == ErrorCode.ERR_Success)
                {
                    Session gateSession = networkComponent.CreateConnection(NetworkHelper.ToIPEndPoint(r2C_Login.GateAddress));
                    gateSession.FailPendingCallsOnDestroy = true;
                    G2C_Login g2CLogin;
                    try
                    {
                        g2CLogin = await gateSession.Call(new C2G_Login
                        {
                            GateToken = r2C_Login.GateToken,
                        }, operation) as G2C_Login;

                        checkStopped();
                        if (g2CLogin == null)
                        {
                            throw new InvalidOperationException("Gate login returned an invalid response.");
                        }

                    }
                    catch (Exception failure)
                    {
                        DisposeFailedSession(gateSession, failure);
                        throw;
                    }

                    if (g2CLogin.Error == ErrorCode.ERR_Success)
                    {
                        gateSession.FailPendingCallsOnDestroy = false;
                        Player player = null;
                        ClientSessionComponent previousSession = clientScene.GetComponent<ClientSessionComponent>();
                        try
                        {
                            clientScene.AddComponent<ClientSessionComponent, Session>(gateSession);
                            player = clientScene.AddChild<Player, string>(account);
                            EventSystem.Instance.Push(clientScene, new Event_LoginSuccess());
                            Log.Info("登录成功");
                        }
                        catch (Exception failure)
                        {
                            CleanupFailedPublication(clientScene, gateSession, player, previousSession, failure);
                            throw;
                        }
                        return;
                    }

                    gateSession.Dispose();
                    if (g2CLogin.Error != ErrorCode.ERR_ROOT_NOT_READY)
                    {
                        Log.Error($"登录失败: {g2CLogin.Error}");
                        return;
                    }
                }
                else if (r2C_Login.Error != ErrorCode.ERR_ROOT_NOT_READY)
                {
                    Log.Error($"登录失败: {r2C_Login.Error}");
                    return;
                }
                checkStopped();
                long jitteredDelay = (long)(retryDelay *
                    (MIN_RETRY_JITTER + RandomGenerator.RandFloat() * (1f - MIN_RETRY_JITTER)));
                await WaitRetry(deadline, jitteredDelay, operation);
                checkStopped();
                retryDelay = Math.Min(retryDelay * 2, MAX_RETRY_DELAY_MS);
            }
        }

        private static async ETTask WaitRetry(LoginDeadline deadline, long delay, ETCancellationToken operation)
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

        private static void DisposeFailedSession(Session session, Exception failure)
        {
            try
            {
                session.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Login failed and its temporary session could not be released.",
                    failure, cleanupFailure);
            }
        }

        private static void CleanupFailedPublication(LogicScene clientScene, Session session, Player player,
            ClientSessionComponent previousSession, Exception failure)
        {
            List<Exception> cleanupFailures = new List<Exception>();
            try
            {
                ClientSessionComponent currentSession = clientScene.GetComponent<ClientSessionComponent>();
                if (currentSession != null && currentSession != previousSession)
                {
                    clientScene.RemoveComponent<ClientSessionComponent>();
                }
            }
            catch (Exception cleanupFailure)
            {
                cleanupFailures.Add(cleanupFailure);
            }
            try
            {
                if (!session.IsDisposed)
                {
                    session.Dispose();
                }
            }
            catch (Exception cleanupFailure)
            {
                cleanupFailures.Add(cleanupFailure);
            }
            try
            {
                player?.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                cleanupFailures.Add(cleanupFailure);
            }
            if (cleanupFailures.Count > 0)
            {
                cleanupFailures.Insert(0, failure);
                throw new AggregateException("Login publication and cleanup failed.", cleanupFailures);
            }
        }
    }

    /// <summary>Enforces a login deadline on the client scene's update thread.</summary>
    [EntitySystemOf(typeof(LoginDeadline))]
    public static partial class LoginDeadlineSystems
    {
        private static void Destroy(this LoginDeadline self)
        {
            self.Cancellation?.Cancel();
        }

        private static void Update(this LoginDeadline self)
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
}