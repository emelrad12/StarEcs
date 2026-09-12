using StarEcs.StarSchedulerInternals;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
public sealed unsafe class SpscJobQueueTests
{
    private static void NoOp(nint state)
    {
    }

    [TestMethod]
    public void QueueStorageIsAlignedAndAWorkItemIsTwoMachineWords()
    {
        using var queue = new SpscJobQueue();

        Assert.AreEqual(2 * sizeof(nint), sizeof(StarWorkItem));
        Assert.AreEqual(0UL, queue.StorageAddress % SpscJobQueue.CacheLineSizeInBytes);
    }

    [TestMethod]
    public void QueueAcceptsEightItemsAndRejectsTheNinth()
    {
        using var queue = new SpscJobQueue();

        for (var state = 0; state < SpscJobQueue.Capacity; state++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(&NoOp, state)));
        }

        Assert.IsFalse(queue.TryEnqueue(new(&NoOp, 8)));
    }

    [TestMethod]
    public void QueuePreservesFifoOrderAcrossWraparound()
    {
        using var queue = new SpscJobQueue();

        for (var state = 0; state < SpscJobQueue.Capacity; state++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(&NoOp, state)));
        }

        for (var expectedState = 0; expectedState < 4; expectedState++)
        {
            Assert.IsTrue(queue.TryDequeue(out var item));
            Assert.AreEqual((nint)expectedState, item.State);
        }

        for (var state = 8; state < 12; state++)
        {
            Assert.IsTrue(queue.TryEnqueue(new(&NoOp, state)));
        }

        for (var expectedState = 4; expectedState < 12; expectedState++)
        {
            Assert.IsTrue(queue.TryDequeue(out var item));
            Assert.AreEqual((nint)expectedState, item.State);
        }

        Assert.IsFalse(queue.TryDequeue(out _));
    }

    [TestMethod]
    public void DequeueDoesNotReportAJobAsCompleted()
    {
        using var queue = new SpscJobQueue();

        Assert.IsTrue(queue.TryEnqueue(new(&NoOp, 1)));
        Assert.IsTrue(queue.TryDequeue(out _));

        Assert.AreEqual(1L, queue.PublishedSequence);
        Assert.AreEqual(0L, queue.CompletedSequence);

        queue.MarkCompleted();

        Assert.AreEqual(1L, queue.CompletedSequence);
    }

    [TestMethod]
    public void EnqueueAndDequeueDoNotAllocateAfterWarmup()
    {
        using var queue = new SpscJobQueue();
        var item = new StarWorkItem(&NoOp, 42);

        Assert.IsTrue(queue.TryEnqueue(item));
        Assert.IsTrue(queue.TryDequeue(out _));

        var allOperationsSucceeded = true;
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        for (var iteration = 0; iteration < 10_000; iteration++)
        {
            allOperationsSucceeded &= queue.TryEnqueue(item);
            allOperationsSucceeded &= queue.TryDequeue(out _);
        }

        var allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsTrue(allOperationsSucceeded);
        Assert.AreEqual(allocatedBefore, allocatedAfter);
    }

    [TestMethod]
    public void ProducerAndConsumerTransferOneMillionItemsWithoutLoss()
    {
        const int itemCount = 1_000_000;
        using var queue = new SpscJobQueue();
        Exception? consumerFailure = null;

        var consumer = new Thread(() =>
        {
            for (var expectedState = 0; expectedState < itemCount; expectedState++)
            {
                StarWorkItem item;
                while (!queue.TryDequeue(out item))
                {
                    WorkerIdleBackoff.LowPowerPause();
                }

                if (item.State != expectedState)
                {
                    consumerFailure = new InvalidOperationException($"Expected state {expectedState}, received {item.State}.");
                    return;
                }

                queue.MarkCompleted();
            }
        });

        consumer.Start();

        for (var state = 0; state < itemCount; state++)
        {
            while (!queue.TryEnqueue(new(&NoOp, state)))
            {
                WorkerIdleBackoff.LowPowerPause();
            }
        }

        Assert.IsTrue(consumer.Join(TimeSpan.FromSeconds(10)), "The consumer did not finish in time.");
        Assert.IsNull(consumerFailure);
        Assert.AreEqual(itemCount, queue.CompletedSequence);
    }
}
