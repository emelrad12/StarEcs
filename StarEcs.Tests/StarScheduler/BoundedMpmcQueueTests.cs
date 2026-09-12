using StarEcs.StarSchedulerInternals;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
public sealed unsafe class BoundedMpmcQueueTests
{
    private static void NoOp(int start, int end, nint context)
    {
    }

    [TestMethod]
    public void QueueAcceptsItsCapacityAndRejectsOverflow()
    {
        using var queue = new BoundedMpmcQueue(capacity: 8);
        var remainingJobs = 9;

        for (var index = 0; index < 8; index++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(index, index + 1, &NoOp, 0, &remainingJobs)));
        }

        Assert.IsFalse(queue.TryEnqueue(new(8, 9, &NoOp, 0, &remainingJobs)));
    }

    [TestMethod]
    public void QueuePreservesOrderAcrossWraparound()
    {
        using var queue = new BoundedMpmcQueue(capacity: 8);
        var remainingJobs = 12;

        for (var index = 0; index < 8; index++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(index, index + 1, &NoOp, 0, &remainingJobs)));
        }

        for (var expected = 0; expected < 4; expected++)
        {
            Assert.IsTrue(queue.TryDequeue(out var job));
            Assert.AreEqual(expected, job.Start);
        }

        for (var index = 8; index < 12; index++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(index, index + 1, &NoOp, 0, &remainingJobs)));
        }

        for (var expected = 4; expected < 12; expected++)
        {
            Assert.IsTrue(queue.TryDequeue(out var job));
            Assert.AreEqual(expected, job.Start);
        }

        Assert.IsFalse(queue.TryDequeue(out _));
    }

    [TestMethod]
    public void QueueSupportsConcurrentProducersAndConsumersWithoutLoss()
    {
        const int producerCount = 4;
        const int consumerCount = 4;
        const int jobsPerProducer = 25_000;
        const int totalJobs = producerCount * jobsPerProducer;

        using var queue = new BoundedMpmcQueue(capacity: 1_024);
        var remainingJobs = totalJobs;
        var remainingJobsAddress = (nint)(&remainingJobs);
        var seen = new int[totalJobs];
        var consumed = 0;
        var producers = new Thread[producerCount];
        var consumers = new Thread[consumerCount];

        for (var producerIndex = 0; producerIndex < producerCount; producerIndex++)
        {
            var capturedProducer = producerIndex;
            producers[producerIndex] = new(() =>
            {
                var firstJob = capturedProducer * jobsPerProducer;
                for (var offset = 0; offset < jobsPerProducer; offset++)
                {
                    var jobIndex = firstJob + offset;
                    var job = new QueuedJob(jobIndex, jobIndex + 1, &NoOp, 0, (int*)remainingJobsAddress);
                    while (!queue.TryEnqueue(job))
                    {
                        Thread.SpinWait(1);
                    }
                }
            });
        }

        for (var consumerIndex = 0; consumerIndex < consumerCount; consumerIndex++)
        {
            consumers[consumerIndex] = new(() =>
            {
                while (Volatile.Read(ref consumed) < totalJobs)
                {
                    if (!queue.TryDequeue(out var job))
                    {
                        Thread.SpinWait(1);
                        continue;
                    }

                    Interlocked.Increment(ref seen[job.Start]);
                    Interlocked.Increment(ref consumed);
                }
            });
        }

        foreach (var consumer in consumers)
        {
            consumer.Start();
        }

        foreach (var producer in producers)
        {
            producer.Start();
        }

        foreach (var producer in producers)
        {
            Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        }

        foreach (var consumer in consumers)
        {
            Assert.IsTrue(consumer.Join(TimeSpan.FromSeconds(10)));
        }

        Assert.AreEqual(totalJobs, consumed);
        Assert.IsTrue(seen.All(static count => count == 1));
    }

    [TestMethod]
    public void QueueOperationsDoNotAllocateAfterConstruction()
    {
        using var queue = new BoundedMpmcQueue(capacity: 8);
        var remainingJobs = 1;
        var job = new QueuedJob(0, 1, &NoOp, 0, &remainingJobs);

        Assert.IsTrue(queue.TryEnqueue(job));
        Assert.IsTrue(queue.TryDequeue(out _));
        var operationsSucceeded = true;
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        for (var iteration = 0; iteration < 10_000; iteration++)
        {
            operationsSucceeded &= queue.TryEnqueue(job);
            operationsSucceeded &= queue.TryDequeue(out _);
        }

        var allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(operationsSucceeded);
        Assert.AreEqual(allocatedBefore, allocatedAfter);
    }
}
