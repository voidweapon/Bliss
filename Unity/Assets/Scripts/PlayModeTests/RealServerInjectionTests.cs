#if UNITY_EDITOR
using System;
using System.Collections;
using System.Reflection;
using Bliss;
using Bliss.BootProcess;
using Bliss.Core;
using ET;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>Verifies the editor-only real Server assembly injection seam.</summary>
public class RealServerInjectionTests
{
    private const float READY_TIMEOUT_SECONDS = 30f;
    private const float NEGATIVE_TIMEOUT_SECONDS = 0.1f;
    private static int loginCalls;

    /// <summary>Clears pending injection and probe state before a test.</summary>
    [SetUp]
    public void SetUp()
    {
        BootProcesser.ClearTestAssemblies();
        RealServerLoginProbe.Reset();
    }

    /// <summary>Clears pending injection and probe state after a test.</summary>
    [TearDown]
    public void TearDown()
    {
        BootProcesser.ClearTestAssemblies();
        RealServerLoginProbe.Reset();
    }

    /// <summary>Verifies the production UI transition without injecting the probe.</summary>
    [UnityTest]
    public IEnumerator NoInjectionKeepsProductionHandlers()
    {
        yield return VerifyProductionHandlers(false);
    }

    /// <summary>Verifies the production UI transition and probe observation after injection.</summary>
    [UnityTest]
    public IEnumerator InjectionRegistersProbeAndPreservesProductionHandlers()
    {
        yield return VerifyProductionHandlers(true);
    }

    private static IEnumerator VerifyProductionHandlers(bool inject)
    {
        RealServerLoginTestHelper.assertCleanWorld();
        if (inject)
        {
            BootProcesser.SetTestAssemblies(new[] { typeof(RealServerLoginProbe).Assembly });
        }

        yield return RealServerLoginTestHelper.loadProductionInit();
        float deadline = Time.realtimeSinceStartup + READY_TIMEOUT_SECONDS;
        var barrier = new RealServerLoginTestHelper.ClientSceneBarrier(RealServerLoginTestHelper.getMainRoot);
        yield return RealServerLoginTestHelper.pumpUntil(barrier.isReady, deadline,
            "Production Client scene did not become ready.");
        LogicScene client = barrier.Client;
        ETTask published = EventSystem.Instance.PushAsync(client, new Event_LoginSuccess());
        yield return RealServerLoginTestHelper.pumpUntil(() => published.IsCompleted, deadline,
            "Production login-success event timed out.");
        published.GetResult();
        UIComponent ui = client.GetComponent<UIComponent>();
        Assert.That(ui.UIs.ContainsKey(UIType.MapSelect), Is.True);
        Assert.That(ui.UIs.ContainsKey(UIType.Login), Is.False);
        Assert.That(RealServerLoginProbe.LoginSuccessCount, Is.EqualTo(inject ? 1 : 0));
        if (inject)
        {
            Assert.That(RealServerLoginProbe.ClientSceneInstanceId, Is.EqualTo(client.InstanceId));
        }
    }

    /// <summary>Verifies that injected assembly state is consumed once and then cleared.</summary>
    [UnityTest]
    public IEnumerator InjectionIsConsumedOnceAndCleared()
    {
        RealServerLoginTestHelper.assertCleanWorld();
        Assembly probeAssembly = typeof(RealServerLoginProbe).Assembly;
        BootProcesser.SetTestAssemblies(new[] { probeAssembly });
        yield return RealServerLoginTestHelper.loadProductionInit();
        Assert.That(BootProcesser.Instance, Is.Not.Null);
        Assert.That(BootProcesser.ConsumeTestAssemblies(), Is.Empty);
        Assert.That(BootProcesser.ConsumeTestAssemblies(), Is.Empty);
    }

    /// <summary>Verifies invalid probe observations and login readiness failures are rejected.</summary>
    [UnityTest]
    public IEnumerator ObservationRejectsMissingDuplicateOrWrongScene()
    {
        loginCalls = 0;
        var expiredWait = RealServerLoginTestHelper.pumpUntil(() => false, Time.realtimeSinceStartup,
            "Expected timeout.");
        Assert.Throws<AssertionException>(() => expiredWait.MoveNext());
        var timeoutAttempt = new RealServerLoginTestHelper.LoginAttempt(null, CountLogin);
        IEnumerator wait = RealServerLoginTestHelper.waitAndStartLogin(NoRoot, NEGATIVE_TIMEOUT_SECONDS, timeoutAttempt);
        Assert.That(wait.MoveNext(), Is.True);
        float timeoutDeadline = Time.realtimeSinceStartup + NEGATIVE_TIMEOUT_SECONDS;
        yield return RealServerLoginTestHelper.pumpUntil(() => Time.realtimeSinceStartup > timeoutDeadline,
            timeoutDeadline + READY_TIMEOUT_SECONDS, "The negative test clock did not advance.");
        Assert.Throws<AssertionException>(() => wait.MoveNext());
        Assert.That(loginCalls, Is.Zero, "A readiness timeout must not start login.");
        Assert.Throws<InvalidOperationException>(() =>
            RealServerLoginTestHelper.startLogin(null, null, null, CountLogin));
        Assert.That(loginCalls, Is.Zero);
        RealServerLoginProbe.Reset();
        const long sceneId = 123;
        const long otherSceneId = 456;
        Assert.That(RealServerLoginProbe.Matches(sceneId), Is.False);
        RealServerLoginProbe.Record(otherSceneId);
        Assert.That(RealServerLoginProbe.Matches(sceneId), Is.False);
        RealServerLoginProbe.Reset();
        RealServerLoginProbe.Record(sceneId);
        Assert.That(RealServerLoginProbe.Matches(sceneId), Is.True);
        RealServerLoginProbe.Record(sceneId);
        Assert.That(RealServerLoginProbe.Matches(sceneId), Is.False);
        RealServerLoginProbe.Reset();

        RealServerLoginTestHelper.assertCleanWorld();
        yield return RealServerLoginTestHelper.loadProductionInit();
        float deadline = Time.realtimeSinceStartup + READY_TIMEOUT_SECONDS;
        var barrier = new RealServerLoginTestHelper.ClientSceneBarrier(RealServerLoginTestHelper.getMainRoot);
        yield return RealServerLoginTestHelper.pumpUntil(barrier.isReady, deadline,
            "Production Client scene did not become ready.");
        Root root = barrier.MainRoot;
        LogicScene client = barrier.Client;
        RealServerLoginTestHelper.startLogin(root, client, null, CountLogin);
        Assert.That(loginCalls, Is.EqualTo(1));
        loginCalls = 0;
        client.GetComponent<UIComponent>().Remove(UIType.Login);
        Assert.Throws<InvalidOperationException>(() =>
            RealServerLoginTestHelper.startLogin(root, client, null, CountLogin));
        Assert.That(loginCalls, Is.Zero, "A missing Login UI must not start login.");
        client.Dispose();
        Assert.Throws<InvalidOperationException>(() =>
            RealServerLoginTestHelper.startLogin(root, client, null, CountLogin));
        Assert.That(loginCalls, Is.Zero, "A disposed Client scene must not start login.");
    }

    private static async ETTask CountLogin(LogicScene scene, ETCancellationToken cancellation)
    {
        ++loginCalls;
        await ETTask.CompletedTask;
    }

    private static Root NoRoot()
    {
        return null;
    }
}
#endif
