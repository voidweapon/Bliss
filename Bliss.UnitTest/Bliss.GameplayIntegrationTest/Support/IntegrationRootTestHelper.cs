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

    /// <summary>Attempts to reassign a Root schedule through the private production seam for a negative test.</summary>
    internal static void assignRootScheduling(Root root, ERootSchedulingMode schedulingMode, int ownerThreadId)
    {
        (typeof(Root).GetMethod("AssignScheduling", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.AssignScheduling was not found."))
            .Invoke(root, new object[] { schedulingMode, ownerThreadId });
    }

    /// <summary>Attempts to reassign a Root owner context through the private production seam for a negative test.</summary>
    internal static void assignRootOwnerContext(Root root, object? context)
    {
        (typeof(Root).GetMethod("AssignOwnerContext", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.AssignOwnerContext was not found."))
            .Invoke(root, new object?[] { context });
    }

    /// <summary>Reads the generated Root id counter for an invalid-input regression.</summary>
    internal static int getGeneratedRootIdCounter(RootManager rootManager)
    {
        FieldInfo field = typeof(RootManager).GetField("idGenerator", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager.idGenerator was not found.");
        return (int)field.GetValue(rootManager)!;
    }

    /// <summary>Reads the lifecycle request id counter so a test can inject results with known ids.</summary>
    internal static long getLifecycleRequestIdCounter(RootManager rootManager)
    {
        FieldInfo field = typeof(RootManager).GetField("_nextLifecycleRequestId", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager._nextLifecycleRequestId was not found.");
        return (long)field.GetValue(rootManager)!;
    }

    /// <summary>Whether the given Root's private child map contains the specified Root id.</summary>
    internal static bool hasChildRoot(Root root, int childRootId)
    {
        FieldInfo field = typeof(Root).GetField("_children", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root._children was not found.");
        System.Collections.IDictionary children = (System.Collections.IDictionary)field.GetValue(root)!;
        return children.Contains(childRootId);
    }

    /// <summary>Injects a lifecycle result envelope into the manager mailbox for duplicate/unknown-id coverage.</summary>
    internal static void postLifecycleResult(RootManager rootManager, long requestId)
    {
        Type messageType = typeof(RootManager).Assembly.GetType("Bliss.RootLifecycleResultMessage", throwOnError: true)!;
        object message = Activator.CreateInstance(messageType, new object?[] { requestId, 0, null })!;
        FieldInfo mailboxField = typeof(RootManager).GetField("_managerMailbox", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager._managerMailbox was not found.");
        object mailbox = mailboxField.GetValue(rootManager)!;
        MethodInfo tryPost = mailbox.GetType().GetMethod("TryPost", BindingFlags.Instance | BindingFlags.Public)
            ?? throw new InvalidOperationException("RootOwnerMailbox.TryPost was not found.");
        tryPost.Invoke(mailbox, new object?[] { message });
    }

    /// <summary>Reads the manager mailbox inbox count so a test can wait for a queued envelope without pumping.</summary>
    internal static int getManagerMailboxInboxCount(RootManager rootManager)
    {
        object mailbox = (typeof(RootManager).GetField("_managerMailbox",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager._managerMailbox was not found.")).GetValue(rootManager)!;
        object inbox = (mailbox.GetType().GetField("_inbox", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootOwnerMailbox._inbox was not found.")).GetValue(mailbox)!;
        return (int)(inbox.GetType().GetProperty("Count")
            ?? throw new InvalidOperationException("RootOwnerMailbox._inbox.Count was not found.")).GetValue(inbox)!;
    }

    /// <summary>Closes the message manager's stopping boundary for a shutdown disposition test.</summary>
    internal static void stopAcceptingMessages(ProcessMessageManager manager)
    {
        (typeof(ProcessMessageManager).GetMethod("StopAcceptingMessages",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("ProcessMessageManager.StopAcceptingMessages was not found."))
            .Invoke(manager, null);
    }

    /// <summary>Drains one accepted message through the private shutdown disposition seam.</summary>
    internal static void discardUndeliveredForStopping(ProcessMessageManager manager, RootAddress target,
        ProcessMessageInfo message, string reason)
    {
        (typeof(ProcessMessageManager).GetMethod("discardUndeliveredForStopping",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("ProcessMessageManager.discardUndeliveredForStopping was not found."))
            .Invoke(manager, new object[] { target, message, reason });
    }

    /// <summary>Moves a test Root to its failed initialization state through the private production seam.</summary>
    internal static void failRootInitialization(Root root)
    {
        (typeof(Root).GetMethod("FailInitialization", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.FailInitialization was not found."))
            .Invoke(root, null);
    }

    /// <summary>Removes a test Root's child collection so the owner cleanup throw path can be exercised.</summary>
    internal static void breakRootChildrenForTest(Root root)
    {
        (typeof(Root).GetField("_children", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root._children was not found."))
            .SetValue(root, null);
    }

    /// <summary>Gets a Root's owner synchronization context for a scheduler-dispatch test.</summary>
    internal static SynchronizationContext getRootOwnerContext(Root root)
    {
        PropertyInfo property = typeof(Root).GetProperty("RootContext",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Root.RootContext was not found.");
        return (SynchronizationContext)(property.GetValue(root)
            ?? throw new InvalidOperationException("Root.RootContext was null."));
    }

    /// <summary>Gets the manager-owner synchronization context used by a direct lifecycle pump test.</summary>
    internal static SynchronizationContext getManagerSynchronizationContext(RootManager manager)
    {
        FieldInfo field = typeof(RootManager).GetField("_synchronizationContext",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager._synchronizationContext was not found.");
        return (SynchronizationContext)(field.GetValue(manager)
            ?? throw new InvalidOperationException("RootManager._synchronizationContext was null."));
    }

    /// <summary>Reads the in-flight RequestRemove claim count for the claim-lifecycle regression.</summary>
    internal static int getActiveRemovalClaimCount(RootManager rootManager)
    {
        object map = (typeof(RootManager).GetField("_activeRemovalClaims",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("RootManager._activeRemovalClaims was not found.")).GetValue(rootManager)!;
        return (int)(map.GetType().GetProperty("Count")
            ?? throw new InvalidOperationException("_activeRemovalClaims.Count was not found.")).GetValue(map)!;
    }

    /// <summary>Installs or clears the test gate that runs on a Dedicated owner thread before its first mailbox pump.</summary>
    internal static void setDedicatedOwnerStartHook(Action? hook)
    {
        Type workerType = typeof(RootManager).Assembly.GetType("Bliss.DedicatedRootWorker", throwOnError: true)!;
        FieldInfo field = workerType.GetField("_ownerThreadStartHook", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("DedicatedRootWorker._ownerThreadStartHook was not found.");
        field.SetValue(null, hook);
    }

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

    /// <summary>
    /// Pumps complete World frames until the condition holds, failing the assertion after the timeout.
    /// Callers must not observe state between the frame phases; use an explicit loop when they do.
    /// </summary>
    internal static void pumpUntil(Func<bool> condition, int timeoutSeconds, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        Assert.That(SpinWait.SpinUntil(() =>
        {
            pumpFrame();
            return condition();
        }, TimeSpan.FromSeconds(timeoutSeconds)), Is.True,
            description ?? $"The pumped frame condition was not met within {timeoutSeconds} seconds.");
    }
}
