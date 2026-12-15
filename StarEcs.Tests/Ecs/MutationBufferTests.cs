using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Storage;

[TestClass]
public sealed class MutationBufferTests
{
    private readonly struct ConcurrentWorld : IWorld;
    private readonly struct DefaultBufferFastPathWorld : IWorld;
    private readonly struct ConcurrentExplicitWorld : IWorld;
    private readonly struct FifoWorld : IWorld;
    private readonly struct MultiArchetypeWorld : IWorld;
    private readonly struct ValidationWorld : IWorld;
    private readonly struct CapacityWorld : IWorld;
    private readonly struct ReuseWorld : IWorld;
    private readonly struct AlternatingWorld : IWorld;
    private readonly struct SteadyStateWorld : IWorld;
    private readonly struct TrackedFastPathWorld : IWorld;
    private readonly struct RetainedWorld : IWorld;
    private readonly struct IdBlockWorld : IWorld;

    [TestMethod]
    public void Default_buffer_accepts_concurrent_independent_producers()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConcurrentWorld>();

        Parallel.For(0, 256, _ => global::StarEcs.Ecs.SpawnBuffered<ConcurrentWorld, StorageArchetype>());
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
            using var started = new ManualResetEventSlim();
            var retrieval = Task.Run(() =>
            {
                started.Set();
                return WorldState<DefaultBufferFastPathWorld>.GetDefaultBuffer();
            });
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(retrieval.Wait(TimeSpan.FromSeconds(1)), "An initialized default-buffer lookup waited for the world lock.");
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
                buffer.Spawn<StorageArchetype>(out receipts[producer][index]);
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
                    buffers[buffer].Spawn<StorageArchetype>(out receipts[buffer][index]);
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
            buffer.Spawn<StorageArchetype>();
        }

        buffer.Replay();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < spawns; index++)
        {
            buffer.Spawn<StorageArchetype>();
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        buffer.Replay();

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(2 * spawns, ArchetypeState<SteadyStateWorld, StorageArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Tracked_spawn_does_not_take_the_world_lock()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<TrackedFastPathWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<TrackedFastPathWorld>();
        var syncField = typeof(WorldState<TrackedFastPathWorld>).GetField("Sync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var sync = (Lock)syncField.GetValue(null)!;
        Task<PendingEntity<TrackedFastPathWorld, StorageArchetype>> spawn;
        bool finishedWhileLocked;

        using (sync.EnterScope())
        {
            spawn = Task.Run(() =>
            {
                buffer.Spawn<StorageArchetype>(out var pending);
                return pending;
            });
            finishedWhileLocked = spawn.Wait(TimeSpan.FromSeconds(1));
        }

        // Replayed before asserting, so a failure still leaves the buffer empty for the world's disposal.
        var receipt = spawn.Result;
        buffer.Replay();

        Assert.IsTrue(finishedWhileLocked, "A tracked spawn waited for the world lock.");
        Assert.IsTrue(receipt.Resolve().IsAlive);
    }

    [TestMethod]
    public void Tracked_spawns_on_one_thread_take_ids_from_a_reserved_block()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<IdBlockWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<IdBlockWorld>();
        var counter = typeof(WorldState<IdBlockWorld>).GetField("_nextPendingId", BindingFlags.NonPublic | BindingFlags.Static)!;

        buffer.Spawn<StorageArchetype>(out var first);
        var afterFirst = (long)counter.GetValue(null)!;
        buffer.Spawn<StorageArchetype>(out var second);
        var afterSecond = (long)counter.GetValue(null)!;
        buffer.Replay();

        Assert.AreEqual(afterFirst, afterSecond, "The second tracked spawn went back to the shared counter.");
        Assert.AreEqual(first.Id + 1, second.Id);
        Assert.AreNotEqual(first.Resolve().Slot, second.Resolve().Slot);
    }

    [TestMethod]
    public void Replay_that_fails_validation_keeps_every_command()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RetainedWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<RetainedWorld>();
        try
        {
            var dead = global::StarEcs.Ecs.Spawn<RetainedWorld, StorageArchetype>();
            global::StarEcs.Ecs.Destroy(dead);
            buffer.Spawn<StorageArchetype>();
            buffer.Destroy(dead);

            Assert.ThrowsExactly<InvalidEntityException>(buffer.Replay);
            buffer.Spawn<StorageArchetype>();
            Assert.ThrowsExactly<InvalidEntityException>(buffer.Replay);

            Assert.AreEqual(0, ArchetypeState<RetainedWorld, StorageArchetype>.ActiveCount);
            Assert.ThrowsExactly<InvalidOperationException>(buffer.ThrowIfNotEmpty);
        }
        finally
        {
            // The dead destroy fails every replay, so the buffer can never empty; detach it before world cleanup.
            WorldState<RetainedWorld>.UnregisterBuffer(buffer);
        }
    }

    [TestMethod]
    public void Explicit_buffer_applies_commands_in_fifo_order_and_default_initializes_reused_slots()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<FifoWorld>();
        var first = global::StarEcs.Ecs.Spawn<FifoWorld, StorageArchetype>();
        var second = global::StarEcs.Ecs.Spawn<FifoWorld, StorageArchetype>();
        first.Get<ScalarComponent>().Value = 11;
        second.Get<ScalarComponent>().Value = 22;
        global::StarEcs.Ecs.Destroy(first);

        using var buffer = global::StarEcs.Ecs.CreateBuffer<FifoWorld>();
        buffer.Spawn<StorageArchetype>(out var firstPending);
        buffer.Destroy(second);
        buffer.Spawn<StorageArchetype>(out var secondPending);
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
        buffer.Spawn<StorageArchetype>(out var first);
        buffer.Spawn<OtherStorageArchetype>(out var second);

        buffer.Replay();

        Assert.IsTrue(first.Resolve().IsAlive);
        Assert.IsTrue(second.Resolve().IsAlive);
        buffer.ThrowIfNotEmpty();
    }

    [TestMethod]
    public void Invalid_destroy_commands_reject_the_whole_transaction_before_mutation()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ValidationWorld>();
        var first = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        var second = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        var duplicate = ReplayCommands.Destroy(first);

        Assert.ThrowsExactly<InvalidEntityException>(() => ReplayCommands.Execute<ValidationWorld>([ReplayCommands.Destroy(second), duplicate], [duplicate]));
        Assert.IsTrue(first.IsAlive);
        Assert.IsTrue(second.IsAlive);

        global::StarEcs.Ecs.Destroy(first);
        var replacement = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        Assert.ThrowsExactly<InvalidEntityException>(() => ReplayCommands.Execute<ValidationWorld>([ReplayCommands.Destroy(first)]));
        Assert.IsTrue(replacement.IsAlive);
        global::StarEcs.Ecs.Destroy(replacement);
        Assert.ThrowsExactly<InvalidEntityException>(() => ReplayCommands.Execute<ValidationWorld>([ReplayCommands.Destroy(replacement)]));
        Assert.IsTrue(second.IsAlive);
        Assert.ThrowsExactly<InvalidEntityException>(() =>
            ReplayCommands.Execute<ValidationWorld>([ReplayCommands.Destroy(new Entity<ValidationWorld, StorageArchetype>(int.MaxValue, 1))]));
        Assert.IsTrue(second.IsAlive);
    }

    [TestMethod]
    public void Replay_grows_capacity_and_spawns_in_fifo_order()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<CapacityWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<CapacityWorld>();
        var pending = new PendingEntity<CapacityWorld, StorageArchetype>[257];
        for (var index = 0; index < pending.Length; index++)
        {
            buffer.Spawn<StorageArchetype>(out pending[index]);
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
        buffer.Spawn<StorageArchetype>();
        buffer.Replay();
        buffer.Replay();
        buffer.Spawn<StorageArchetype>();
        buffer.Replay();

        Assert.AreEqual(2, ArchetypeState<ReuseWorld, StorageArchetype>.ActiveCount);
        buffer.ThrowIfNotEmpty();
    }
}

/// <summary>Builds the destroy command a buffer records for a handle, so a replay can run without a buffer that would keep a failed command.</summary>
file static class ReplayCommands
{
    internal static MutationCommand Destroy<TEntity>(in TEntity entity) where TEntity : struct, IEntity => MutationCommand.ForDestroy(entity.ArchetypeId, entity.Slot, entity.Generation);

    /// <summary>Validates and applies the commands as one run per array, as a buffer replays one run per chunk.</summary>
    internal static void Execute<TWorld>(params MutationCommand[][] runs) where TWorld : struct, IWorld
    {
        ReadOnlySpan<ReadOnlyMemory<MutationCommand>> memories = [.. runs.Select(run => new ReadOnlyMemory<MutationCommand>(run))];
        MutationReplay.Apply<TWorld>(memories, MutationReplay.Validate<TWorld>(memories));
    }
}
