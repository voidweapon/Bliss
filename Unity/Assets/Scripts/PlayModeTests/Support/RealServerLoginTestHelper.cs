#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Bliss;
using Bliss.Core;
using Bliss.Core.Network;
using Bliss.SimpleUI;
using Bliss.Timer;
using Bliss.ViewModel;
using ET;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class RealServerLoginTestHelper
{
    private const float SCENE_LOAD_TIMEOUT_SECONDS = 30f;
    private const int MAIN_ROOT_ID = 0;
    private const int CLIENT_SCENE_ID = 1;

    internal static IEnumerator pumpUntil(Func<bool> condition, float deadline, string failureMessage)
    {
        while (Time.realtimeSinceStartup < deadline)
        {
            if (condition())
            {
                yield break;
            }
            yield return null;
        }
        Assert.Fail(failureMessage);
    }

    internal static IEnumerator loadProductionInit()
    {
        AsyncOperation load = SceneManager.LoadSceneAsync("Init", LoadSceneMode.Single);
        Assert.That(load, Is.Not.Null);
        yield return pumpUntil(() => load.isDone, Time.realtimeSinceStartup + SCENE_LOAD_TIMEOUT_SECONDS,
            "Production Init scene did not load before the deadline.");
        Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo("Assets/Scenes/Init.unity"));
        Assert.That(UnityEngine.Object.FindObjectsByType<Init>(FindObjectsSortMode.None).Length, Is.EqualTo(1));
    }

    internal static void assertCleanWorld()
    {
        FieldInfo worldField = typeof(World).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(worldField, Is.Not.Null, "World.instance field not found; update the clean-World check.");
        Assert.That(worldField.GetValue(null), Is.Null, "A World already exists.");
        Assert.That(UnityEngine.Object.FindObjectsByType<Init>(FindObjectsSortMode.None), Is.Empty);
    }

    internal static Root getMainRoot()
    {
        return RootManager.Instance?.Get(MAIN_ROOT_ID);
    }

    internal static bool isClientReady(LogicScene clientScene)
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
        UILoginComponent loginUi = ui.GetComponent<UILoginComponent>();
        return loginUi != null && !loginUi.IsDisposed;
    }

    internal sealed class ClientSceneBarrier
    {
        private readonly Func<Root> findRoot;
        internal Root MainRoot { get; private set; }
        internal LogicScene Client { get; private set; }

        internal ClientSceneBarrier(Func<Root> findRoot)
        {
            this.findRoot = findRoot;
        }

        internal bool isReady()
        {
            MainRoot = findRoot();
            Client = MainRoot?.Scene?.Children.Values.OfType<LogicScene>()
                .FirstOrDefault(scene => scene.Id == CLIENT_SCENE_ID && scene.SceneType == ELogicSceneType.Client);
            return MainRoot != null && !MainRoot.IsDisposed && isClientReady(Client);
        }
    }

    internal sealed class LoginAttempt
    {
        private readonly ETCancellationToken cancellation;
        private readonly Func<LogicScene, ETCancellationToken, ETTask> login;
        internal LogicScene Client { get; private set; }
        internal ETTask Task { get; private set; }

        internal LoginAttempt(ETCancellationToken cancellation, Func<LogicScene, ETCancellationToken, ETTask> login)
        {
            this.cancellation = cancellation;
            this.login = login;
        }

        internal void start(Root root, LogicScene client)
        {
            Assert.That(RealServerLoginProbe.LoginSuccessCount, Is.Zero);
            Debug.Log($"Real login barrier ready: Main Root {root.Id}, Client {client.Id}, instance {client.InstanceId}.");
            Task = startLogin(root, client, cancellation, login);
            Client = client;
        }
    }

    internal static IEnumerator waitAndStartLogin(Func<Root> findRoot, float timeout, LoginAttempt attempt)
    {
        var barrier = new ClientSceneBarrier(findRoot);
        IEnumerator wait = pumpUntil(barrier.isReady, Time.realtimeSinceStartup + timeout,
            "The production Main/Client scene barrier did not become ready.");
        while (wait.MoveNext())
        {
            yield return wait.Current;
        }
        attempt.start(barrier.MainRoot, barrier.Client);
    }

    internal static ETTask startLogin(Root mainRoot, LogicScene clientScene, ETCancellationToken cancellation,
        Func<LogicScene, ETCancellationToken, ETTask> login)
    {
        if (mainRoot == null || mainRoot.IsDisposed || mainRoot.Scene == null || mainRoot.Scene.IsDisposed
            || mainRoot.Scene.Id != MAIN_ROOT_ID || mainRoot.Scene.SceneType != ELogicSceneType.Main
            || RootManager.Instance?.Get(MAIN_ROOT_ID) != mainRoot || clientScene == null
            || clientScene.Parent != mainRoot.Scene || clientScene.Root != mainRoot
            || clientScene.Id != CLIENT_SCENE_ID || clientScene.SceneType != ELogicSceneType.Client || !isClientReady(clientScene))
        {
            throw new InvalidOperationException("The production Client scene is no longer ready for login.");
        }
        Debug.Log($"Real login starting on Client instance {clientScene.InstanceId}.");
        return login(clientScene, cancellation);
    }
}
#endif
