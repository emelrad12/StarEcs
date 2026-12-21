using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

/// <summary>Destroying entities whose components have destructors (component destructor spec), split across files by method.</summary>
[TestClass]
public sealed partial class EcsTest
{
    [TestClass]
    public sealed class Destroy
    {
        [TestMethod]
        public void Destroy_EntityWithDestructors_CallsEachDestructorOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CallsWorld>();
            var log = new DestroyLog();
            var entity = Destructors.Spawn(log.Record<CallsWorld>("first"), log.Record<CallsWorld>("second"));

            global::StarEcs.Ecs.Destroy(entity);

            CollectionAssert.AreEquivalent(new[] { "first", "second" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_EntityWithDestructors_PassesTheDestroyedEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<HandleWorld>();
            Entity<HandleWorld> received = default;
            var entity = Destructors.Spawn<HandleWorld>((destroyed, _) => received = destroyed);

            global::StarEcs.Ecs.Destroy(entity);

            Assert.AreEqual<Entity<HandleWorld>>(entity, received);
        }

        [TestMethod]
        public void Destroy_DuringItsDestructors_EntityIsAliveAndReadable()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReadableWorld>();
            var alive = false;
            var payload = 0;
            var entity = Destructors.Spawn<ReadableWorld>(
                (destroyed, _) =>
                {
                    alive = destroyed.IsAlive;
                    payload = destroyed.Get<DestructorPayload>().Value;
                },
                payload: 7);

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsTrue(alive);
            Assert.AreEqual(7, payload);
        }

        [TestMethod]
        public void Destroy_EntityWithDestructors_ResetsAndFreesItsSlotAfterwards()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FreedWorld>();
            var log = new DestroyLog();
            var entity = Destructors.Spawn(log.Record<FreedWorld>("first"), payload: 7);

            global::StarEcs.Ecs.Destroy(entity);
            var reused = global::StarEcs.Ecs.Spawn<FreedWorld, DestructibleArchetype>().Commit();

            Assert.HasCount(1, log.Calls);
            Assert.IsFalse(entity.IsAlive);
            Assert.AreEqual(entity.Slot, reused.Slot);
            Assert.AreEqual(0, reused.Get<DestructorPayload>().Value);
        }

        [TestMethod]
        public void Destroy_EntityWithoutDestructors_FreesItsSlotAsBefore()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<PlainWorld>();
            var plain = global::StarEcs.Ecs.Spawn<PlainWorld, PlainArchetype>().Commit();
            plain.Get<DestructorPayload>().Value = 7;

            global::StarEcs.Ecs.Destroy(plain);
            var reused = global::StarEcs.Ecs.Spawn<PlainWorld, PlainArchetype>().Commit();

