using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

public partial class GeneratedQueryTest
{
    /// <summary>A query's weight hint sets how it is cut up; a query left with one range runs on the calling thread (lock-free job completion spec C11, D10).</summary>
    [TestClass]
    public partial class Weight
    {
        [TestMethod]
        public void Weight_TinyQueryOverFewEntities_RunsOnTheCallingThreadBeforeReturning()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<InlineWorld>();
            Spawn<InlineWorld>(100);
            var threads = new ConcurrentBag<int>();

            var handle = RecordThreadQuery<InlineWorld>(threads);

            Assert.IsTrue(handle.IsCompleted);
            Assert.HasCount(100, threads);
            Assert.IsTrue(threads.All(static thread => thread == Environment.CurrentManagedThreadId));
        }

        [TestMethod]
        public void Weight_HugeQueryOverSeveralBatches_RunsOnWorkers()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WorkerWorld>();
            Spawn<WorkerWorld>(1_024);
            using var release = new ManualResetEventSlim();
            var visits = new int[1];

            var handle = HoldQuery<WorkerWorld>(release, visits);
            try
            {
                Assert.IsFalse(handle.IsCompleted);
            }
            finally
            {
                release.Set();
            }

            handle.Complete();
            Assert.AreEqual(1_024, visits[0]);
        }

        [TestMethod]
        public void Weight_HugeQueryWithBatchSizeOneOverFewEntities_RunsOnSeveralThreadsAtOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FewWorld>();
            Spawn<FewWorld>(25);
            using var release = new ManualResetEventSlim();
            var counts = new int[2];

            var handle = HoldEachQuery<FewWorld>(release, counts);
            try
            {
                Assert.IsFalse(handle.IsCompleted);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref counts[0]) >= 2, TimeSpan.FromSeconds(10)), "Two entities never ran at once.");
            }
            finally
            {
                release.Set();
            }

            handle.Complete();
            Assert.AreEqual(25, counts[1]);
        }

        [TestMethod]
        public void Weight_QueryOverFewerEntitiesThanTheDefaultBatch_RunsOnTheCallingThreadWhateverItsWeight()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultBatchWorld>();
            Spawn<DefaultBatchWorld>(200);
            var threads = new ConcurrentBag<int>();

            var handle = RecordHugeThreadQuery<DefaultBatchWorld>(threads);

            Assert.IsTrue(handle.IsCompleted);
            Assert.HasCount(200, threads);
            Assert.IsTrue(threads.All(static thread => thread == Environment.CurrentManagedThreadId));
        }

        private static void Spawn<TWorld>(int count) where TWorld : struct, IWorld
        {
            for (var index = 0; index < count; index++)
            {
                global::StarEcs.Ecs.Spawn<TWorld, GameShip>();
            }
        }

        [Query(typeof(GameShip), Weight = JobWeightHint.Tiny)]
        private static void RecordThread<TWorld>(in LibraryPosition position, ConcurrentBag<int> threads) where TWorld : struct, IWorld =>
            threads.Add(Environment.CurrentManagedThreadId);

        [Query(typeof(GameShip), Weight = JobWeightHint.Huge)]
        private static void Hold<TWorld>(in LibraryPosition position, ManualResetEventSlim release, int[] visits) where TWorld : struct, IWorld
        {
            release.Wait();
            Interlocked.Increment(ref visits[0]);
        }

        /// <summary>Counts entities inside the callback at once in <c>counts[0]</c> and finished entities in <c>counts[1]</c>.</summary>
        [Query(typeof(GameShip), BatchSize = 1, Weight = JobWeightHint.Huge)]
        private static void HoldEach<TWorld>(in LibraryPosition position, ManualResetEventSlim release, int[] counts) where TWorld : struct, IWorld
        {
            Interlocked.Increment(ref counts[0]);
            release.Wait();
            Interlocked.Increment(ref counts[1]);
        }

        [Query(typeof(GameShip), Weight = JobWeightHint.Huge)]
        private static void RecordHugeThread<TWorld>(in LibraryPosition position, ConcurrentBag<int> threads) where TWorld : struct, IWorld =>
            threads.Add(Environment.CurrentManagedThreadId);

        private readonly struct InlineWorld : IWorld;

        private readonly struct WorkerWorld : IWorld;

        private readonly struct FewWorld : IWorld;

        private readonly struct DefaultBatchWorld : IWorld;
    }
}
