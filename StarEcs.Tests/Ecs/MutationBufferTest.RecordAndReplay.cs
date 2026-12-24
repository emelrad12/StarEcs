using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

public partial class MutationBufferTest
{
    [TestClass]
    public sealed class RecordAndReplay
    {
        private readonly struct ConcurrentWorld : IWorld;
        private readonly struct DefaultBufferFastPathWorld : IWorld;
        private readonly struct ConcurrentExplicitWorld : IWorld;
        private readonly struct FifoWorld : IWorld;
        private readonly struct MultiArchetypeWorld : IWorld;
        private readonly struct ValidationWorld : IWorld;
        private readonly struct StaleDestroyWorld : IWorld;
        private readonly struct OutsideDestroyWorld : IWorld;
        private readonly struct CapacityWorld : IWorld;
        private readonly struct ReuseWorld : IWorld;
        private readonly struct AlternatingWorld : IWorld;
        private readonly struct SteadyStateWorld : IWorld;
        private readonly struct TrackedFastPathWorld : IWorld;
        private readonly struct RetainedWorld : IWorld;
        private readonly struct IdBlockWorld : IWorld;

        /// <summary>
        /// Runs <paramref name="work"/> on a thread of its own and returns once it has started, so a timeout on the task measures the work alone. Tests run on
        /// thread-pool threads and keep the pool busy, so a pool task can wait seconds before it starts.
        /// </summary>
        private static Task<T> StartOnOwnThread<T>(Func<T> work)
        {
            var started = new TaskCompletionSource();
            var task = Task.Factory.StartNew(() =>
            {
                started.SetResult();
                return work();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.IsTrue(started.Task.Wait(TimeSpan.FromSeconds(5)), "The thread never started.");
            return task;
        }

        [TestMethod]
        public void Default_buffer_accepts_concurrent_independent_producers()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ConcurrentWorld>();

            Parallel.For(0, 256, _ => global::StarEcs.Ecs.SpawnBuffered<ConcurrentWorld, StorageArchetype>().Commit());
            global::StarEcs.Ecs.Replay<ConcurrentWorld>();

            Assert.AreEqual(256, ArchetypeState<ConcurrentWorld, StorageArchetype>.ActiveCount);
        }

        [TestMethod]
        public void Initialized_default_buffer_does_not_take_the_world_lock()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultBufferFastPathWorld>();
            var expected = WorldState<DefaultBufferFastPathWorld>.GetDefaultBuffer();
            var syncField = typeof(WorldState<DefaultBufferFastPathWorld>).GetField("Sync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var sync = (Lock)syncField.GetValue(null)!;

            using (sync.EnterScope())
            {
                var retrieval = StartOnOwnThread(WorldState<DefaultBufferFastPathWorld>.GetDefaultBuffer);
                Assert.IsTrue(retrieval.Wait(TimeSpan.FromSeconds(1), TestContext.CancellationToken), "An initialized default-buffer lookup waited for the world lock.");
                Assert.AreSame(expected, retrieval.Result);
            }
        }

        [TestMethod]
        public void Concurrent_producers_each_replay_in_their_own_recording_order()
        {
            const int producers = 8;
            const int spawnsPerProducer = 300;
            using var world = global::StarEcs.Ecs.CreateWorld<ConcurrentExplicitWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<ConcurrentExplicitWorld>();
            var receipts = Enumerable.Range(0, producers).Select(_ => new PendingEntity<ConcurrentExplicitWorld, StorageArchetype>[spawnsPerProducer]).ToArray();
            Parallel.For(0, producers, producer =>
            {
                for (var index = 0; index < spawnsPerProducer; index++)
                {
                    buffer.Spawn<StorageArchetype>().Commit(out receipts[producer][index]);
                }
            });

            buffer.Replay();

            // A fresh archetype hands out slots in replay order, so each producer's slots rise exactly when its commands replayed in its order.
            var slots = new HashSet<int>();
            foreach (var producerReceipts in receipts)
            {
                var previous = -1;
                foreach (var receipt in producerReceipts)
                {
                    var slot = receipt.Resolve().Slot;
                    Assert.IsGreaterThan(previous, slot);
                    Assert.IsTrue(slots.Add(slot));
                    previous = slot;
                }
            }

            Assert.HasCount(producers * spawnsPerProducer, slots);
        }

        [TestMethod]
        public void Producer_alternating_between_buffers_keeps_each_buffers_order()
        {
            const int spawnsPerBuffer = 100;
            using var world = global::StarEcs.Ecs.CreateWorld<AlternatingWorld>();
            var buffers = Enumerable.Range(0, 6).Select(_ => global::StarEcs.Ecs.CreateBuffer<AlternatingWorld>()).ToArray();
            try
            {
                var receipts = buffers.Select(_ => new PendingEntity<AlternatingWorld, StorageArchetype>[spawnsPerBuffer]).ToArray();
                for (var index = 0; index < spawnsPerBuffer; index++)
                {
                    for (var buffer = 0; buffer < buffers.Length; buffer++)
                    {
                        buffers[buffer].Spawn<StorageArchetype>().Commit(out receipts[buffer][index]);
                    }
                }

                for (var buffer = 0; buffer < buffers.Length; buffer++)
                {
                    buffers[buffer].Replay();
                    for (var index = 0; index < spawnsPerBuffer; index++)
                    {
                        Assert.AreEqual((buffer * spawnsPerBuffer) + index, receipts[buffer][index].Resolve().Slot);
                    }
                }
            }
            finally
            {
                foreach (var buffer in buffers)
                {
                    buffer.Dispose();
                }
            }
        }

        [TestMethod]
        public void Recording_after_a_replay_allocates_nothing()
        {
            const int spawns = 1_000;
            using var world = global::StarEcs.Ecs.CreateWorld<SteadyStateWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<SteadyStateWorld>();
            for (var index = 0; index < spawns; index++)
            {
                buffer.Spawn<StorageArchetype>().Commit();
            }

            buffer.Replay();

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var index = 0; index < spawns; index++)
            {
                buffer.Spawn<StorageArchetype>().Commit();
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            buffer.Replay();

            Assert.AreEqual(0, allocated);
            Assert.AreEqual(2 * spawns, ArchetypeState<SteadyStateWorld, StorageArchetype>.ActiveCount);
        }

        [TestMethod]
        public void Tracked_spawn_takes_neither_the_world_lock_nor_the_pending_result_lock()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TrackedFastPathWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<TrackedFastPathWorld>();
            var worldSync = (Lock)typeof(WorldState<TrackedFastPathWorld>).GetField("Sync", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var pendingSync = (Lock)typeof(PendingSpawns<TrackedFastPathWorld>).GetField("Sync", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            Task<PendingEntity<TrackedFastPathWorld, StorageArchetype>> spawn;
            bool finishedWhileLocked;

            using (worldSync.EnterScope())
            using (pendingSync.EnterScope())
            {
                spawn = StartOnOwnThread(() =>
                {
                    buffer.Spawn<StorageArchetype>().Commit(out var pending);
                    return pending;
                });
                finishedWhileLocked = spawn.Wait(TimeSpan.FromSeconds(1), TestContext.CancellationToken);
            }

            // Replayed before asserting, so a failure still leaves the buffer empty for the world's disposal.
            var receipt = spawn.Result;
            buffer.Replay();

            Assert.IsTrue(finishedWhileLocked, "A tracked spawn waited for the world lock or the pending result lock.");
            Assert.IsTrue(receipt.Resolve().IsAlive);
        }

        [TestMethod]
        public void Tracked_spawns_on_one_thread_take_ids_from_a_reserved_block()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<IdBlockWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<IdBlockWorld>();
            var counter = typeof(PendingSpawns<IdBlockWorld>).GetField("_lastReservedId", BindingFlags.NonPublic | BindingFlags.Static)!;

            buffer.Spawn<StorageArchetype>().Commit(out var first);
            var afterFirst = (long)counter.GetValue(null)!;
            buffer.Spawn<StorageArchetype>().Commit(out var second);
            var afterSecond = (long)counter.GetValue(null)!;
            buffer.Replay();

            Assert.AreEqual(afterFirst, afterSecond, "The second tracked spawn went back to the shared counter.");
            Assert.AreEqual(first.Id + 1, second.Id);
            Assert.AreNotEqual(first.Resolve().Slot, second.Resolve().Slot);
        }

        [TestMethod]
        public void Replay_InvalidDestroy_ThrowsWithEarlierCommandsApplied()
        {
            using var world = OffPathWorld.Create<RetainedWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<RetainedWorld>();
            var dead = global::StarEcs.Ecs.Spawn<RetainedWorld, StorageArchetype>().Commit();
            global::StarEcs.Ecs.Destroy(dead);
            buffer.Spawn<StorageArchetype>().Commit();
            buffer.Destroy(dead);
            buffer.Spawn<StorageArchetype>().Commit();

            Assert.ThrowsExactly<InvalidEntityException>(buffer.Replay);

            Assert.AreEqual(1, ArchetypeState<RetainedWorld, StorageArchetype>.ActiveCount);
        }

        [TestMethod]
        public void Explicit_buffer_applies_commands_in_fifo_order_and_default_initializes_reused_slots()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FifoWorld>();
            var first = global::StarEcs.Ecs.Spawn<FifoWorld, StorageArchetype>().Commit();
            var second = global::StarEcs.Ecs.Spawn<FifoWorld, StorageArchetype>().Commit();
            first.Get<ScalarComponent>().Value = 11;
            second.Get<ScalarComponent>().Value = 22;
            global::StarEcs.Ecs.Destroy(first);

            using var buffer = global::StarEcs.Ecs.CreateBuffer<FifoWorld>();
            buffer.Spawn<StorageArchetype>().Commit(out var firstPending);
            buffer.Destroy(second);
            buffer.Spawn<StorageArchetype>().Commit(out var secondPending);
            buffer.Replay();

            var firstReplacement = firstPending.Resolve();
            var secondReplacement = secondPending.Resolve();
            Assert.AreEqual(first.Slot, firstReplacement.Slot);
            Assert.AreEqual(second.Slot, secondReplacement.Slot);
            Assert.AreEqual(0, firstReplacement.Get<ScalarComponent>().Value);
            Assert.AreEqual(0, secondReplacement.Get<ScalarComponent>().Value);
        }

