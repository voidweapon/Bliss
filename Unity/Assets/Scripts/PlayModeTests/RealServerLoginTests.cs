#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using Bliss;
using Bliss.BootProcess;
using Bliss.Core;
using Bliss.Core.Network;
using Bliss.SimpleUI;
using Bliss.Timer;
using Bliss.ViewModel;
using ET;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>Exercises the production Unity boot chain against the real Server.</summary>
public class RealServerLoginTests
{
    private const float CLIENT_READY_TIMEOUT_SECONDS = 30f;
    private const float LOGIN_TIMEOUT_SECONDS = 75f;
    private const string SYNTHETIC_ACCOUNT = "sprint1-real-login";
    private const string SYNTHETIC_PASSWORD = "sprint1-synthetic-password";

    /// <summary>Configures the isolated login-success probe before production boot.</summary>
    [SetUp]
    public void SetUp()
    {
        BootProcesser.ClearTestAssemblies();
        RealServerLoginProbe.Reset();
        BootProcesser.SetTestAssemblies(new[] { typeof(RealServerLoginProbe).Assembly });
    }

    /// <summary>Clears the probe and pending injection state after the test.</summary>
    [TearDown]
    public void TearDown()
    {
        BootProcesser.ClearTestAssemblies();
        RealServerLoginProbe.Reset();
    }

    /// <summary>Verifies real login state and login-success event observation.</summary>
    [UnityTest]
    public IEnumerator RealServerLoginSucceeds()
    {
        AsyncOperation load = SceneManager.LoadSceneAsync("Init", LoadSceneMode.Single);
        Assert.That(load, Is.Not.Null);
        while (!load.isDone)
        {
            yield return null;
        }

        float readyDeadline = Time.realtimeSinceStartup + CLIENT_READY_TIMEOUT_SECONDS;
        LogicScene clientScene = null;
        while (Time.realtimeSinceStartup < readyDeadline)
        {
            Root mainRoot = RootManager.Instance?.Get(0);
            LogicScene mainScene = mainRoot?.Scene;
            clientScene = mainScene?.Children.Values
                .OfType<LogicScene>()
                .FirstOrDefault(scene => scene.Id == 1 || scene.SceneType == ELogicSceneType.Client);
            if (IsClientReady(clientScene))
            {
                break;
            }
            yield return null;
            clientScene = null;
        }

        Assert.That(clientScene, Is.Not.Null, "The production Main/Client scene barrier did not become ready.");
        Assert.That(clientScene.IsDisposed, Is.False);
        Assert.That(clientScene.GetComponent<NetworkComponent>(), Is.Not.Null);
        Assert.That(clientScene.GetComponent<ObjectWait>(), Is.Not.Null);
        Assert.That(clientScene.GetComponent<TimerComponent>(), Is.Not.Null);
        Assert.That(clientScene.GetComponent<CoroutineLockComponent>(), Is.Not.Null);
        UIComponent uiComponent = clientScene.GetComponent<UIComponent>();
        Assert.That(uiComponent, Is.Not.Null);
        Assert.That(uiComponent.UIs.ContainsKey(UIType.Login), Is.True);
        Assert.That(uiComponent.UIs[UIType.Login], Is.Not.Null);
        Assert.That(clientScene.GetComponent<UILoginComponent>(), Is.Not.Null);

        ETCancellationToken loginCancellation = new ETCancellationToken();
        ETTask login = LoginHelper.Login(clientScene, SYNTHETIC_ACCOUNT, SYNTHETIC_PASSWORD, loginCancellation);
        float loginDeadline = Time.realtimeSinceStartup + LOGIN_TIMEOUT_SECONDS;
        while (!login.IsCompleted && Time.realtimeSinceStartup < loginDeadline)
        {
            yield return null;
        }

        Assert.That(login.IsCompleted, Is.True, "The real Server login did not complete within the bounded deadline.");
        login.GetResult();
        ClientSessionComponent sessionComponent = clientScene.GetComponent<ClientSessionComponent>();
        Assert.That(sessionComponent, Is.Not.Null);
        Assert.That((Session)sessionComponent.Session, Is.Not.Null);
        Assert.That(clientScene.Children.Values.OfType<Player>(), Is.Not.Empty);
        Assert.That(RealServerLoginProbe.LoginSuccessCount, Is.EqualTo(1));
        Assert.That(RealServerLoginProbe.ClientSceneInstanceId, Is.EqualTo(clientScene.InstanceId));
    }

    private static bool IsClientReady(LogicScene clientScene)
    {
        if (clientScene == null || clientScene.IsDisposed)
        {
            return false;
        }
        if (clientScene.GetComponent<NetworkComponent>() == null
            || clientScene.GetComponent<ObjectWait>() == null
            || clientScene.GetComponent<TimerComponent>() == null
            || clientScene.GetComponent<CoroutineLockComponent>() == null)
        {
            return false;
        }
        UIComponent uiComponent = clientScene.GetComponent<UIComponent>();
        if (uiComponent == null || !uiComponent.UIs.TryGetValue(UIType.Login, out UI ui)
            || ui == null || ui.IsDisposed)
        {
            return false;
        }
        return clientScene.GetComponent<UILoginComponent>() != null;
    }
}
#endif
