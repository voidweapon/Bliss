#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    private const string SYNTHETIC_ACCOUNT = "sprint1-real-login";
    private const string SYNTHETIC_PASSWORD = "sprint1-synthetic-password";
    private static int additionalAssembliesProviderCalls;
    private ETCancellationToken loginCancellation;

    /// <summary>Subscribes the isolated login-success probe before production boot.</summary>
    [SetUp]
    public void SetUp()
    {
        CodeLoader.AdditionalAssembliesProvider -= ProvideProbeAssembly;
        RealServerLoginProbe.Reset();
        additionalAssembliesProviderCalls = 0;
        CodeLoader.AdditionalAssembliesProvider += ProvideProbeAssembly;
    }

    /// <summary>Unsubscribes the probe and clears its state after the test.</summary>
    [TearDown]
    public void TearDown()
    {
        loginCancellation?.Cancel();
        loginCancellation = null;
        CodeLoader.AdditionalAssembliesProvider -= ProvideProbeAssembly;
        additionalAssembliesProviderCalls = 0;
        RealServerLoginProbe.Reset();
    }

    /// <summary>Verifies real login state and login-success event observation.</summary>
    [UnityTest]
    public IEnumerator RealLoginSucceeds()
    {
        RealServerLoginTestHelper.assertCleanWorld();
        yield return RealServerLoginTestHelper.loadProductionInit();

        loginCancellation = new ETCancellationToken();
        var attempt = new RealServerLoginTestHelper.LoginAttempt(loginCancellation, LoginToServer);
        yield return RealServerLoginTestHelper.waitAndStartLogin(
            RealServerLoginTestHelper.getMainRoot, CLIENT_READY_TIMEOUT_SECONDS, attempt);
        LogicScene clientScene = attempt.Client;
        ETTask login = attempt.Task;
        float loginDeadline = Time.realtimeSinceStartup + LOGIN_TIMEOUT_SECONDS;
        yield return RealServerLoginTestHelper.pumpUntil(() => login.IsCompleted, loginDeadline,
            "The real Server login did not complete within the bounded deadline.");
        login.GetResult();
        yield return RealServerLoginTestHelper.pumpUntil(() => RealServerLoginProbe.LoginSuccessCount != 0,
            loginDeadline, "The login-success event did not arrive within the bounded deadline.");
        ClientSessionComponent sessionComponent = clientScene.GetComponent<ClientSessionComponent>();
        Assert.That(sessionComponent, Is.Not.Null);
        Session session = (Session)sessionComponent.Session;
        Assert.That(session, Is.Not.Null);
        Assert.That(session.IsDisposed, Is.False);
        Assert.That(clientScene.Children.Values.OfType<Player>().Any(player => !player.IsDisposed), Is.True);
        Assert.That(RealServerLoginProbe.Matches(clientScene.InstanceId), Is.True,
            "Expected exactly one login-success event on the same Client scene.");
        Assert.That(additionalAssembliesProviderCalls, Is.EqualTo(1));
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
}
#endif
