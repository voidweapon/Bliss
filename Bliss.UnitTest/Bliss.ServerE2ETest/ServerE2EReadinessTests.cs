using NUnit.Framework;

namespace Bliss.ServerE2ETest;

/// <summary>Verifies that startup cannot proceed before the owned Server is ready.</summary>
[TestFixture]
[NonParallelizable]
public sealed class ServerE2EReadinessTests
{
    private const int READINESS_TEST_TIMEOUT_MILLISECONDS = 1;

    /// <summary>Returns not-ready when the Server exits before its readiness signal.</summary>
    [Test]
    public async Task EarlyServerExitDoesNotSatisfyReadiness()
    {
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool isReady = await ServerE2ETests.waitForReadiness(
            ready.Task, Task.CompletedTask, TimeSpan.FromMilliseconds(READINESS_TEST_TIMEOUT_MILLISECONDS));

        Assert.That(isReady, Is.False);
    }

    /// <summary>Returns not-ready when the Server does not signal readiness before the deadline.</summary>
    [Test]
    public async Task ReadinessWaitReturnsFalseWhenDeadlineExpires()
    {
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool isReady = await ServerE2ETests.waitForReadiness(
            ready.Task, exited.Task, TimeSpan.FromMilliseconds(READINESS_TEST_TIMEOUT_MILLISECONDS));

        Assert.That(isReady, Is.False);
    }
}
