using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Bliss;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>Exercises the client login protocol against local fake endpoints.</summary>
public class ProtocolLoginTests
{
    /// <summary>Releases owned resources even if the test coroutine is stopped.</summary>
    [TearDown]
    public void TearDown()
    {
        ProtocolLoginFixture.DisposeActiveRun();
    }

    /// <summary>A successful Realm and Gate handshake establishes the client session.</summary>
    [UnityTest]
    public IEnumerator LoginSucceedsThroughRealmAndGate()
    {
        yield return ProtocolLoginFixture.RunSuccessfulLogin();
    }

    /// <summary>A Realm that is initially unready can become ready during login.</summary>
    [UnityTest]
    public IEnumerator RealmNotReadyRetriesLogin()
    {
        yield return ProtocolLoginFixture.RunRealmNotReadyLogin();
    }

    /// <summary>A Gate that is initially unready requires a new Realm token.</summary>
    [UnityTest]
    public IEnumerator GateNotReadyRetriesFromRealm()
    {
        yield return ProtocolLoginFixture.RunGateNotReadyLogin();
    }

    /// <summary>An unanswered Realm RPC is bounded by the overall login deadline.</summary>
    [UnityTest]
    public IEnumerator UnansweredRealmTimesOut()
    {
        yield return ProtocolLoginFixture.RunUnansweredRealmLogin();
    }

    /// <summary>Canceling an unanswered Realm RPC stops login and releases its session.</summary>
    [UnityTest]
    public IEnumerator CancelingRealmStopsLogin()
    {
        yield return ProtocolLoginFixture.RunCanceledRealmLogin();
    }

    /// <summary>Repeated unready responses use bounded exponential backoff.</summary>
    [UnityTest]
    public IEnumerator RealmRetriesBackOff()
    {
        yield return ProtocolLoginFixture.RunBackoffLogin();
    }

    /// <summary>Closing the login UI cancels its pending network operation.</summary>
    [UnityTest]
    public IEnumerator ClosingLoginUiCancelsPendingLogin()
    {
        yield return ProtocolLoginFixture.RunUiCanceledLogin();
    }

    /// <summary>A non-retryable Realm error ends login without contacting Gate.</summary>
    [UnityTest]
    public IEnumerator RealmRejectionDoesNotRetry()
    {
        yield return ProtocolLoginFixture.RunRejectedRealmLogin();
    }

    /// <summary>Canceling during backoff prevents another Realm attempt.</summary>
    [UnityTest]
    public IEnumerator CancelingBackoffStopsLogin()
    {
        yield return ProtocolLoginFixture.RunCanceledBackoffLogin();
    }

    /// <summary>Canceling an unanswered Gate RPC releases both temporary sessions.</summary>
    [UnityTest]
    public IEnumerator CancelingGateStopsLogin()
    {
        yield return ProtocolLoginFixture.RunCanceledGateLogin();
    }

    /// <summary>A never-ready Realm exhausts the same overall deadline across retries.</summary>
    [UnityTest]
    public IEnumerator RepeatedUnreadyResponsesTimeOut()
    {
        yield return ProtocolLoginFixture.RunUnreadyTimeoutLogin();
    }

    /// <summary>An unanswered Gate RPC is bounded by the overall login deadline.</summary>
    [UnityTest]
    public IEnumerator UnansweredGateTimesOut()
    {
        yield return ProtocolLoginFixture.RunUnansweredGateLogin();
    }

    /// <summary>Closing the login UI also cancels a pending retry delay.</summary>
    [UnityTest]
    public IEnumerator ClosingLoginUiCancelsBackoff()
    {
        yield return ProtocolLoginFixture.RunUiCanceledBackoffLogin();
    }

    /// <summary>A previously canceled operation does not open a session.</summary>
    [UnityTest]
    public IEnumerator AlreadyCanceledLoginDoesNotConnect()
    {
        yield return ProtocolLoginFixture.RunAlreadyCanceledLogin();
    }

    /// <summary>A dropped Realm connection fails immediately instead of waiting for the login deadline.</summary>
    [UnityTest]
    public IEnumerator DisconnectedRealmFailsWithoutRetry()
    {
        yield return ProtocolLoginFixture.RunDisconnectedRealmLogin();
    }

    /// <summary>A server clock adjustment does not prematurely expire the login budget.</summary>
    [UnityTest]
    public IEnumerator ClockJumpDoesNotExpireLogin()
    {
        yield return ProtocolLoginFixture.RunClockJumpLogin();
    }

