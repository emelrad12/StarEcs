using StarEcs.StarSchedulerVariants.ConcurrentQueue;

namespace StarEcs.Tests.StarSchedulerVariants;

[TestClass]
[DoNotParallelize]
public sealed unsafe class ConcurrentQueueSchedulerTests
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
    public void CompleteWaitsForAllScheduledJobs()
    {
        using var scheduler = new ConcurrentQueueScheduler(workerCount: 2);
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
    public void CompleteExecutesJobsWithoutWorkers()
    {
        using var scheduler = new ConcurrentQueueScheduler(workerCount: -1);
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
    public void AnyThreadCanProduceAndCompleteJobs()
    {
        using var scheduler = new ConcurrentQueueScheduler(workerCount: 2);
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
    public void CompleteThrowsAggregateAfterEveryJobFinishes()
    {
        using var scheduler = new ConcurrentQueueScheduler(workerCount: 2);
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
}
