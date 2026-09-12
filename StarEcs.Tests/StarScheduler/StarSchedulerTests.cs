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

    private static void BlockUntilReleased(nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        var blocker = (CallbackBlocker)handle.Target!;
        blocker.Started.Set();
        blocker.Release.Wait();
        Volatile.Write(ref blocker.Finished, 1);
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

    [TestMethod]
    public void CompleteAllScheduledWaitsForADequeuedCallbackToFinish()
    {
        using var blocker = new CallbackBlocker();
        var handle = GCHandle.Alloc(blocker);

        try
        {
            using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
            Assert.IsTrue(scheduler.TrySchedule(&BlockUntilReleased, GCHandle.ToIntPtr(handle)));
            Assert.IsTrue(blocker.Started.Wait(TimeSpan.FromSeconds(2)));

            var releaser = new Thread(() =>
            {
                Thread.Sleep(25);
                blocker.Release.Set();
            });

            releaser.Start();
            scheduler.CompleteAllScheduled();
            releaser.Join();

            Assert.AreEqual(1, Volatile.Read(ref blocker.Finished));
        }
        finally
        {
            handle.Free();
        }
    }

    [TestMethod]
    public void CompleteAllScheduledOnlyRunsOnTheCreatingThread()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
        Exception? caught = null;

        var otherThread = new Thread(() =>
        {
            try
            {
                scheduler.CompleteAllScheduled();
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
    public void ScheduleAndCompleteDoNotAllocateAfterWarmup()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);

        for (var iteration = 0; iteration < 1_000; iteration++)
        {
            while (!scheduler.TrySchedule(&NoOp))
            {
                Thread.Yield();
            }
        }

        scheduler.CompleteAllScheduled();
        var allSchedulesSucceeded = true;
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        for (var iteration = 0; iteration < 10_000; iteration++)
        {
            allSchedulesSucceeded &= scheduler.TrySchedule(&NoOp);
            scheduler.CompleteAllScheduled();
        }

        var allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(allSchedulesSucceeded);
        Assert.AreEqual(allocatedBefore, allocatedAfter);
    }

    private sealed class CallbackBlocker : IDisposable
    {
        internal int Finished;
        internal ManualResetEventSlim Release { get; } = new(false);
        internal ManualResetEventSlim Started { get; } = new(false);

        public void Dispose()
        {
            Started.Dispose();
            Release.Dispose();
        }
    }
}
