using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public class BoundedQueueTest
{
    private const int SmallCapacity = 8;

    [TestClass]
    public sealed class Constructor
    {
        [TestMethod]
        [DataRow(0)]
        [DataRow(-8)]
        [DataRow(6)]
        public void Constructor_CapacityNotAPositivePowerOfTwo_Throws(int capacity) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BoundedQueue<int>(capacity));

        [TestMethod]
        public void Constructor_PowerOfTwo_SetsCapacity() => Assert.AreEqual(SmallCapacity, new BoundedQueue<int>(SmallCapacity).Capacity);
    }

    [TestClass]
    public sealed class TryEnqueue
    {
        private readonly BoundedQueue<int> _queue = new(SmallCapacity);

        [TestMethod]
        public void TryEnqueue_QueueFull_ReturnsFalse()
        {
            for (var item = 0; item < SmallCapacity; item++)
            {
                Assert.IsTrue(_queue.TryEnqueue(item));
            }

            Assert.IsFalse(_queue.TryEnqueue(SmallCapacity));
        }

        [TestMethod]
        public void TryEnqueue_AfterDequeueFromFullQueue_ReturnsTrue()
        {
            for (var item = 0; item < SmallCapacity; item++)
            {
                _queue.TryEnqueue(item);
            }

            Assert.IsTrue(_queue.TryDequeue(out _));
            Assert.IsTrue(_queue.TryEnqueue(SmallCapacity));
        }
    }

    [TestClass]
    public sealed class TryDequeue
    {
        private readonly BoundedQueue<int> _queue = new(SmallCapacity);

        [TestMethod]
        public void TryDequeue_EmptyQueue_ReturnsFalse() => Assert.IsFalse(_queue.TryDequeue(out _));

        [TestMethod]
        public void TryDequeue_ItemsWrappingAroundTheRing_ReturnsThemInOrder()
        {
            var next = 0;
            for (var round = 0; round < SmallCapacity * 3; round++)
            {
                Assert.IsTrue(_queue.TryEnqueue(round));
                Assert.IsTrue(_queue.TryEnqueue(round + 1_000));
                Assert.IsTrue(_queue.TryDequeue(out var first));
                Assert.IsTrue(_queue.TryDequeue(out var second));
                Assert.AreEqual(next, first);
                Assert.AreEqual(next + 1_000, second);
                next++;
            }

            Assert.IsFalse(_queue.TryDequeue(out _));
        }

        [TestMethod]
        public void TryDequeue_ConcurrentProducersAndConsumers_ReturnsEveryItemOnce()
        {
            const int producerCount = 4;
            const int consumerCount = 4;
            const int itemsPerProducer = 100_000;
            var queue = new BoundedQueue<int>(64);
            var seen = new int[producerCount * itemsPerProducer];
            var consumed = 0;
            SchedulerScenario.OnThreads(producerCount + consumerCount, number =>
            {
                if (number < producerCount)
                {
                    for (var item = number * itemsPerProducer; item < (number + 1) * itemsPerProducer; item++)
                    {
                        while (!queue.TryEnqueue(item))
                        {
                            Thread.SpinWait(1);
                        }
                    }

                    return;
                }

                while (Volatile.Read(ref consumed) < seen.Length)
                {
                    if (queue.TryDequeue(out var item))
                    {
                        Interlocked.Increment(ref seen[item]);
                        Interlocked.Increment(ref consumed);
                    }
                }
            });

            CollectionAssert.AreEqual(Enumerable.Repeat(1, seen.Length).ToArray(), seen);
        }
    }
}
