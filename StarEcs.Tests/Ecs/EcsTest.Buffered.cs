using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public sealed partial class EcsTest
{
    [TestClass]
    public sealed class DestroyBuffered
    {
        [TestMethod]
        public void DestroyBuffered_WorldEntity_DestroysItOnReplayAndRunsItsDestructors()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntypedWorld>();
            var log = new DestroyLog();
            Entity<UntypedWorld> entity = Destructors.Spawn(log.Record<UntypedWorld>("first"));

            global::StarEcs.Ecs.DestroyBuffered(entity);
            var aliveBeforeReplay = entity.IsAlive;
            global::StarEcs.Ecs.Replay<UntypedWorld>();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(entity.IsAlive);
            CollectionAssert.AreEqual(new[] { "first" }, log.Calls);
        }

        [TestMethod]
        public void DestroyBuffered_PlainEntity_DestroysItOnReplayAndRunsItsDestructors()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<PlainHandleWorld>();
            var log = new DestroyLog();
            Entity entity = Destructors.Spawn(log.Record<PlainHandleWorld>("first"));

            global::StarEcs.Ecs.DestroyBuffered(entity);
            var aliveBeforeReplay = entity.IsAlive;
            global::StarEcs.Ecs.Replay<PlainHandleWorld>();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(entity.IsAlive);
            CollectionAssert.AreEqual(new[] { "first" }, log.Calls);
        }

        private readonly struct UntypedWorld : IWorld;

        private readonly struct PlainHandleWorld : IWorld;
    }

    [TestClass]
    public sealed class Replay
    {
        [TestMethod]
        public void Replay_BufferedDestroy_RunsEachDestructorOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CallsWorld>();
            var log = new DestroyLog();
            var entity = Destructors.Spawn(log.Record<CallsWorld>("first"), log.Record<CallsWorld>("second"));

            global::StarEcs.Ecs.DestroyBuffered(entity);
            global::StarEcs.Ecs.Replay<CallsWorld>();

            Assert.IsFalse(entity.IsAlive);
            CollectionAssert.AreEquivalent(new[] { "first", "second" }, log.Calls);
        }

        [TestMethod]
        public void Replay_DestructorQueuesAnotherEntity_DestroysItBeforeReturning()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<QueueWorld>();
            var log = new DestroyLog();
            var queued = Destructors.Spawn(log.Record<QueueWorld>("queued"));
            var target = Destructors.Spawn(Destructors.Queue<QueueWorld>(queued));

            global::StarEcs.Ecs.DestroyBuffered(target);
            global::StarEcs.Ecs.Replay<QueueWorld>();

            Assert.IsFalse(queued.IsAlive);
            CollectionAssert.AreEqual(new[] { "queued" }, log.Calls);
        }

        [TestMethod]
        public void Replay_QueuedEntityAlsoDestroyedByALaterCommand_DestroysItOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OverlapWorld>();
            var log = new DestroyLog();
            var shared = Destructors.Spawn(log.Record<OverlapWorld>("shared"));
            var target = Destructors.Spawn(Destructors.Queue<OverlapWorld>(shared));

            global::StarEcs.Ecs.DestroyBuffered(target);
            global::StarEcs.Ecs.DestroyBuffered(shared);
            global::StarEcs.Ecs.Replay<OverlapWorld>();

            Assert.IsFalse(target.IsAlive);
            Assert.IsFalse(shared.IsAlive);
            CollectionAssert.AreEqual(new[] { "shared" }, log.Calls);
        }

        [TestMethod]
        public void Replay_QueuedDestroys_RunAfterEveryCommand()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OrderWorld>();
            var log = new DestroyLog();
            var queued = Destructors.Spawn(log.Record<OrderWorld>("queued"));
            var firstCommand = Destructors.Spawn(log.Record("first command", Destructors.Queue<OrderWorld>(queued)));
            var secondCommand = Destructors.Spawn(log.Record<OrderWorld>("second command"));

            global::StarEcs.Ecs.DestroyBuffered(firstCommand);
            global::StarEcs.Ecs.DestroyBuffered(secondCommand);
            global::StarEcs.Ecs.Replay<OrderWorld>();

            CollectionAssert.AreEqual(new[] { "first command", "second command", "queued" }, log.Calls);
        }

        [TestMethod]
        public void Replay_ManyQueuedDestroys_GrowFreeSlotCapacity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CapacityWorld>();
            var plains = new Entity<CapacityWorld>[40];
            for (var index = 0; index < plains.Length; index++)
            {
                plains[index] = global::StarEcs.Ecs.Spawn<CapacityWorld, PlainArchetype>().Commit();
            }

            var target = Destructors.Spawn(Destructors.Queue(plains));

            global::StarEcs.Ecs.DestroyBuffered(target);
            global::StarEcs.Ecs.Replay<CapacityWorld>();

            Assert.IsTrue(plains.All(plain => !plain.IsAlive));
            Assert.AreEqual(plains.Length, ArchetypeState<CapacityWorld, PlainArchetype>.FreeSlotCount);
        }

        [TestMethod]
        public void Replay_DestructorRecordsIntoTheReplayingBuffer_KeepsItForTheNextReplay()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RecordingWorld>();
            var entity = Destructors.Spawn<RecordingWorld>((_, _) => global::StarEcs.Ecs.SpawnBuffered<RecordingWorld, PlainArchetype>().Commit());

            // The spawn leaves room after it in this thread's commands, where the destructor's spawn must not land while the replay runs.
            global::StarEcs.Ecs.SpawnBuffered<RecordingWorld, PlainArchetype>().Commit();
            global::StarEcs.Ecs.DestroyBuffered(entity);
            global::StarEcs.Ecs.Replay<RecordingWorld>();
            var afterFirstReplay = ArchetypeState<RecordingWorld, PlainArchetype>.ActiveCount;
            global::StarEcs.Ecs.Replay<RecordingWorld>();

            Assert.AreEqual(1, afterFirstReplay);
            Assert.AreEqual(2, ArchetypeState<RecordingWorld, PlainArchetype>.ActiveCount);
        }

        [TestMethod]
        public void Replay_DestructorSpawnsDirectly_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SpawnGuardWorld>();
            var checkedGuard = false;
            var entity = Destructors.Spawn<SpawnGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<SpawnGuardWorld, PlainArchetype>().Commit());
                checkedGuard = true;
            });

            global::StarEcs.Ecs.DestroyBuffered(entity);
            global::StarEcs.Ecs.Replay<SpawnGuardWorld>();

            Assert.IsTrue(checkedGuard);
        }

        private readonly struct CallsWorld : IWorld;

        private readonly struct QueueWorld : IWorld;

        private readonly struct OverlapWorld : IWorld;

        private readonly struct OrderWorld : IWorld;

        private readonly struct CapacityWorld : IWorld;

        private readonly struct SpawnGuardWorld : IWorld;

        private readonly struct RecordingWorld : IWorld;
    }
}
