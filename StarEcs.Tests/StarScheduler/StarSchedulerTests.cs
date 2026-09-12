using System.Runtime.InteropServices;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
[DoNotParallelize]
public sealed unsafe class StarSchedulerTests
{
    private static void CountDown(nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        ((CountdownEvent)handle.Target!).Signal();
    }

    private static void NoOp(nint state)
    {
    }

    private static void Throw(nint state)
    {
        throw new InvalidOperationException("Expected test fault.");
    }

    [TestMethod]
    public void ScheduledCallbacksExecute()
    {
        using var completed = new CountdownEvent(32);
        var handle = GCHandle.Alloc(completed);

        try
        {
            using var scheduler = new global::StarEcs.StarScheduler(workerCount: 2);
            var state = GCHandle.ToIntPtr(handle);

            for (var job = 0; job < 32; job++)
            {
                while (!scheduler.TrySchedule(&CountDown, state))
                {
                    Thread.Yield();
                }
            }

            Assert.IsTrue(completed.Wait(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            handle.Free();
        }
    }

    [TestMethod]
    public void SchedulerOnlyAcceptsWorkFromItsCreatingThread()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
        Exception? caught = null;

        var otherProducer = new Thread(() =>
        {
            try
            {
                scheduler.TrySchedule(&NoOp);
            }
            catch (Exception exception)
            {
                caught = exception;
            }
        });

        otherProducer.Start();
        otherProducer.Join();

        Assert.IsInstanceOfType<InvalidOperationException>(caught);
    }

    [TestMethod]
    public void DisposeDrainsPublishedCallbacks()
    {
        using var completed = new CountdownEvent(8);
        var handle = GCHandle.Alloc(completed);

        try
        {
            var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
            var state = GCHandle.ToIntPtr(handle);

            for (var job = 0; job < 8; job++)
            {
                while (!scheduler.TrySchedule(&CountDown, state))
                {
                    Thread.Yield();
                }
            }

            scheduler.Dispose();

            Assert.AreEqual(0, completed.CurrentCount);
        }
        finally
        {
            handle.Free();
        }
    }

    [TestMethod]
    public void SchedulerOnlyDisposesFromItsCreatingThread()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
        Exception? caught = null;

        var otherThread = new Thread(() =>
        {
            try
            {
                scheduler.Dispose();
            }
            catch (Exception exception)
            {
                caught = exception;
            }
        });

        otherThread.Start();
        otherThread.Join();

        Assert.IsInstanceOfType<InvalidOperationException>(caught);
    }

    [TestMethod]
    public void FaultedCallbackIsCapturedAndDoesNotStopWorker()
    {
        using var completed = new CountdownEvent(1);
        var handle = GCHandle.Alloc(completed);

        try
        {
            using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
            Assert.IsTrue(scheduler.TrySchedule(&Throw));
            Assert.IsTrue(scheduler.TrySchedule(&CountDown, GCHandle.ToIntPtr(handle)));

            Assert.IsTrue(completed.Wait(TimeSpan.FromSeconds(2)));
            Assert.IsInstanceOfType<InvalidOperationException>(scheduler.FirstUnhandledWorkItemException);
        }
        finally
        {
            handle.Free();
        }
    }
}
