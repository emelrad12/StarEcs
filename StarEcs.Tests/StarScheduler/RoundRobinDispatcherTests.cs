using StarEcs.StarSchedulerInternals;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
public sealed unsafe class RoundRobinDispatcherTests
{
    private static void NoOp(nint state)
    {
    }

    [TestMethod]
    public void DispatcherPlacesItemsRoundRobin()
    {
        using var queues = new QueueSet(3);
        var dispatcher = new RoundRobinDispatcher(queues.Items);

        for (var state = 0; state < 6; state++)
        {
            Assert.IsTrue(dispatcher.TryEnqueue(new(&NoOp, state)));
        }

        for (var worker = 0; worker < queues.Items.Length; worker++)
        {
            Assert.IsTrue(queues.Items[worker].TryDequeue(out var first));
            Assert.IsTrue(queues.Items[worker].TryDequeue(out var second));
            Assert.AreEqual((nint)worker, first.State);
            Assert.AreEqual((nint)(worker + 3), second.State);
        }
    }

    [TestMethod]
    public void DispatcherSkipsAFullWorker()
    {
        using var queues = new QueueSet(2);
        var dispatcher = new RoundRobinDispatcher(queues.Items);

        for (var state = 0; state < SpscJobQueue.Capacity; state++)
        {
            Assert.IsTrue(queues.Items[0].TryEnqueue(new(&NoOp, state)));
        }

        Assert.IsTrue(dispatcher.TryEnqueue(new(&NoOp, 99)));
        Assert.IsTrue(queues.Items[1].TryDequeue(out var item));
        Assert.AreEqual((nint)99, item.State);
    }

    [TestMethod]
    public void DispatcherReturnsFalseWhenEveryWorkerIsFull()
    {
        using var queues = new QueueSet(2);
        var dispatcher = new RoundRobinDispatcher(queues.Items);

        foreach (var queue in queues.Items)
        {
            for (var state = 0; state < SpscJobQueue.Capacity; state++)
            {
                Assert.IsTrue(queue.TryEnqueue(new(&NoOp, state)));
            }
        }

        Assert.IsFalse(dispatcher.TryEnqueue(new(&NoOp, 99)));
    }

    private sealed class QueueSet : IDisposable
    {
        public QueueSet(int count)
        {
            Items = new SpscJobQueue[count];
            for (var index = 0; index < count; index++)
            {
                Items[index] = new();
            }
        }

        public SpscJobQueue[] Items { get; }

        public void Dispose()
        {
            foreach (var queue in Items)
            {
                queue.Dispose();
            }
        }
    }
}
