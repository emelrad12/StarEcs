using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

public sealed partial class ArchetypeStorageTest
{
    [TestClass]
    public sealed class Lifetime
    {
        [TestMethod]
        public void Distinct_world_markers_have_isolated_closed_static_state()
        {
            using var firstWorld = global::StarEcs.Ecs.CreateWorld<FirstIsolatedWorld>();
            using var secondWorld = global::StarEcs.Ecs.CreateWorld<SecondIsolatedWorld>();
            global::StarEcs.Ecs.Spawn<FirstIsolatedWorld, StorageArchetype>().Commit();

            Assert.AreEqual(1, ArchetypeState<FirstIsolatedWorld, StorageArchetype>.ActiveCount);
            Assert.AreEqual(0, ArchetypeState<SecondIsolatedWorld, StorageArchetype>.ActiveCount);
            Assert.HasCount(256, ComponentArray<FirstIsolatedWorld, StorageArchetype, ScalarComponent>.Items);
            Assert.IsEmpty(ComponentArray<SecondIsolatedWorld, StorageArchetype, ScalarComponent>.Items);
        }

        [TestMethod]
        public void World_disposal_clears_storage_and_allows_the_marker_to_be_recreated()
        {
            Entity<RecreatedWorld, StorageArchetype> oldEntity;
            using (var world = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>())
            {
                oldEntity = global::StarEcs.Ecs.Spawn<RecreatedWorld, StorageArchetype>().Commit();
            }

            Assert.AreEqual(0, ArchetypeState<RecreatedWorld, StorageArchetype>.ActiveCount);
            Assert.AreEqual(0, ArchetypeState<RecreatedWorld, StorageArchetype>.UsedLength);
            Assert.IsEmpty(ArchetypeState<RecreatedWorld, StorageArchetype>.Generations);
            Assert.IsEmpty(ComponentArray<RecreatedWorld, StorageArchetype, ScalarComponent>.Items);

            using var recreated = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
            var entity = global::StarEcs.Ecs.Spawn<RecreatedWorld, StorageArchetype>().Commit();
            Assert.AreEqual(0, entity.Slot);
            Assert.IsFalse(oldEntity.IsAlive);
            Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(oldEntity));
            Assert.IsTrue(entity.IsAlive);
            Assert.AreEqual(2u, entity.Generation);
        }

        [TestMethod]
        public void Generation_history_survives_a_smaller_intermediate_world()
        {
            var oldEntities = new Entity<HistoryWorld, StorageArchetype>[18];
            using (var world = global::StarEcs.Ecs.CreateWorld<HistoryWorld>())
            {
                for (var index = 0; index < oldEntities.Length; index++)
                {
                    oldEntities[index] = global::StarEcs.Ecs.Spawn<HistoryWorld, StorageArchetype>().Commit();
                }

                global::StarEcs.Ecs.Destroy(oldEntities[0]);
                oldEntities[0] = global::StarEcs.Ecs.Spawn<HistoryWorld, StorageArchetype>().Commit();
                global::StarEcs.Ecs.Destroy(oldEntities[17]);
            }

            using (var smallerWorld = global::StarEcs.Ecs.CreateWorld<HistoryWorld>())
            {
                var entity = global::StarEcs.Ecs.Spawn<HistoryWorld, StorageArchetype>().Commit();
                Assert.AreEqual(3u, entity.Generation);
            }

            using var recreated = global::StarEcs.Ecs.CreateWorld<HistoryWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<HistoryWorld>();
            var pending = new PendingEntity<HistoryWorld, StorageArchetype>[18];
            for (var index = 0; index < pending.Length; index++)
            {
                buffer.Spawn<StorageArchetype>().Commit(out pending[index]);
            }

            buffer.Replay();
            for (var index = 0; index < pending.Length; index++)
            {
                var entity = pending[index].Resolve();
                Assert.AreEqual(index, entity.Slot);
                Assert.AreEqual(index == 0 ? 4u : 2u, entity.Generation);
                Assert.IsFalse(oldEntities[index].IsAlive);
                Assert.IsTrue(entity.IsAlive);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Retired_slots_remain_retired_after_world_recreation(bool buffered)
        {
            if (buffered)
            {
                VerifyRetiredSlots<BufferedRetirementWorld>(buffered);
            }
            else
            {
                VerifyRetiredSlots<DirectRetirementWorld>(buffered);
            }
        }

        private static void VerifyRetiredSlots<TWorld>(bool buffered) where TWorld : struct, IWorld
        {
            using (var world = global::StarEcs.Ecs.CreateWorld<TWorld>())
            {
                for (var index = 0; index < 17; index++)
                {
                    var entity = global::StarEcs.Ecs.Spawn<TWorld, StorageArchetype>().Commit();
                    ArchetypeState<TWorld, StorageArchetype>.Generations[entity.Slot] = uint.MaxValue;
                    if (index % 2 == 0)
                    {
                        global::StarEcs.Ecs.Destroy(new Entity<TWorld, StorageArchetype>(entity.Slot, uint.MaxValue));
                    }
                }
            }

            using var recreated = global::StarEcs.Ecs.CreateWorld<TWorld>();
            Entity<TWorld, StorageArchetype> first;
            if (buffered)
            {
                global::StarEcs.Ecs.SpawnBuffered<TWorld, StorageArchetype>().Commit(out var pending);
                global::StarEcs.Ecs.Replay<TWorld>();
                first = pending.Resolve();
            }
            else
            {
                first = global::StarEcs.Ecs.Spawn<TWorld, StorageArchetype>().Commit();
            }

            Assert.AreEqual(17, first.Slot);
            Assert.AreEqual(1u, first.Generation);
            Assert.IsTrue(first.IsAlive);
            Assert.AreEqual(1, ArchetypeState<TWorld, StorageArchetype>.ActiveCount);
            Assert.AreEqual(18, ArchetypeState<TWorld, StorageArchetype>.UsedLength);
        }

        private readonly struct FirstIsolatedWorld : IWorld;

        private readonly struct SecondIsolatedWorld : IWorld;

        private readonly struct RecreatedWorld : IWorld;

        private readonly struct HistoryWorld : IWorld;

        private readonly struct DirectRetirementWorld : IWorld;

        private readonly struct BufferedRetirementWorld : IWorld;
    }
}
