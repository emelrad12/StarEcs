namespace StarEcs.Tests.StarScheduler;

[TestClass]
[DoNotParallelize]
public sealed unsafe class StarSchedulerTests
{
    private static void CountRange(int start, int end, nint context)
    {
        Interlocked.Add(ref *(int*)context, end - start);
    }

    private static void NoOp(int start, int end, nint context)
    {
    }

    private static void RecordExecutingThread(int start, int end, nint context)
    {
        Volatile.Write(ref *(int*)context, Environment.CurrentManagedThreadId);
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
    public void CompleteWaitsForAllScheduledJobs()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 2, incomingQueueCapacity: 64, workerQueueCapacity: 8);
        var remainingJobs = 500;
        var executed = 0;

        for (var index = 0; index < 500; index++)
        {
            scheduler.Schedule(index, index + 1, &CountRange, (nint)(&executed), &remainingJobs);
        }

        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(500, executed);
    }

    [TestMethod]
    public void SaturatedQueueExecutesJobOnProducingThread()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: -1, incomingQueueCapacity: 2, workerQueueCapacity: 2);
        var remainingJobs = 3;
        var executingThread = 0;

        scheduler.Schedule(0, 1, &NoOp, 0, &remainingJobs);
        scheduler.Schedule(1, 2, &NoOp, 0, &remainingJobs);
        scheduler.Schedule(2, 3, &RecordExecutingThread, (nint)(&executingThread), &remainingJobs);

        Assert.AreEqual(Environment.CurrentManagedThreadId, executingThread);
        Assert.AreEqual(2, remainingJobs);

        scheduler.Complete(&remainingJobs);
        Assert.AreEqual(0, remainingJobs);
    }

    [TestMethod]
    public void CompleteExecutesQueuedJobsWhenThereAreNoWorkers()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: -1, incomingQueueCapacity: 8, workerQueueCapacity: 2);
        var remainingJobs = 8;
        var executed = 0;

        for (var index = 0; index < 8; index++)
        {
            scheduler.Schedule(index, index + 1, &CountRange, (nint)(&executed), &remainingJobs);
        }

        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(8, executed);
        Assert.AreEqual(0, remainingJobs);
    }

    [TestMethod]
    public void AnyThreadCanProduceAndCompleteJobs()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 2, incomingQueueCapacity: 64, workerQueueCapacity: 8);
        var executed = 0;

        var producer = new Thread(() =>
        {
            var remainingJobs = 1_000;
            var localExecuted = 0;

            for (var index = 0; index < 1_000; index++)
            {
                scheduler.Schedule(index, index + 1, &CountRange, (nint)(&localExecuted), &remainingJobs);
            }

            scheduler.Complete(&remainingJobs);
            executed = localExecuted;
        });

        producer.Start();
        Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(1_000, executed);
    }

    [TestMethod]
    public void MultipleProducersCanShareOneCompletionCounter()
    {
        const int producerCount = 4;
        const int jobsPerProducer = 5_000;
        const int totalJobs = producerCount * jobsPerProducer;

        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 4, incomingQueueCapacity: 256, workerQueueCapacity: 32);
        var remainingJobs = totalJobs;
        var executed = 0;
        var remainingJobsAddress = (nint)(&remainingJobs);
        var executedAddress = (nint)(&executed);
        var producers = new Thread[producerCount];

        for (var producerIndex = 0; producerIndex < producerCount; producerIndex++)
        {
            var capturedProducer = producerIndex;
            producers[producerIndex] = new(() =>
            {
                var firstJob = capturedProducer * jobsPerProducer;
                for (var offset = 0; offset < jobsPerProducer; offset++)
                {
                    var jobIndex = firstJob + offset;
                    scheduler.Schedule(jobIndex, jobIndex + 1, &CountRange, executedAddress, (int*)remainingJobsAddress);
                }
            });
        }

        foreach (var producer in producers)
        {
            producer.Start();
        }

        scheduler.Complete(&remainingJobs);

        foreach (var producer in producers)
        {
            Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        }

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(totalJobs, executed);
    }

    [TestMethod]
    public void CompleteThrowsAggregateAfterEveryJobFinishes()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 2, incomingQueueCapacity: 8, workerQueueCapacity: 4);
        var remainingJobs = 3;
        var successfulJobs = 0;

        for (var index = 0; index < 3; index++)
        {
            scheduler.Schedule(index, index + 1, &ThrowForFirstTwoJobs, (nint)(&successfulJobs), &remainingJobs);
        }

        var remainingJobsAddress = (nint)(&remainingJobs);
        var exception = Assert.ThrowsExactly<AggregateException>(() => scheduler.Complete((int*)remainingJobsAddress));

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(1, successfulJobs);
        Assert.HasCount(2, exception.InnerExceptions);
    }

    [TestMethod]
    public void ScheduleAndCompleteDoNotAllocateAfterWarmup()
    {
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1, incomingQueueCapacity: 8, workerQueueCapacity: 2);
        var remainingJobs = 100;

        for (var iteration = 0; iteration < 100; iteration++)
        {
            remainingJobs = 100;
            for (var job = 0; job < 100; job++)
            {
                scheduler.Schedule(job, job + 1, &NoOp, 0, &remainingJobs);
            }

            scheduler.Complete(&remainingJobs);
        }

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        for (var iteration = 0; iteration < 1_000; iteration++)
        {
            remainingJobs = 100;
            for (var job = 0; job < 100; job++)
            {
                scheduler.Schedule(job, job + 1, &NoOp, 0, &remainingJobs);
            }

            scheduler.Complete(&remainingJobs);
        }

        var allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.AreEqual(allocatedBefore, allocatedAfter);
    }

    [TestMethod]
    public void TenIndependentBatchesCanBeProducedBeforeCompletion()
    {
        const int iterationCount = 10;
        const int jobsPerIteration = 1_000;
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 4, incomingQueueCapacity: 256, workerQueueCapacity: 32);
        var remainingJobs = stackalloc int[iterationCount];
        var executed = 0;

        for (var iteration = 0; iteration < iterationCount; iteration++)
        {
            remainingJobs[iteration] = jobsPerIteration;
            for (var job = 0; job < jobsPerIteration; job++)
            {
                scheduler.Schedule(job, job + 1, &CountRange, (nint)(&executed), &remainingJobs[iteration]);
            }
        }

        for (var iteration = 0; iteration < iterationCount; iteration++)
        {
            scheduler.Complete(&remainingJobs[iteration]);
            Assert.AreEqual(0, remainingJobs[iteration]);
        }

        Assert.AreEqual(iterationCount * jobsPerIteration, executed);
    }
}
