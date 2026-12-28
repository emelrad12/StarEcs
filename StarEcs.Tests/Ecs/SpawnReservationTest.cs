using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Direct spawns: reserve, write and commit. Each test uses its own world.</summary>
public sealed class SpawnReservationTest
{
    [TestClass]
    public sealed class Reserve
    {
        [TestMethod]
        public void Reserve_BeforeCommit_EntityIsNotAliveAndNotCounted()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OpenWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<OpenWorld, PlainArchetype>();

            Assert.IsFalse(reservation.Entity.IsAlive);
            Assert.AreEqual(0, ArchetypeState<OpenWorld, PlainArchetype>.ActiveCount);
            Assert.AreEqual(0u, ArchetypeState<OpenWorld, PlainArchetype>.Generations[reservation.Entity.Slot]);
            reservation.Commit();
        }

        [TestMethod]
        public void Reserve_InactiveWorld_Throws() =>
            Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<InactiveWorld, PlainArchetype>().Commit());

        [TestMethod]
        public void Reserve_NestedReservations_ChildCommitsFirstAndBothKeepTheirHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NestedWorld>();
            var parent = global::StarEcs.Ecs.Spawn<NestedWorld, DestructibleArchetype>();
            var reservation = global::StarEcs.Ecs.Spawn<NestedWorld, PlainArchetype>();
            reservation.Get<DestructorPayload>().Value = parent.Entity.Slot + 100;
            var child = reservation.Commit();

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
            var reservation = global::StarEcs.Ecs.Spawn<WrittenWorld, DestructibleArchetype>();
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
            var reservation = global::StarEcs.Ecs.Spawn<TwiceWorld, PlainArchetype>();
            var entity = reservation.Commit();

            Assert.AreEqual(typeof(InvalidOperationException), CommitCatching(reservation)?.GetType());
            Assert.IsTrue(entity.IsAlive);
        }

        [TestMethod]
        public void Commit_AgainAfterTheEntityWasDestroyed_ThrowsAndLeavesTheSlotFree()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestroyedWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<DestroyedWorld, PlainArchetype>();
            global::StarEcs.Ecs.Destroy(reservation.Commit());

            Assert.AreEqual(typeof(InvalidOperationException), CommitCatching(reservation)?.GetType());
            Assert.IsFalse(reservation.Entity.IsAlive);
            Assert.AreEqual(1, ArchetypeState<DestroyedWorld, PlainArchetype>.FreeSlotCount);
        }

        [TestMethod]
        public void Commit_AgainAfterTheSlotWasReservedAgain_ThrowsAndLeavesTheNewReservationOpen()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReservedAgainWorld>();
            var first = global::StarEcs.Ecs.Spawn<ReservedAgainWorld, PlainArchetype>();
            global::StarEcs.Ecs.Destroy(first.Commit());
            var second = global::StarEcs.Ecs.Spawn<ReservedAgainWorld, PlainArchetype>();

            Assert.AreEqual(typeof(InvalidOperationException), CommitCatching(first)?.GetType());
            Assert.AreEqual(first.Entity.Slot, second.Entity.Slot);
            Assert.IsTrue(second.Commit().IsAlive);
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

        private readonly struct DestroyedWorld : IWorld;

        private readonly struct ReservedAgainWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public sealed class WorldDisposal
    {
        [TestMethod]
        public void Dispose_WorldWithAReservationNeverCommitted_DisposesAndRetiresTheReservedSlot()
        {
            var world = global::StarEcs.Ecs.CreateWorld<RetiredWorld>();
#pragma warning disable SECS023 // Disposing a world has to cope with a reservation that the analyzer could not see being left open, so this one is left open.
            var slot = global::StarEcs.Ecs.Spawn<RetiredWorld, PlainArchetype>().Entity.Slot;
#pragma warning restore SECS023
            world.Dispose();

            using var recreated = global::StarEcs.Ecs.CreateWorld<RetiredWorld>();
            var next = global::StarEcs.Ecs.Spawn<RetiredWorld, PlainArchetype>().Commit();

            Assert.AreNotEqual(slot, next.Slot);
        }

        private readonly struct RetiredWorld : IWorld;
    }
}
