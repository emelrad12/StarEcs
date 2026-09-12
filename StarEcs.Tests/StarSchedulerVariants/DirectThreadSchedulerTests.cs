using StarEcs.StarSchedulerVariants.DirectThread;

namespace StarEcs.Tests.StarSchedulerVariants;

[TestClass]
[DoNotParallelize]
public sealed unsafe class DirectThreadSchedulerTests
{
    private static void Count(nint context)
    {
        Interlocked.Increment(ref *(int*)context);
    }

    [TestMethod]
    public void WorkItemIsTwoMachineWordsAndQueueHasEightSlots()
    {
        Assert.AreEqual(2 * sizeof(nint), sizeof(DirectWorkItem));
        using var queue = new DirectSpscJobQueue();

        for (var index = 0; index < 8; index++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(&Count)));
        }

        Assert.IsFalse(queue.TryEnqueue(new(&Count)));
    }

    [TestMethod]
    public void CompleteWaitsForEveryDirectlyPublishedJob()
    {
        using var scheduler = new DirectThreadScheduler(workerCount: 2);
        var executed = 0;

        for (var index = 0; index < 500; index++)
        {
            while (!scheduler.TrySchedule(&Count, (nint)(&executed)))
            {
                Thread.SpinWait(1);
            }
        }

        scheduler.CompleteAllScheduled();

        Assert.AreEqual(500, executed);
    }

    [TestMethod]
    public void OnlyTheCreatingThreadCanPublish()
    {
        using var scheduler = new DirectThreadScheduler(workerCount: 1);
        Exception? caught = null;

        var producer = new Thread(() =>
        {
            try
            {
                scheduler.TrySchedule(&Count);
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
        var executed = 0;

        Assert.IsTrue(scheduler.TrySchedule(&Count, (nint)(&executed)));
        scheduler.CompleteAllScheduled();

        Assert.AreEqual(wakeSignalsBefore + 1, scheduler.GetWorkerWakeSignalCount(0));
        Assert.AreEqual(1, executed);
    }

    [TestMethod]
    public void TenBenchmarkRunsCanBePublishedBeforeOneCompletionWait()
    {
        const int iterationCount = 10;
        const int jobsPerIteration = 1_000;
        using var scheduler = new DirectThreadScheduler(workerCount: 4);
        var executed = 0;

        for (var iteration = 0; iteration < iterationCount; iteration++)
        {
            for (var job = 0; job < jobsPerIteration; job++)
            {
                while (!scheduler.TrySchedule(&Count, (nint)(&executed)))
                {
                    Thread.SpinWait(1);
                }
            }
        }

        scheduler.CompleteAllScheduled();

        Assert.AreEqual(iterationCount * jobsPerIteration, executed);
    }
}
