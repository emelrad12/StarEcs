using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

public partial class GeneratedQueryTest
{
    /// <summary>
    /// A query's weight is its whole single-threaded runtime, which sets how it is cut up; the calling thread runs one range before the query method returns,
    /// so a query left with one range has finished by then (runtime weight hints spec D1, C3, C5). The holding queries let the calling thread's own range
    /// through, so they hold only the ranges other threads run.
    /// </summary>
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
        public void Weight_HugeQueryOverManyEntities_RunsOnWorkers()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WorkerWorld>();
            Spawn<WorkerWorld>(1_024);
            using var release = new ManualResetEventSlim();
            var counts = new int[2];

            var handle = HoldQuery<WorkerWorld>(release, counts, Environment.CurrentManagedThreadId);
            try
            {
                Assert.IsFalse(handle.IsCompleted);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref counts[0]) >= 1, TimeSpan.FromSeconds(10)), "No worker ran a range.");
            }
            finally
            {
                release.Set();
            }

            handle.Complete();
            Assert.AreEqual(1_024, counts[1]);
        }

        [TestMethod]
        public void Weight_HugeQueryOverFewEntities_RunsOnSeveralWorkersAtOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FewWorld>();
            Spawn<FewWorld>(25);
            using var release = new ManualResetEventSlim();
            var counts = new int[2];

            var handle = HoldQuery<FewWorld>(release, counts, Environment.CurrentManagedThreadId);
            try
            {
                Assert.IsFalse(handle.IsCompleted);
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref counts[0]) >= 2, TimeSpan.FromSeconds(10)), "Two entities never ran at once on workers.");
            }
            finally
            {
                release.Set();
            }

            handle.Complete();
            Assert.AreEqual(25, counts[1]);
        }

        [TestMethod]
        public void Weight_NotSet_SplitsAsHuge()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWeightWorld>();
            Spawn<DefaultWeightWorld>(25);
            using var release = new ManualResetEventSlim();
            var counts = new int[2];

            var handle = HoldUnweightedQuery<DefaultWeightWorld>(release, counts, Environment.CurrentManagedThreadId);
            try
            {
                Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref counts[0]) >= 2, TimeSpan.FromSeconds(10)), "Two entities never ran at once on workers.");
            }
            finally
            {
                release.Set();
            }

            handle.Complete();
            Assert.AreEqual(25, counts[1]);
        }

        private static void Spawn<TWorld>(int count) where TWorld : struct, IWorld
        {
            for (var index = 0; index < count; index++)
            {
                global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
            }
        }

        /// <summary>
        /// Counts, in <c>counts[0]</c>, entities other threads hold at once until <paramref name="release"/>, and every finished entity in <c>counts[1]</c>. The
        /// <paramref name="owner"/>'s own range is not held.
        /// </summary>
        private static void HoldUnlessOwner(ManualResetEventSlim release, int[] counts, int owner)
        {
            if (Environment.CurrentManagedThreadId != owner)
            {
                Interlocked.Increment(ref counts[0]);
                release.Wait();
            }

            Interlocked.Increment(ref counts[1]);
        }

        [Query(typeof(GameShip), Weight = JobWeightHint.Tiny)]
        private static void RecordThread<TWorld>(in LibraryPosition position, ConcurrentBag<int> threads) where TWorld : struct, IWorld =>
            threads.Add(Environment.CurrentManagedThreadId);

        [Query(typeof(GameShip), Weight = JobWeightHint.Huge)]
        private static void Hold<TWorld>(in LibraryPosition position, ManualResetEventSlim release, int[] counts, int owner) where TWorld : struct, IWorld =>
            HoldUnlessOwner(release, counts, owner);

        [Query(typeof(GameShip))]
        private static void HoldUnweighted<TWorld>(in LibraryPosition position, ManualResetEventSlim release, int[] counts, int owner) where TWorld : struct, IWorld =>
            HoldUnlessOwner(release, counts, owner);

        private readonly struct InlineWorld : IWorld;

        private readonly struct WorkerWorld : IWorld;

        private readonly struct FewWorld : IWorld;

        private readonly struct DefaultWeightWorld : IWorld;
    }
}
