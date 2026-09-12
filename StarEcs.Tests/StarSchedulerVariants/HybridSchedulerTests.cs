using StarEcs.StarSchedulerVariants.Hybrid;

namespace StarEcs.Tests.StarSchedulerVariants;

[TestClass]
[DoNotParallelize]
public sealed unsafe class HybridSchedulerTests
{
    private static void BlockUntilReleased(int start, int end, nint context)
    {
        var state = (int*)context;
        Interlocked.Increment(ref state[0]);
        while (Volatile.Read(ref state[1]) == 0)
        {
            Thread.Yield();
        }
    }

    private static void CountRange(int start, int end, nint context)
    {
        Interlocked.Add(ref *(int*)context, end - start);
    }

    [TestMethod]
    public void DirectWorkersDrainConcurrentOverflowAfterTheirQueuesEmpty()
    {
        const int directWorkerCount = 2;
        const int directQueueCapacity = 4;
        const int queuedDirectJobs = directWorkerCount * directQueueCapacity;
        const int overflowJobs = 1;
        var scheduler = new HybridScheduler(directWorkerCount, directQueueCapacity, overflowWorkerCount: 0);
        var blockingState = stackalloc int[2];
        var remainingJobs = directWorkerCount + queuedDirectJobs + overflowJobs;
        var remainingJobsAddress = (nint)(&remainingJobs);
        var executed = 0;

        try
        {
            for (var worker = 0; worker < directWorkerCount; worker++)
            {
                scheduler.Schedule(0, 1, &BlockUntilReleased, (nint)blockingState, &remainingJobs);
            }

            Assert.IsTrue(SpinWait.SpinUntil(
                () => Volatile.Read(ref blockingState[0]) == directWorkerCount,
                TimeSpan.FromSeconds(2)));

            for (var job = 0; job < queuedDirectJobs; job++)
            {
                scheduler.Schedule(job, job + 1, &CountRange, (nint)(&executed), &remainingJobs);
            }

            scheduler.Schedule(queuedDirectJobs, queuedDirectJobs + 1, &CountRange, (nint)(&executed), &remainingJobs);

            Assert.AreEqual(1, scheduler.OverflowPendingJobCount);

            Volatile.Write(ref blockingState[1], 1);
            Assert.IsTrue(SpinWait.SpinUntil(
                () => Volatile.Read(ref *(int*)remainingJobsAddress) == 0,
                TimeSpan.FromSeconds(2)));

            scheduler.Complete(&remainingJobs);

            Assert.AreEqual(0, remainingJobs);
            Assert.AreEqual(queuedDirectJobs + overflowJobs, executed);
        }
        finally
        {
            Volatile.Write(ref blockingState[1], 1);
            scheduler.Dispose();
        }
    }
}
