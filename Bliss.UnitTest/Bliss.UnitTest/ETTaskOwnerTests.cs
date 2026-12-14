#if BLISS_ETTASK_OWNER_DIAGNOSTICS
using System;
using System.Threading;
using ET;
using NUnit.Framework;

namespace Bliss.UnitTest;

public class ETTaskOwnerTests
{
    private const int WORKER_JOIN_TIMEOUT_SECONDS = 5;

    private sealed class PoolMarker
    {
    }

    [Test]
    public void CompletingTaskFromAnotherThreadIsRejected()
    {
        ETTask task = ETTask.Create();
        Exception? failure = null;
        Thread worker = new Thread(() =>
        {
            try
            {
                task.SetResult();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });

        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(WORKER_JOIN_TIMEOUT_SECONDS)), Is.True);
        Assert.That(failure, Is.TypeOf<InvalidOperationException>());
        Assert.That(task.IsCompleted, Is.False);
        task.SetResult();
        task.GetResult();
    }

    [Test]
    public void CompletingGenericTaskFromAnotherThreadIsRejected()
    {
        ETTask<int> task = ETTask<int>.Create();
        Exception? failure = null;
        Thread worker = new Thread(() =>
        {
            try
            {
                task.SetException(new InvalidOperationException("test failure"));
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });

        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(WORKER_JOIN_TIMEOUT_SECONDS)), Is.True);
        Assert.That(failure, Is.TypeOf<InvalidOperationException>());
        Assert.That(task.IsCompleted, Is.False);
        task.SetResult(42);
        Assert.That(task.GetResult(), Is.EqualTo(42));
    }

    [TestCase("GetAwaiter")]
    [TestCase("IsCompleted")]
    [TestCase("OnCompleted")]
    [TestCase("UnsafeOnCompleted")]
    [TestCase("GetResult")]
    [TestCase("SetResult")]
    [TestCase("SetException")]
    public void TaskOperationsRejectOtherThreads(string operation)
    {
        ETTask task = ETTask.Create();
        Action action = operation switch
        {
            "GetAwaiter" => () => task.GetAwaiter(),
            "IsCompleted" => () => _ = task.IsCompleted,
            "OnCompleted" => () => task.OnCompleted(() => { }),
            "UnsafeOnCompleted" => () => task.UnsafeOnCompleted(() => { }),
            "GetResult" => () => task.GetResult(),
            "SetResult" => () => task.SetResult(),
            "SetException" => () => task.SetException(new Exception("test failure")),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        assertWrongThreadRejected(action, operation);
        task.SetResult();
        task.GetResult();
    }

    [TestCase("GetAwaiter")]
    [TestCase("IsCompleted")]
    [TestCase("OnCompleted")]
    [TestCase("UnsafeOnCompleted")]
    [TestCase("GetResult")]
    [TestCase("SetResult")]
    [TestCase("SetException")]
    public void GenericTaskOperationsRejectOtherThreads(string operation)
    {
        ETTask<int> task = ETTask<int>.Create();
        Action action = operation switch
        {
            "GetAwaiter" => () => task.GetAwaiter(),
            "IsCompleted" => () => _ = task.IsCompleted,
            "OnCompleted" => () => task.OnCompleted(() => { }),
            "UnsafeOnCompleted" => () => task.UnsafeOnCompleted(() => { }),
            "GetResult" => () => task.GetResult(),
            "SetResult" => () => task.SetResult(42),
            "SetException" => () => task.SetException(new Exception("test failure")),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        assertWrongThreadRejected(action, operation);
        task.SetResult(42);
        Assert.That(task.GetResult(), Is.EqualTo(42));
    }

    [Test]
    public void PooledTaskUsesTheOwnerOfItsCurrentRental()
    {
        ETTask<PoolMarker>? previousRental = null;
        Thread worker = new Thread(() =>
        {
            previousRental = ETTask<PoolMarker>.Create(true);
            previousRental.SetResult(new PoolMarker());
            previousRental.GetResult();
        });
        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(WORKER_JOIN_TIMEOUT_SECONDS)), Is.True);

        ETTask<PoolMarker> task = ETTask<PoolMarker>.Create(true);
        Assert.That(task, Is.SameAs(previousRental));
        task.SetResult(new PoolMarker());
        Assert.That(task.GetResult(), Is.Not.Null);
    }

    private static void assertWrongThreadRejected(Action action, string operation)
    {
        Exception? failure = null;
        Thread worker = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(WORKER_JOIN_TIMEOUT_SECONDS)), Is.True);
        Assert.That(failure, Is.TypeOf<InvalidOperationException>());
        Assert.That(failure!.Message, Does.Contain(operation));
    }
}
#endif
