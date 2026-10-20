using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class WorldLifetimeTest
{
    /// <summary>World disposal with destructors. Each test disposes its world itself, so none uses <c>using</c>.</summary>
    [TestClass]
    public sealed class Dispose
    {
        [TestMethod]
        public void Dispose_LiveEntitiesWithDestructors_RunsEachOnce()
        {
            var world = global::StarEcs.Ecs.CreateWorld<LiveWorld>();
            var log = new DestroyLog();
            Destructors.Spawn(log.Record<LiveWorld>("first"));
            Destructors.Spawn(log.Record<LiveWorld>("second"));
            var dead = Destructors.Spawn(log.Record<LiveWorld>("dead"));
            global::StarEcs.Ecs.Destroy(dead);
            var callsBeforeDisposal = log.Calls.Length;

            world.Dispose();

            CollectionAssert.AreEquivalent(new[] { "first", "second" }, log.Calls.Skip(callsBeforeDisposal).ToArray());
        }

        [TestMethod]
        public void Dispose_DestructorQueuesALiveEntity_RunsItsDestructorsOnce()
        {
            var world = global::StarEcs.Ecs.CreateWorld<QueueWorld>();
            var log = new DestroyLog();
            var queued = Destructors.Spawn(log.Record<QueueWorld>("queued"));
            Destructors.Spawn(log.Record("target", Destructors.Queue<QueueWorld>(queued)));

            world.Dispose();

            CollectionAssert.AreEquivalent(new[] { "target", "queued" }, log.Calls);
        }

        [TestMethod]
        public void Dispose_WhileDestructorsRun_EntitiesWithoutDestructorsStayAlive()
        {
            var world = global::StarEcs.Ecs.CreateWorld<PlainWorld>();
            var plain = global::StarEcs.Ecs.Spawn<PlainWorld, PlainArchetype>();
            var plainAlive = false;
            Destructors.Spawn<PlainWorld>((_, _) => plainAlive = plain.IsAlive);

            world.Dispose();

            Assert.IsTrue(plainAlive);
        }

        [TestMethod]
        public void Dispose_DestructorRecordsIntoABuffer_DropsTheRecord()
        {
            var world = global::StarEcs.Ecs.CreateWorld<RecordWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<RecordWorld>();
            var plain = global::StarEcs.Ecs.Spawn<RecordWorld, PlainArchetype>();
            var recorded = false;
            Destructors.Spawn<RecordWorld>((_, _) =>
            {
                buffer.Destroy(plain);
                recorded = true;
            });

            world.Dispose();

            Assert.IsTrue(recorded);
            buffer.Dispose();
        }

        [TestMethod]
        public void Dispose_OneDestructorThrows_RunsTheRestReleasesTheWorldAndRethrows()
        {
            var world = global::StarEcs.Ecs.CreateWorld<OneFailureWorld>();
            var log = new DestroyLog();
            Destructors.Spawn(Destructors.ThrowOnce<OneFailureWorld>());
            Destructors.Spawn(log.Record<OneFailureWorld>("survivor"));

            Assert.ThrowsExactly<DestructorFailure>(world.Dispose);

            CollectionAssert.AreEqual(new[] { "survivor" }, log.Calls);
            using var recreated = global::StarEcs.Ecs.CreateWorld<OneFailureWorld>();
        }

        [TestMethod]
        public void Dispose_SeveralDestructorsThrow_ThrowsAnAggregateOfAll()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ManyFailuresWorld>();
            Destructors.Spawn(Destructors.ThrowOnce<ManyFailuresWorld>());
            Destructors.Spawn(Destructors.ThrowOnce<ManyFailuresWorld>());

            var failure = Assert.ThrowsExactly<AggregateException>(world.Dispose);

            Assert.HasCount(2, failure.InnerExceptions);
            Assert.IsTrue(failure.InnerExceptions.All(inner => inner is DestructorFailure));
            using var recreated = global::StarEcs.Ecs.CreateWorld<ManyFailuresWorld>();
        }

        [TestMethod]
        public void Dispose_DestructorSpawnsDirectly_Throws()
        {
            var world = global::StarEcs.Ecs.CreateWorld<SpawnGuardWorld>();
            var checkedGuard = false;
            Destructors.Spawn<SpawnGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<SpawnGuardWorld, PlainArchetype>());
                checkedGuard = true;
            });

            world.Dispose();

            Assert.IsTrue(checkedGuard);
        }

        [TestMethod]
        public void Dispose_InsideOneOfItsDestructors_ThrowsAndLeavesTheWorldDisposable()
        {
            var world = global::StarEcs.Ecs.CreateWorld<NestedWorld>();
            var checkedGuard = false;
            var entity = Destructors.Spawn<NestedWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(world.Dispose);
                checkedGuard = true;
            });

            global::StarEcs.Ecs.Destroy(entity);
            world.Dispose();

            Assert.IsTrue(checkedGuard);
            using var recreated = global::StarEcs.Ecs.CreateWorld<NestedWorld>();
        }

        private readonly struct LiveWorld : IWorld;

        private readonly struct NestedWorld : IWorld;

        private readonly struct QueueWorld : IWorld;

        private readonly struct PlainWorld : IWorld;

        private readonly struct RecordWorld : IWorld;

        private readonly struct OneFailureWorld : IWorld;

        private readonly struct ManyFailuresWorld : IWorld;

        private readonly struct SpawnGuardWorld : IWorld;
    }
}