        [TestMethod]
        public void Replay_applies_commands_to_every_affected_archetype()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MultiArchetypeWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<MultiArchetypeWorld>();
            buffer.Spawn<StorageArchetype>().Commit(out var first);
            buffer.Spawn<OtherStorageArchetype>().Commit(out var second);

            buffer.Replay();

            Assert.IsTrue(first.Resolve().IsAlive);
            Assert.IsTrue(second.Resolve().IsAlive);
            buffer.ThrowIfNotEmpty();
        }

        [TestMethod]
        public void Replay_DuplicateDestroy_ThrowsWithEarlierCommandsApplied()
        {
            using var world = OffPathWorld.Create<ValidationWorld>();
            var first = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>().Commit();
            var second = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>().Commit();
            global::StarEcs.Ecs.DestroyBuffered(second);
            global::StarEcs.Ecs.DestroyBuffered(first);
            global::StarEcs.Ecs.DestroyBuffered(first);

            Assert.ThrowsExactly<InvalidEntityException>(global::StarEcs.Ecs.Replay<ValidationWorld>);

            Assert.AreEqual(0, ArchetypeState<ValidationWorld, StorageArchetype>.ActiveCount);
        }

        [TestMethod]
        public void Replay_DestroyOfStaleHandleWhoseSlotWasReused_ThrowsAndKeepsTheReplacement()
        {
            using var world = OffPathWorld.Create<StaleDestroyWorld>();
            var first = global::StarEcs.Ecs.Spawn<StaleDestroyWorld, StorageArchetype>().Commit();
            global::StarEcs.Ecs.Destroy(first);
            var replacement = global::StarEcs.Ecs.Spawn<StaleDestroyWorld, StorageArchetype>().Commit();
            global::StarEcs.Ecs.DestroyBuffered(first);

            Assert.ThrowsExactly<InvalidEntityException>(global::StarEcs.Ecs.Replay<StaleDestroyWorld>);

            Assert.AreEqual(replacement.Generation, ArchetypeState<StaleDestroyWorld, StorageArchetype>.Generations[replacement.Slot]);
        }