            Assert.IsFalse(plain.IsAlive);
            Assert.AreEqual(plain.Slot, reused.Slot);
            Assert.AreEqual(plain.Generation + 1, reused.Generation);
            Assert.AreEqual(0, reused.Get<DestructorPayload>().Value);
        }

        [TestMethod]
        public void Destroy_DestructorQueuesAnotherEntity_DestroysItBeforeReturning()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<QueueWorld>();
            var log = new DestroyLog();
            var queued = Destructors.Spawn(log.Record<QueueWorld>("queued"));
            var target = Destructors.Spawn(Destructors.Queue<QueueWorld>(queued));

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsFalse(queued.IsAlive);
            CollectionAssert.AreEqual(new[] { "queued" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_QueueChain_DestroysEveryLink()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ChainWorld>();
            var log = new DestroyLog();
            var last = Destructors.Spawn(log.Record<ChainWorld>("last"));
            var middle = Destructors.Spawn(log.Record("middle", Destructors.Queue<ChainWorld>(last)));
            var first = Destructors.Spawn(log.Record("first", Destructors.Queue<ChainWorld>(middle)));

            global::StarEcs.Ecs.Destroy(first);

            CollectionAssert.AreEqual(new[] { "first", "middle", "last" }, log.Calls);
            Assert.IsFalse(middle.IsAlive);
            Assert.IsFalse(last.IsAlive);
        }

        [TestMethod]
        public void Destroy_QueueCycle_DestroysEachEntityOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CycleWorld>();
            var log = new DestroyLog();
            Entity<CycleWorld, DestructibleArchetype> first = default;
            var second = Destructors.Spawn(log.Record<CycleWorld>("second", (_, context) => context.Destroy(first)));
            first = Destructors.Spawn(log.Record("first", Destructors.Queue<CycleWorld>(second)));

            global::StarEcs.Ecs.Destroy(first);

            CollectionAssert.AreEqual(new[] { "first", "second" }, log.Calls);
            Assert.IsFalse(second.IsAlive);
        }

        [TestMethod]
        public void Destroy_QueuedEntities_RunAfterTheTargetInQueueOrder()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FifoWorld>();
            var log = new DestroyLog();
            var late = Destructors.Spawn(log.Record<FifoWorld>("late"));
            var early = Destructors.Spawn(log.Record("early", Destructors.Queue<FifoWorld>(late)));
            var sibling = Destructors.Spawn(log.Record<FifoWorld>("sibling"));
            var target = Destructors.Spawn(log.Record("target", Destructors.Queue<FifoWorld>(early, sibling)));

            global::StarEcs.Ecs.Destroy(target);

            CollectionAssert.AreEqual(new[] { "target", "early", "sibling", "late" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_DestructorSpawnsDirectly_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SpawnGuardWorld>();
            var checkedGuard = false;
            var entity = Destructors.Spawn<SpawnGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<SpawnGuardWorld, PlainArchetype>().Commit());
                checkedGuard = true;
            });

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsTrue(checkedGuard);
        }

        [TestMethod]
        public void Destroy_DestructorDestroysDirectly_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestroyGuardWorld>();
            var other = global::StarEcs.Ecs.Spawn<DestroyGuardWorld, PlainArchetype>().Commit();
            var checkedGuard = false;
            var entity = Destructors.Spawn<DestroyGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Destroy(other));
                checkedGuard = true;
            });

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsTrue(checkedGuard);
            Assert.IsTrue(other.IsAlive);
        }

        [TestMethod]
        public void Destroy_DestructorCallsEcsReplay_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EcsReplayGuardWorld>();
            var checkedGuard = false;
            var entity = Destructors.Spawn<EcsReplayGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(global::StarEcs.Ecs.Replay<EcsReplayGuardWorld>);
                checkedGuard = true;
            });

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsTrue(checkedGuard);
        }

        [TestMethod]
        public void Destroy_DestructorCallsBufferReplay_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<BufferReplayGuardWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<BufferReplayGuardWorld>();
            var checkedGuard = false;
            var entity = Destructors.Spawn<BufferReplayGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(buffer.Replay);
                checkedGuard = true;
            });

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsTrue(checkedGuard);
        }

        [TestMethod]
        public void Destroy_DestructorRecordsIntoABuffer_TheRecordReplaysLater()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RecordWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<RecordWorld>();
            var other = global::StarEcs.Ecs.Spawn<RecordWorld, PlainArchetype>().Commit();
            var entity = Destructors.Spawn<RecordWorld>((_, _) => buffer.Destroy(other));

            global::StarEcs.Ecs.Destroy(entity);
            var aliveBeforeReplay = other.IsAlive;
            buffer.Replay();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(other.IsAlive);
        }

        [TestMethod]
        public void Destroy_DestructorChangesAnotherWorldDirectly_Succeeds()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GuardedWorld>();
            using var otherWorld = global::StarEcs.Ecs.CreateWorld<UnguardedWorld>();
            Entity<UnguardedWorld, PlainArchetype> spawned = default;
            var entity = Destructors.Spawn<GuardedWorld>((_, _) => spawned = global::StarEcs.Ecs.Spawn<UnguardedWorld, PlainArchetype>().Commit());

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsTrue(spawned.IsAlive);
        }

        [TestMethod]
        public void Destroy_DestructorThrows_PropagatesTheException()
        {
            using var world = OffPathWorld.Create<ThrowingWorld>();
            var entity = Destructors.Spawn(Destructors.ThrowOnce<ThrowingWorld>());

            Assert.ThrowsExactly<DestructorFailure>(() => global::StarEcs.Ecs.Destroy(entity));
        }

        [TestMethod]
        public void Destroy_WorldEntity_DestroysItAndRunsItsDestructors()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntypedWorld>();
            var log = new DestroyLog();
            Entity<UntypedWorld> entity = Destructors.Spawn(log.Record<UntypedWorld>("first"));

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsFalse(entity.IsAlive);
            CollectionAssert.AreEqual(new[] { "first" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_DeadWorldEntity_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DeadUntypedWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DeadUntypedWorld, PlainArchetype>().Commit();
            Entity<DeadUntypedWorld> entity = plain;
            global::StarEcs.Ecs.Destroy(plain);

            Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(entity));
        }

        [TestMethod]
        public void Destroy_DefaultWorldEntity_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultUntypedWorld>();

            Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(default(Entity<DefaultUntypedWorld>)));
        }

        [TestMethod]
        public void Destroy_PlainEntity_DestroysItAndRunsItsDestructors()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<PlainHandleWorld>();
            var log = new DestroyLog();
            Entity entity = Destructors.Spawn(log.Record<PlainHandleWorld>("first"));

            global::StarEcs.Ecs.Destroy(entity);

            Assert.IsFalse(entity.IsAlive);
            CollectionAssert.AreEqual(new[] { "first" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_DeadPlainEntity_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DeadPlainHandleWorld>();
            var typed = global::StarEcs.Ecs.Spawn<DeadPlainHandleWorld, PlainArchetype>().Commit();
            Entity entity = typed;
            global::StarEcs.Ecs.Destroy(typed);

            Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(entity));
        }

        [TestMethod]
        public void Destroy_DefaultPlainEntity_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultPlainHandleWorld>();

            Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(default(Entity)));
        }

        private readonly struct CallsWorld : IWorld;

        private readonly struct HandleWorld : IWorld;

        private readonly struct ReadableWorld : IWorld;

        private readonly struct FreedWorld : IWorld;

        private readonly struct PlainWorld : IWorld;

        private readonly struct QueueWorld : IWorld;

        private readonly struct ChainWorld : IWorld;

        private readonly struct CycleWorld : IWorld;

        private readonly struct FifoWorld : IWorld;

        private readonly struct SpawnGuardWorld : IWorld;

        private readonly struct DestroyGuardWorld : IWorld;

        private readonly struct EcsReplayGuardWorld : IWorld;

        private readonly struct BufferReplayGuardWorld : IWorld;

        private readonly struct RecordWorld : IWorld;

        private readonly struct GuardedWorld : IWorld;

        private readonly struct UnguardedWorld : IWorld;

        private readonly struct ThrowingWorld : IWorld;

        private readonly struct UntypedWorld : IWorld;

        private readonly struct DeadUntypedWorld : IWorld;

        private readonly struct DefaultUntypedWorld : IWorld;

        private readonly struct PlainHandleWorld : IWorld;

        private readonly struct DeadPlainHandleWorld : IWorld;

        private readonly struct DefaultPlainHandleWorld : IWorld;
    }
}
