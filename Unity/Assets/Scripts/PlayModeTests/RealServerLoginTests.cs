#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Bliss;
using Bliss.Core.Network;
using Bliss.ViewModel;
using ET;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>Exercises the production Unity boot chain against the real Server.</summary>
public class RealServerLoginTests
{
    private const float CLIENT_READY_TIMEOUT_SECONDS = 30f;
    private const float LOGIN_TIMEOUT_SECONDS = 75f;
    private const float LOGIN_TEARDOWN_TIMEOUT_SECONDS = 10f;
    private const string SYNTHETIC_ACCOUNT = "sprint1-real-login";
    private const string SYNTHETIC_PASSWORD = "sprint1-synthetic-password";
    private static int additionalAssembliesProviderCalls;
    private ETCancellationToken loginCancellation;
    private RealServerLoginTestHelper.LoginAttempt loginAttempt;
    private bool loginTaskCompleted;

    /// <summary>Subscribes the isolated login-success probe before production boot.</summary>
    [SetUp]
    public void SetUp()
    {
        CodeLoader.AdditionalAssembliesProvider -= ProvideProbeAssembly;
        RealServerLoginProbe.Reset();
        additionalAssembliesProviderCalls = 0;
        CodeLoader.AdditionalAssembliesProvider += ProvideProbeAssembly;
    }

    /// <summary>Cancels login, releases test-owned resources, and clears probe state.</summary>
    [UnityTearDown]
    public IEnumerator TearDown()
    {
        Exception waitFailure = null;
        Exception cleanupFailure = null;
        try
        {
            try
            {
                loginCancellation?.Cancel();
            }
            catch (Exception exception)
            {
                waitFailure = exception;
            }

            bool shouldWaitForLogin = false;
            if (waitFailure == null)
            {
                try
                {
                    shouldWaitForLogin = loginAttempt?.Task != null && !loginTaskCompleted &&
                                         !loginAttempt.Task.IsCompleted;
                }
                catch (Exception exception)
                {
                    waitFailure = exception;
                }
            }

            if (shouldWaitForLogin)
            {
                IEnumerator waitForLogin = null;
                try
                {
                    waitForLogin = RealServerLoginTestHelper.pumpUntil(
                        () => loginAttempt.Task.IsCompleted,
                        Time.realtimeSinceStartup + LOGIN_TEARDOWN_TIMEOUT_SECONDS,
                        "The login operation did not stop after cancellation.");
                }
                catch (Exception exception)
                {
                    waitFailure = exception;
                }

                while (waitFailure == null)
                {
                    bool hasNext;
                    object current = null;
                    try
                    {
                        hasNext = waitForLogin.MoveNext();
                        if (hasNext)
                        {
                            current = waitForLogin.Current;
                        }
                    }
                    catch (Exception exception)
                    {
                        waitFailure = exception;
                        break;
                    }

                    if (!hasNext)
                    {
                        break;
                    }
                    yield return current;
                }
            }
        }
        finally
        {
            try
            {
                RealServerLoginTestHelper.cleanupTestWorld();
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
            }

            try
            {
                loginCancellation = null;
                loginAttempt = null;
                loginTaskCompleted = false;
                CodeLoader.AdditionalAssembliesProvider -= ProvideProbeAssembly;
                additionalAssembliesProviderCalls = 0;
                RealServerLoginProbe.Reset();
            }
            catch (Exception exception)
            {
                cleanupFailure = combineFailures(cleanupFailure, exception);
            }
        }

        if (waitFailure != null && cleanupFailure != null)
        {
            throw new AggregateException(
                "Login teardown and test cleanup both failed.", waitFailure, cleanupFailure);
        }
        if (cleanupFailure != null)
        {
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
        if (waitFailure != null)
        {
            ExceptionDispatchInfo.Capture(waitFailure).Throw();
        }
    }

    /// <summary>Verifies real login state and login-success event observation.</summary>
    [UnityTest]
    public IEnumerator RealLoginSucceeds()
    {
        yield return RealServerLoginTestHelper.loadProductionInit();

        loginCancellation = new ETCancellationToken();
        var attempt = new RealServerLoginTestHelper.LoginAttempt(loginCancellation, LoginToServer);
        loginAttempt = attempt;
        yield return RealServerLoginTestHelper.waitAndStartLogin(
            RealServerLoginTestHelper.getMainRoot, CLIENT_READY_TIMEOUT_SECONDS, attempt);
        LogicScene clientScene = attempt.Client;
        ETTask login = attempt.Task;
        float loginDeadline = Time.realtimeSinceStartup + LOGIN_TIMEOUT_SECONDS;
        yield return RealServerLoginTestHelper.pumpUntil(() => login.IsCompleted, loginDeadline,
            "The real Server login did not complete within the bounded deadline.");
        login.GetResult();
        loginTaskCompleted = true;
        yield return RealServerLoginTestHelper.pumpUntil(() => RealServerLoginProbe.LoginSuccessCount != 0,
            loginDeadline, "The login-success event did not arrive within the bounded deadline.");
        ClientSessionComponent sessionComponent = clientScene.GetComponent<ClientSessionComponent>();
        Assert.That(sessionComponent, Is.Not.Null);
        Session session = (Session)sessionComponent.Session;
        Assert.That(session, Is.Not.Null);
        Assert.That(session.IsDisposed, Is.False);
        RealServerLoginTestHelper.captureClientResources(session);
        Assert.That(clientScene.Children.Values.OfType<Player>().Any(player => !player.IsDisposed), Is.True);
        Assert.That(RealServerLoginProbe.Matches(clientScene.InstanceId), Is.True,
            "Expected exactly one login-success event on the same Client scene.");
        Assert.That(additionalAssembliesProviderCalls, Is.EqualTo(1));
    }

    /// <summary>Verifies the clean-world guard leaves a pre-existing World untouched.</summary>
    [Test]
    public void ExistingWorldIsPreserved()
    {
        RealServerLoginTestHelper.assertCleanWorld();
        World existingWorld = World.Instance;
        Exception assertionFailure = null;
        try
        {
            Assert.Throws<AssertionException>(RealServerLoginTestHelper.assertCleanWorld);
            RealServerLoginTestHelper.assertWorldInstance(existingWorld);
        }
        catch (Exception exception)
        {
            assertionFailure = exception;
        }

        Exception cleanupFailure = null;
        try
        {
            existingWorld.Dispose();
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        if (assertionFailure != null && cleanupFailure != null)
        {
            throw new AggregateException(
                "World preservation assertions and test-owned World cleanup both failed.",
                assertionFailure, cleanupFailure);
        }
        if (cleanupFailure != null)
        {
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
        if (assertionFailure != null)
        {
            ExceptionDispatchInfo.Capture(assertionFailure).Throw();
        }
    }

    private static IEnumerable<Assembly> ProvideProbeAssembly()
    {
        ++additionalAssembliesProviderCalls;
        return new[] { typeof(RealServerLoginProbe).Assembly };
    }

    private static ETTask LoginToServer(LogicScene clientScene, ETCancellationToken cancellation)
    {
        return LoginHelper.Login(clientScene, SYNTHETIC_ACCOUNT, SYNTHETIC_PASSWORD, cancellation);
    }

    private static Exception combineFailures(Exception first, Exception second)
    {
        return first == null
            ? second
            : new AggregateException("Multiple test cleanup operations failed.", first, second);
    }
}
#endif
