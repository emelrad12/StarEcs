using StarEcs.StarSchedulerVariants.DirectThread;

namespace StarEcs.Tests.StarSchedulerVariants;

[TestClass]
[DoNotParallelize]
public sealed unsafe class DirectThreadSchedulerTests
{
    private static void CountRange(int start, int end, nint context)
    {
        Interlocked.Add(ref *(int*)context, end - start);
    }

    private static void ThrowForFirstTwoJobs(int start, int end, nint context)
    {
        if (start < 2)
        {
            throw new InvalidOperationException($"Expected fault {start}.");
        }

        Interlocked.Increment(ref *(int*)context);
    }

    [TestMethod]
    public void WorkItemIs32BytesAndQueueHasEightSlots()
    {
        var remainingJobs = 8;
        Assert.AreEqual(32, sizeof(DirectWorkItem));
        using var queue = new DirectSpscJobQueue();

        for (var index = 0; index < 8; index++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(index, index + 1, &CountRange, 0, &remainingJobs)));
        }

        Assert.IsFalse(queue.TryEnqueue(new(8, 9, &CountRange, 0, &remainingJobs)));
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(16)]
    public void QueueCapacityControlsAllocatedJobSlots(int capacity)
    {
        var remainingJobs = capacity;
        using var queue = new DirectSpscJobQueue(capacity);

        Assert.AreEqual(capacity, queue.Capacity);
        for (var index = 0; index < capacity; index++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(index, index + 1, &CountRange, 0, &remainingJobs)));
        }

        Assert.IsFalse(queue.TryEnqueue(new(capacity, capacity + 1, &CountRange, 0, &remainingJobs)));
    }

    [TestMethod]
    public void QueueCapacityMustBeAPowerOfTwo()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new DirectSpscJobQueue(12));
    }

    [TestMethod]
    public void CompleteWaitsForEveryDirectlyPublishedJob()
    {
        using var scheduler = new DirectThreadScheduler(workerCount: 2);
        var remainingJobs = 500;
        var executed = 0;

        for (var index = 0; index < 500; index++)
        {
            while (!scheduler.TrySchedule(index, index + 1, &CountRange, (nint)(&executed), &remainingJobs))
            {
                Thread.SpinWait(1);
            }
        }

        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(500, executed);
    }

    [TestMethod]
    public void OnlyTheCreatingThreadCanPublish()
    {
        using var scheduler = new DirectThreadScheduler(workerCount: 1);
        Exception? caught = null;

        var producer = new Thread(() =>
        {
            var remainingJobs = 1;
            try
            {
                scheduler.TrySchedule(0, 1, &CountRange, 0, &remainingJobs);
            }
            catch (Exception exception)
            {
                caught = exception;
            }
        });

        producer.Start();
        producer.Join();

        Assert.IsInstanceOfType<InvalidOperationException>(caught);
    }

    [TestMethod]
    public void PublishingToAWaitingWorkerSignalsThatWorker()
    {
        using var scheduler = new DirectThreadScheduler(workerCount: 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => scheduler.IsWorkerWaiting(0), TimeSpan.FromSeconds(2)));
        var wakeSignalsBefore = scheduler.GetWorkerWakeSignalCount(0);
        var remainingJobs = 1;
        var executed = 0;

        Assert.IsTrue(scheduler.TrySchedule(0, 1, &CountRange, (nint)(&executed), &remainingJobs));
        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(wakeSignalsBefore + 1, scheduler.GetWorkerWakeSignalCount(0));
        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(1, executed);
    }

    [TestMethod]
    public void TenIndependentBatchesCanBeProducedBeforeCompletion()
    {
        const int iterationCount = 10;
        const int jobsPerIteration = 1_000;
        using var scheduler = new DirectThreadScheduler(workerCount: 4);
        var remainingJobs = stackalloc int[iterationCount];
        var executed = 0;

        for (var iteration = 0; iteration < iterationCount; iteration++)
        {
            remainingJobs[iteration] = jobsPerIteration;
            for (var job = 0; job < jobsPerIteration; job++)
            {
                while (!scheduler.TrySchedule(job, job + 1, &CountRange, (nint)(&executed), &remainingJobs[iteration]))
                {
                    Thread.SpinWait(1);
                }
            }
        }

        for (var iteration = 0; iteration < iterationCount; iteration++)
        {
            scheduler.Complete(&remainingJobs[iteration]);
            Assert.AreEqual(0, remainingJobs[iteration]);
        }

        Assert.AreEqual(iterationCount * jobsPerIteration, executed);
    }

    [TestMethod]
    public void CompleteThrowsAggregateAfterEveryJobFinishes()
    {
        using var scheduler = new DirectThreadScheduler(workerCount: 2);
        var remainingJobs = 3;
        var successfulJobs = 0;

        for (var index = 0; index < 3; index++)
        {
            while (!scheduler.TrySchedule(index, index + 1, &ThrowForFirstTwoJobs, (nint)(&successfulJobs), &remainingJobs))
            {
                Thread.SpinWait(1);
            }
        }

        var remainingJobsAddress = (nint)(&remainingJobs);
        var exception = Assert.ThrowsExactly<AggregateException>(() => scheduler.Complete((int*)remainingJobsAddress));

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(1, successfulJobs);
        Assert.HasCount(2, exception.InnerExceptions);
    }
}
