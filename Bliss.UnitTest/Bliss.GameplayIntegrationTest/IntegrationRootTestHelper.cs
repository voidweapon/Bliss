using Bliss;
using ET;
using NUnit.Framework;

namespace Bliss.GameplayIntegrationTest;

/// <summary>Creates owner-bound manual Roots and completes managed creation through actual World frames.</summary>
internal static class IntegrationRootTestHelper
{
    private const int ROOT_CREATION_TIMEOUT_SECONDS = 3;

    /// <summary>
    /// Creates an Unmanaged MainThread Root owned by the current thread, without registering a scheduler
    /// or running initialization. The caller must manually update and dispose it on that same thread.
    /// </summary>
    internal static Root createManualRoot(int id, int zone, ELogicSceneType sceneType, string name) =>
        Bliss.Tests.RootTestHelper.createManualRoot(id, zone, sceneType, name);

    /// <summary>
    /// Completes an existing RootManager.Create task by pumping full World frames on the World owner.
    /// Does not start creation, alter readiness, or consume failures as successful results.
    /// </summary>
    internal static int completeRootCreation(ETTask<int> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        // A bounded synchronous wait retains the exact task being observed without introducing callback state machinery.
        Assert.That(SpinWait.SpinUntil(() =>
        {
            pumpFrame();
            return create.IsCompleted;
        }, TimeSpan.FromSeconds(ROOT_CREATION_TIMEOUT_SECONDS)), Is.True, "Root creation did not complete before the timeout.");
        return create.GetResult();
    }

    /// <summary>Pumps one complete World frame, including dedicated-owner frame publication.</summary>
    internal static void pumpFrame()
    {
        World.Instance.EarlyUpdate();
        World.Instance.Update();
        World.Instance.LateUpdate();
    }
}
