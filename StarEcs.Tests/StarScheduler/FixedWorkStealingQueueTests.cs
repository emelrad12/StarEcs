using StarEcs.StarSchedulerInternals;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
public sealed unsafe class FixedWorkStealingQueueTests
{
    private static void NoOp(int start, int end, nint context)
    {
    }

    [TestMethod]
    public void OwnerPopsInLifoOrder()
    {
        using var queue = new FixedWorkStealingQueue(capacity: 8);
        var remainingJobs = 8;

        for (var index = 0; index < 8; index++)
        {
            Assert.IsTrue(queue.TryPushBottom(new(index, index + 1, &NoOp, 0, &remainingJobs)));
        }

        Assert.IsFalse(queue.TryPushBottom(new(8, 9, &NoOp, 0, &remainingJobs)));

        for (var expected = 7; expected >= 0; expected--)
        {
            Assert.IsTrue(queue.TryPopBottom(out var job));
            Assert.AreEqual(expected, job.Start);
        }

        Assert.IsFalse(queue.TryPopBottom(out _));
    }

    [TestMethod]
    public void ThiefStealsInFifoOrder()
    {
        using var queue = new FixedWorkStealingQueue(capacity: 8);
        var remainingJobs = 8;

        for (var index = 0; index < 8; index++)
        {
            Assert.IsTrue(queue.TryPushBottom(new(index, index + 1, &NoOp, 0, &remainingJobs)));
        }

        for (var expected = 0; expected < 8; expected++)
        {
            Assert.IsTrue(queue.TrySteal(out var job));
            Assert.AreEqual(expected, job.Start);
        }

        Assert.IsFalse(queue.TrySteal(out _));
    }

    [TestMethod]
    public void ConcurrentOwnerAndThievesProcessEveryItemOnce()
    {
        const int itemCount = 100_000;
        const int thiefCount = 3;

        using var queue = new FixedWorkStealingQueue(capacity: 1_024);
        var remainingJobs = itemCount;
        var remainingJobsAddress = (nint)(&remainingJobs);
        var seen = new int[itemCount];
        var consumed = 0;
        var thieves = new Thread[thiefCount];

        for (var thiefIndex = 0; thiefIndex < thiefCount; thiefIndex++)
        {
            thieves[thiefIndex] = new(() =>
            {
                while (Volatile.Read(ref consumed) < itemCount)
                {
                    if (!queue.TrySteal(out var job))
                    {
                        Thread.SpinWait(1);
                        continue;
                    }

                    Interlocked.Increment(ref seen[job.Start]);
                    Interlocked.Increment(ref consumed);
                }
            });
        }

        foreach (var thief in thieves)
        {
            thief.Start();
        }

        for (var index = 0; index < itemCount; index++)
        {
            var job = new QueuedJob(index, index + 1, &NoOp, 0, (int*)remainingJobsAddress);
            while (!queue.TryPushBottom(job))
            {
                Thread.SpinWait(1);
            }
        }

        foreach (var thief in thieves)
        {
            Assert.IsTrue(thief.Join(TimeSpan.FromSeconds(10)));
        }

        Assert.AreEqual(itemCount, consumed);
        Assert.IsTrue(seen.All(static count => count == 1));
    }
}
