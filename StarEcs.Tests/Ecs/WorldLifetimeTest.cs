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
            var plain = global::StarEcs.Ecs.Spawn<PlainWorld, PlainArchetype>().Commit();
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
            var plain = global::StarEcs.Ecs.Spawn<RecordWorld, PlainArchetype>().Commit();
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
        public void Dispose_OneDestructorThrows_RunsNoFurtherDestructorsReleasesTheWorldAndRethrows()
        {
            var world = global::StarEcs.Ecs.CreateWorld<OneFailureWorld>();
            var log = new DestroyLog();
            Destructors.Spawn(Destructors.ThrowOnce<OneFailureWorld>());
            Destructors.Spawn(log.Record<OneFailureWorld>("after"));

            Assert.ThrowsExactly<DestructorFailure>(world.Dispose);

            Assert.IsEmpty(log.Calls);
            using var recreated = global::StarEcs.Ecs.CreateWorld<OneFailureWorld>();
        }

        [TestMethod]
        public void Dispose_SeveralDestructorsWouldThrow_ThrowsTheFirstAndRunsNoMore()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ManyFailuresWorld>();
            var first = Destructors.ThrowOnce<ManyFailuresWorld>();
            var second = 0;
            Destructors.Spawn(first);
            Destructors.Spawn<ManyFailuresWorld>((_, _) =>
            {
                second++;
                throw new DestructorFailure();
            });

            Assert.ThrowsExactly<DestructorFailure>(world.Dispose);

            Assert.AreEqual(0, second);
            using var recreated = global::StarEcs.Ecs.CreateWorld<ManyFailuresWorld>();
        }

        [TestMethod]
        public void Dispose_FaultedByADestructor_ReleasesWithoutRunningDestructorsOrThrowing()
        {
            var world = global::StarEcs.Ecs.CreateWorld<FaultedDestructorWorld>();
            var log = new DestroyLog();
            var failing = Destructors.Spawn(Destructors.ThrowOnce<FaultedDestructorWorld>());
            Destructors.Spawn(log.Record<FaultedDestructorWorld>("live"));
            Assert.ThrowsExactly<DestructorFailure>(() => global::StarEcs.Ecs.Destroy(failing));

            world.Dispose();

            Assert.IsEmpty(log.Calls);
            using var recreated = global::StarEcs.Ecs.CreateWorld<FaultedDestructorWorld>();
        }

        [TestMethod]
        public void Dispose_DestructorSpawnsDirectly_Throws()
        {
            var world = global::StarEcs.Ecs.CreateWorld<SpawnGuardWorld>();
            var checkedGuard = false;
            Destructors.Spawn<SpawnGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<SpawnGuardWorld, PlainArchetype>().Commit());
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

        private readonly struct FaultedDestructorWorld : IWorld;

        private readonly struct NestedWorld : IWorld;

        private readonly struct QueueWorld : IWorld;

        private readonly struct PlainWorld : IWorld;

        private readonly struct RecordWorld : IWorld;

        private readonly struct OneFailureWorld : IWorld;

        private readonly struct ManyFailuresWorld : IWorld;

        private readonly struct SpawnGuardWorld : IWorld;
    }
}
