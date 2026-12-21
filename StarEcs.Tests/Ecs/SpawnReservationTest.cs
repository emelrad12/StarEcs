using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Direct spawns: reserve, write, commit and abort. Each test uses its own world.</summary>
[TestClass]
public sealed class SpawnReservationTest
{
    [TestClass]
    public sealed class Reserve
    {
        [TestMethod]
        public void Reserve_BeforeCommit_EntityIsNotAliveAndNotCounted()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OpenWorld>();
            using var reservation = global::StarEcs.Ecs.Spawn<OpenWorld, PlainArchetype>();

            Assert.IsFalse(reservation.Entity.IsAlive);
            Assert.AreEqual(0, ArchetypeState<OpenWorld, PlainArchetype>.ActiveCount);
            Assert.AreEqual(0u, ArchetypeState<OpenWorld, PlainArchetype>.Generations[reservation.Entity.Slot]);
        }

        [TestMethod]
        public void Reserve_InactiveWorld_Throws() =>
            Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<InactiveWorld, PlainArchetype>().Commit());

        [TestMethod]
        public void Reserve_NestedReservations_ChildCommitsFirstAndBothKeepTheirHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NestedWorld>();
            using var parent = global::StarEcs.Ecs.Spawn<NestedWorld, DestructibleArchetype>();
            Entity<NestedWorld, PlainArchetype> child;
            using (var reservation = global::StarEcs.Ecs.Spawn<NestedWorld, PlainArchetype>())
            {
                reservation.Get<DestructorPayload>().Value = parent.Entity.Slot + 100;
                child = reservation.Commit();
            }

            parent.Get<DestructorPayload>().Value = child.Slot;
            var committed = parent.Commit();

            Assert.AreEqual(parent.Entity, committed);
            Assert.IsTrue(child.IsAlive);
            Assert.AreEqual(committed.Slot + 100, child.Get<DestructorPayload>().Value);
        }

        private readonly struct OpenWorld : IWorld;

        private readonly struct InactiveWorld : IWorld;

        private readonly struct NestedWorld : IWorld;
    }

    [TestClass]
    public sealed class Commit
    {
        [TestMethod]
        public void Commit_WrittenValuesAndTags_ReturnsALiveEntityThatHasThem()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WrittenWorld>();
            using var reservation = global::StarEcs.Ecs.Spawn<WrittenWorld, DestructibleArchetype>();
            reservation.Get<DestructorPayload>().Value = 7;
            reservation.SetTag<DestructibleMarked>();

            var entity = reservation.Commit();

            Assert.IsTrue(entity.IsAlive);
            Assert.AreEqual(reservation.Entity, entity);
            Assert.AreEqual(7, entity.Read<DestructorPayload>().Value);
            Assert.IsTrue(entity.HasTag<DestructibleMarked>());
            Assert.AreEqual(1, ArchetypeState<WrittenWorld, DestructibleArchetype>.ActiveCount);
        }

        [TestMethod]
        public void Commit_Twice_ThrowsAndKeepsTheEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TwiceWorld>();
            using var reservation = global::StarEcs.Ecs.Spawn<TwiceWorld, PlainArchetype>();
            var entity = reservation.Commit();

            Assert.AreEqual(typeof(InvalidOperationException), CommitCatching(reservation)?.GetType());
            Assert.IsTrue(entity.IsAlive);
        }

        [TestMethod]
        public void Commit_AfterAbort_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<AbortedWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<AbortedWorld, PlainArchetype>();
            reservation.Dispose();

            Assert.AreEqual(typeof(InvalidOperationException), CommitCatching(reservation)?.GetType());
        }

        [TestMethod]
        public void Commit_DefaultReservation_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => default(SpawnReservation<DefaultWorld, PlainArchetype>).Commit());
        }

        /// <summary>What committing the reservation throws, or null. A lambda cannot capture a ref struct, so the assertion cannot take a delegate.</summary>
        private static Exception? CommitCatching<TWorld, TArchetype>(in SpawnReservation<TWorld, TArchetype> reservation)
            where TWorld : struct, IWorld where TArchetype : struct, IArchetype
        {
            try
            {
                reservation.Commit();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        private readonly struct WrittenWorld : IWorld;

        private readonly struct TwiceWorld : IWorld;

        private readonly struct AbortedWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public sealed class Abort
    {
        [TestMethod]
        public void Dispose_OpenReservation_ResetsTheSlotAndFreesItWithTheNextGeneration()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ResetWorld>();
            Entity<ResetWorld, DestructibleArchetype> aborted;
            using (var reservation = global::StarEcs.Ecs.Spawn<ResetWorld, DestructibleArchetype>())
            {
                reservation.Get<DestructorPayload>().Value = 9;
                reservation.SetTag<DestructibleMarked>();
                aborted = reservation.Entity;
            }

            var reused = global::StarEcs.Ecs.Spawn<ResetWorld, DestructibleArchetype>().Commit();

            Assert.AreEqual(aborted.Slot, reused.Slot);
            Assert.AreEqual(aborted.Generation + 1, reused.Generation);
            Assert.AreEqual(0, reused.Read<DestructorPayload>().Value);
            Assert.IsFalse(reused.HasTag<DestructibleMarked>());
            Assert.IsFalse(aborted.IsAlive);
        }

        [TestMethod]
        public void Dispose_AfterCommit_DoesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CommittedWorld>();
            Entity<CommittedWorld, PlainArchetype> entity;
            using (var reservation = global::StarEcs.Ecs.Spawn<CommittedWorld, PlainArchetype>())
            {
                entity = reservation.Commit();
            }

            Assert.IsTrue(entity.IsAlive);
        }

        [TestMethod]
        public void Dispose_ExceptionWhileWriting_LeavesNoEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ThrowingWriterWorld>();

            Assert.ThrowsExactly<HookFailure>(WriteAndThrow);

            Assert.AreEqual(0, ArchetypeState<ThrowingWriterWorld, PlainArchetype>.ActiveCount);
            Assert.AreEqual(0, ArchetypeState<ThrowingWriterWorld, PlainArchetype>.OpenReservations);
        }

        [TestMethod]
        public void Dispose_GenerationThatWouldWrap_RetiresTheSlot()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WrapWorld>();
            var first = global::StarEcs.Ecs.Spawn<WrapWorld, PlainArchetype>().Commit();
            global::StarEcs.Ecs.Destroy(first);
            ArchetypeState<WrapWorld, PlainArchetype>.FreeSlots[0] = new FreeSlot(first.Slot, uint.MaxValue);

            global::StarEcs.Ecs.Spawn<WrapWorld, PlainArchetype>().Dispose();
            var next = global::StarEcs.Ecs.Spawn<WrapWorld, PlainArchetype>().Commit();

            Assert.AreNotEqual(first.Slot, next.Slot);
            Assert.AreEqual(0, ArchetypeState<WrapWorld, PlainArchetype>.FreeSlotCount);
        }

        private static void WriteAndThrow()
        {
            using var reservation = global::StarEcs.Ecs.Spawn<ThrowingWriterWorld, PlainArchetype>();
            reservation.Get<DestructorPayload>().Value = 1;
            throw new HookFailure();
        }

        private readonly struct ResetWorld : IWorld;

        private readonly struct CommittedWorld : IWorld;

        private readonly struct ThrowingWriterWorld : IWorld;

        private readonly struct WrapWorld : IWorld;
    }

    [TestClass]
    public sealed class WorldDisposal
    {
        [TestMethod]
        public void Dispose_WorldWithAnOpenReservation_FaultsReleasesAndThrows()
        {
            var world = global::StarEcs.Ecs.CreateWorld<LeakedWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<LeakedWorld, PlainArchetype>();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(world.Dispose);

            StringAssert.Contains(failure.Message, "1 spawn reservation(s) open");
            reservation.Dispose();
            using var recreated = global::StarEcs.Ecs.CreateWorld<LeakedWorld>();
            Assert.AreEqual(0, ArchetypeState<LeakedWorld, PlainArchetype>.OpenReservations);
            Assert.IsTrue(global::StarEcs.Ecs.Spawn<LeakedWorld, PlainArchetype>().Commit().IsAlive);
        }

        [TestMethod]
        public void Dispose_WorldWithAnOpenReservation_RetiresTheReservedSlot()
        {
            var world = global::StarEcs.Ecs.CreateWorld<RetiredWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<RetiredWorld, PlainArchetype>();
            var slot = reservation.Entity.Slot;
            Assert.ThrowsExactly<InvalidOperationException>(world.Dispose);

            using var recreated = global::StarEcs.Ecs.CreateWorld<RetiredWorld>();
            var next = global::StarEcs.Ecs.Spawn<RetiredWorld, PlainArchetype>().Commit();

            Assert.AreNotEqual(slot, next.Slot);
        }

        private readonly struct LeakedWorld : IWorld;

        private readonly struct RetiredWorld : IWorld;
    }
}