    /// <summary>A server clock adjustment does not skip the retry delay.</summary>
    [UnityTest]
    public IEnumerator ClockJumpDoesNotSkipBackoff()
    {
        yield return ProtocolLoginFixture.RunClockJumpBackoffLogin();
    }

    /// <summary>A second login on the same client is rejected before opening another session.</summary>
    [UnityTest]
    public IEnumerator ConcurrentLoginIsRejected()
    {
        yield return ProtocolLoginFixture.RunConcurrentLogin();
    }

    /// <summary>A canceled login releases the client to start a new login.</summary>
    [UnityTest]
    public IEnumerator CanceledLoginAllowsAnotherLogin()
    {
        yield return ProtocolLoginFixture.RunLoginAfterCancellation();
    }

    /// <summary>Destroying the client scene cancels a login waiting to retry even without a caller token.</summary>
    [UnityTest]
    public IEnumerator DestroyingSceneCancelsBackoff()
    {
        yield return ProtocolLoginFixture.RunSceneDestroyedDuringBackoff();
    }

    /// <summary>Destroying the client scene cancels an unanswered Realm RPC without a caller token.</summary>
    [UnityTest]
    public IEnumerator DestroyingSceneCancelsRealm()
    {
        yield return ProtocolLoginFixture.RunSceneDestroyedDuringRealm();
    }

    /// <summary>Destroying the client scene cancels an unanswered Gate RPC without a caller token.</summary>
    [UnityTest]
    public IEnumerator DestroyingSceneCancelsGate()
    {
        yield return ProtocolLoginFixture.RunSceneDestroyedDuringGate();
    }

    /// <summary>Scene cancellation is not attributed to an uncanceled caller token.</summary>
    [UnityTest]
    public IEnumerator DestroyingSceneIdentifiesItsOwnCancellation()
    {
        yield return ProtocolLoginFixture.RunSceneDestroyedWithCallerToken();
    }

    /// <summary>Removing the network during backoff fails without opening another connection.</summary>
    [UnityTest]
    public IEnumerator DestroyingNetworkDuringBackoffFailsCleanly()
    {
        yield return ProtocolLoginFixture.RunNetworkDestroyedDuringBackoff();
    }

    /// <summary>A disconnect at the deadline is reported as a timeout with the original error preserved.</summary>
    [UnityTest]
    public IEnumerator DisconnectAtDeadlineReportsTimeout()
    {
        yield return ProtocolLoginFixture.RunDisconnectAtDeadline();
    }

    /// <summary>Network teardown tolerates a login continuation removing another pending session.</summary>
    [UnityTest]
    public IEnumerator NetworkTeardownHandlesReentrantLoginCleanup()
    {
        yield return ProtocolLoginFixture.RunReentrantNetworkTeardown();
    }

    /// <summary>A failing login continuation does not prevent other pending sessions from closing.</summary>
    [UnityTest]
    public IEnumerator NetworkTeardownContinuesAfterCallbackFailure()
    {
        yield return ProtocolLoginFixture.RunNetworkTeardownWithFailingCallback();
    }

    /// <summary>A rejected Gate login does not establish a logged-in client.</summary>
    [UnityTest]
    public IEnumerator GateRejectionDoesNotLogIn()
    {
        yield return ProtocolLoginFixture.RunRejectedLogin();
    }

    /// <summary>A one-way rejection is recorded without replaying the rejected operation.</summary>
    [UnityTest]
    public IEnumerator OneWayRejectionIsRecordedWithoutReplay()
    {
        yield return ProtocolLoginFixture.RunOneWayRejection();
    }

    /// <summary>Canceling while waiting for the Map scene transition remains cancellation.</summary>
    [UnityTest]
    public IEnumerator CancelingMapSceneWaitIsCancellation()
    {
        yield return ProtocolLoginFixture.runCancelMapSceneWait();
    }

    /// <summary>Canceling a pending Map Enter RPC stops retries and retains the Gate Session.</summary>
    [UnityTest]
    public IEnumerator CancelingMapRpcIsCancellation()
    {
        yield return ProtocolLoginFixture.runCancelMapRpc();
    }

    /// <summary>An unanswered Map Enter RPC exhausts the independent Map budget as timeout.</summary>
    [UnityTest]
    public IEnumerator UnansweredMapRpcTimesOut()
    {
        yield return ProtocolLoginFixture.runTimeoutMapRpc();
    }

    /// <summary>Canceling Map retry backoff stops further Enter Map requests.</summary>
    [UnityTest]
    public IEnumerator CancelingMapBackoffIsCancellation()
    {
        yield return ProtocolLoginFixture.runCancelMapBackoff();
    }

