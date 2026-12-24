using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

/// <summary>Each test rents from a pool of its own value type, because a pool is static per type.</summary>
public class SlotPoolTest
{
    [TestClass]
    public sealed class TryRent
    {
        private struct ExhaustedValue;

        private struct ReturnedValue;

        private struct ConcurrentValue;

        [TestMethod]
        public void TryRent_EverySlotRented_ReturnsFalse()
        {
            var rented = PoolScenario.RentAll<ExhaustedValue>();
            try
            {
                Assert.AreSequenceEqual(Enumerable.Range(0, SlotPool<ExhaustedValue>.Capacity).ToArray(), rented, SequenceOrder.InAnyOrder);
                Assert.IsFalse(SlotPool<ExhaustedValue>.TryRent(out _));
            }
            finally
            {
                PoolScenario.ReturnAll<ExhaustedValue>(rented);
            }
        }

        [TestMethod]
        public void TryRent_SlotReturnedToAnExhaustedPool_RentsThatSlot()
        {
            var rented = PoolScenario.RentAll<ReturnedValue>();
            try
            {
                SlotPool<ReturnedValue>.Return(rented[17]);
                Assert.IsTrue(SlotPool<ReturnedValue>.TryRent(out var index));
                Assert.AreEqual(rented[17], index);
            }
            finally
            {
                PoolScenario.ReturnAll<ReturnedValue>(rented);
            }
        }

        [TestMethod]
        public void TryRent_ConcurrentRentsAndReturns_NeverRentsOneSlotTwice()
        {
            var owners = new int[SlotPool<ConcurrentValue>.Capacity];
            var doubleRents = 0;
            SchedulerScenario.OnThreads(8, _ =>
            {
                for (var iteration = 0; iteration < 100_000; iteration++)
                {
                    if (!SlotPool<ConcurrentValue>.TryRent(out var index))
                    {
                        continue;
                    }

                    if (Interlocked.Exchange(ref owners[index], 1) != 0)
                    {
                        Interlocked.Increment(ref doubleRents);
                    }

                    Volatile.Write(ref owners[index], 0);
                    SlotPool<ConcurrentValue>.Return(index);
                }
            });

            Assert.AreEqual(0, doubleRents);
            Assert.HasCount(SlotPool<ConcurrentValue>.Capacity, PoolScenario.ReturnAll<ConcurrentValue>(PoolScenario.RentAll<ConcurrentValue>()));
        }
    }

    [TestClass]
    public sealed class Get
    {
        private struct StoredValue
        {
            internal int Value;
        }

        [TestMethod]
        public void Get_AfterEveryBlockIsCreated_KeepsEarlierValues()
        {
            var rented = PoolScenario.RentAll<StoredValue>();
            try
            {
                foreach (var index in rented)
                {
                    SlotPool<StoredValue>.Get(index).Value = index + 1;
                }

                foreach (var index in rented)
                {
                    Assert.AreEqual(index + 1, SlotPool<StoredValue>.Get(index).Value);
                }
            }
            finally
            {
                PoolScenario.ReturnAll<StoredValue>(rented);
            }
        }
    }
}
