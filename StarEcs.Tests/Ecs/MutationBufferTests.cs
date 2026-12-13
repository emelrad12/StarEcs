using System.Collections.Concurrent;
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
    public void Explicit_buffer_preserves_the_actual_fifo_order_of_concurrent_producers()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConcurrentExplicitWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<ConcurrentExplicitWorld>();
        var receipts = new ConcurrentDictionary<long, PendingEntity<ConcurrentExplicitWorld, StorageArchetype>>();
        Parallel.For(0, 256, _ =>
        {
            buffer.Spawn<StorageArchetype>(out var pending);
            Assert.IsTrue(receipts.TryAdd(pending.Id, pending));
        });
        var commands = buffer.Snapshot();

        buffer.Replay();

        Assert.HasCount(256, commands);
        for (var index = 0; index < commands.Length; index++)
        {
            Assert.AreEqual(index, receipts[commands[index].PendingId].Resolve().Slot);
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

        Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<ValidationWorld>([ReplayCommands.Destroy(second), duplicate, duplicate]));
        Assert.IsTrue(first.IsAlive);
        Assert.IsTrue(second.IsAlive);

        global::StarEcs.Ecs.Destroy(first);
        var replacement = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<ValidationWorld>([ReplayCommands.Destroy(first)]));
        Assert.IsTrue(replacement.IsAlive);
        global::StarEcs.Ecs.Destroy(replacement);
        Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<ValidationWorld>([ReplayCommands.Destroy(replacement)]));
        Assert.IsTrue(second.IsAlive);
        Assert.ThrowsExactly<InvalidEntityException>(() =>
            MutationReplay.Execute<ValidationWorld>([ReplayCommands.Destroy(new Entity<ValidationWorld, StorageArchetype>(int.MaxValue, 1))]));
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
}