    /// <summary>Repeated Map RootNotReady responses exhaust the Map budget as timeout.</summary>
    [UnityTest]
    public IEnumerator RepeatedMapRootNotReadyTimesOut()
    {
        yield return ProtocolLoginFixture.runTimeoutMapBackoff();
    }

    /// <summary>The Map scene-transition wait uses timeout instead of cancellation at its budget.</summary>
    [UnityTest]
    public IEnumerator MapSceneWaitTimesOut()
    {
        yield return ProtocolLoginFixture.runTimeoutMapSceneWait();
    }

    /// <summary>An unanswered retried Map Enter RPC exhausts the Map budget as timeout.</summary>
    [UnityTest]
    public IEnumerator UnansweredRetryMapRpcTimesOut()
    {
        yield return ProtocolLoginFixture.runTimeoutRetryMapRpc();
    }

    /// <summary>Canceling an unanswered retry Map RPC remains cancellation.</summary>
    [UnityTest]
    public IEnumerator CancelingRetryMapRpcIsCancellation()
    {
        yield return ProtocolLoginFixture.runCancelRetryMapRpc();
    }

    /// <summary>A canceled Map Enter can start again on the established Gate Session.</summary>
    [UnityTest]
    public IEnumerator MapEnterAfterCancellationUsesExistingSession()
    {
        yield return ProtocolLoginFixture.runMapAfterCancellation();
    }

    /// <summary>A timed-out Map Enter can start again on the established Gate Session.</summary>
    [UnityTest]
    public IEnumerator MapEnterAfterTimeoutUsesExistingSession()
    {
        yield return ProtocolLoginFixture.runMapAfterTimeout();
    }

    /// <summary>An existing World is never taken over or disposed by the fixture.</summary>
    [Test]
    public void ExistingWorldIsPreserved()
    {
        FieldInfo field = typeof(World).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        Assert.That(field.GetValue(null), Is.Null, "The test requires an initially unowned World.");
        World existing = World.Instance;
        try
        {
            IEnumerator run = ProtocolLoginFixture.RunSuccessfulLogin();
            Assert.Throws<InvalidOperationException>(() => run.MoveNext());
            Assert.That(field.GetValue(null), Is.SameAs(existing));
        }
        finally
        {
            existing.Dispose();
        }
    }

    /// <summary>An occupied Realm port fails without disturbing its owner.</summary>
    [Test]
    public void OccupiedRealmPortFailsWithoutClosingOwner()
    {
        using Socket owner = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        owner.Bind(new IPEndPoint(IPAddress.Loopback, ProtocolLoginFixture.REALM_PORT));
        IEnumerator run = ProtocolLoginFixture.RunSuccessfulLogin();
        Assert.Throws<SocketException>(() => run.MoveNext());
        Assert.That(owner.IsBound, Is.True);
    }

    /// <summary>Releasing a suspended test also stops its World and fake endpoints.</summary>
    [Test]
    public void SuspendedRunCanBeCleanedUp()
    {
        VerifySuspendedRunCleanup(false);
    }

    /// <summary>Leaving PlayMode also releases a suspended test's resources.</summary>
    [Test]
    public void DestroyingCleanupObjectReleasesSuspendedRun()
    {
        VerifySuspendedRunCleanup(true);
    }

    private static void VerifySuspendedRunCleanup(bool destroyCleanupObject)
    {
        FieldInfo field = typeof(World).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        Assert.That(field.GetValue(null), Is.Null);
        IEnumerator run = ProtocolLoginFixture.RunSuccessfulLogin();
        try
        {
            Assert.That(run.MoveNext(), Is.True);
            Assert.That(field.GetValue(null), Is.Not.Null);
            if (destroyCleanupObject)
            {
                ProtocolLoginFixture.ProtocolFixtureCleanup cleanup =
                    UnityEngine.Object.FindFirstObjectByType<ProtocolLoginFixture.ProtocolFixtureCleanup>();
                Assert.That(cleanup, Is.Not.Null);
                UnityEngine.Object.DestroyImmediate(cleanup.gameObject);
            }
            else
            {
                ProtocolLoginFixture.DisposeActiveRun();
            }
            Assert.That(field.GetValue(null), Is.Null);
            using Socket probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Bind(new IPEndPoint(IPAddress.Loopback, ProtocolLoginFixture.REALM_PORT));
        }
        finally
        {
            (run as IDisposable)?.Dispose();
        }
    }
}
