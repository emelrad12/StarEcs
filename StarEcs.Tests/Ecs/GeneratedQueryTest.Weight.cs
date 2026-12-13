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
        public void Weight_HugeQueryOverSeveralWords_RunsOnWorkers()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WorkerWorld>();
            Spawn<WorkerWorld>(256);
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
            Assert.AreEqual(256, visits[0]);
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

        private readonly struct InlineWorld : IWorld;

        private readonly struct WorkerWorld : IWorld;
    }
}