        [TestMethod]
        public void Replay_DestroyOfSlotOutsideStorage_ThrowsInvalidEntity()
        {
            using var world = OffPathWorld.Create<OutsideDestroyWorld>();
            global::StarEcs.Ecs.DestroyBuffered(new Entity<OutsideDestroyWorld, StorageArchetype>(int.MaxValue, 1));

            Assert.ThrowsExactly<InvalidEntityException>(global::StarEcs.Ecs.Replay<OutsideDestroyWorld>);
        }

        [TestMethod]
        public void Replay_grows_capacity_and_spawns_in_fifo_order()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CapacityWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<CapacityWorld>();
            var pending = new PendingEntity<CapacityWorld, StorageArchetype>[257];
            for (var index = 0; index < pending.Length; index++)
            {
                buffer.Spawn<StorageArchetype>().Commit(out pending[index]);
            }

            buffer.Replay();

            Assert.HasCount(512, ArchetypeState<CapacityWorld, StorageArchetype>.Generations);
            for (var index = 0; index < pending.Length; index++)
            {
                Assert.AreEqual(index, pending[index].Resolve().Slot);
            }
        }

        [TestMethod]
        public void Successful_replay_drains_only_once_and_leaves_the_buffer_reusable()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReuseWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<ReuseWorld>();
            buffer.Spawn<StorageArchetype>().Commit();
            buffer.Replay();
            buffer.Replay();
            buffer.Spawn<StorageArchetype>().Commit();
            buffer.Replay();

            Assert.AreEqual(2, ArchetypeState<ReuseWorld, StorageArchetype>.ActiveCount);
            buffer.ThrowIfNotEmpty();
        }

        public TestContext TestContext { get; set; }
    }
}
