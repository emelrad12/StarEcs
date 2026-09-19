using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Storage;

[TestClass]
public sealed class MutationBufferTests
{
    private readonly struct ConcurrentWorld;
    private readonly struct DefaultBufferFastPathWorld;
    private readonly struct ConcurrentExplicitWorld;
    private readonly struct FifoWorld;
    private readonly struct GateWorld;
    private readonly struct PermissionRetryWorld;
    private readonly struct MultiArchetypeWorld;
    private readonly struct DisjointWorld;
    private readonly struct ValidationWorld;
    private readonly struct CapacityWorld;
    private readonly struct ReuseWorld;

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
    public void Append_and_replay_gate_conflicts_fail_immediately()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<GateWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<GateWorld>();

        buffer.EnterAppend();
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(buffer.Replay);
        }
        finally
        {
            buffer.ExitAppend();
        }

        buffer.EnterReplay();
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => buffer.Spawn<StorageArchetype>());
        }
        finally
        {
            buffer.ExitReplay();
        }
    }

    [TestMethod]
    public void Permission_failure_retains_the_queue_and_can_be_retried()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PermissionRetryWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<PermissionRetryWorld>();
        buffer.Spawn<StorageArchetype>(out var pending);
        var permission = PermissionRequest.StructuralRead<PermissionRetryWorld, StorageArchetype>(ArchetypeState<PermissionRetryWorld, StorageArchetype>.StructuralPermission);

        PermissionSet.Acquire([permission]);
        try
        {
            Assert.ThrowsExactly<EcsPermissionException>(buffer.Replay);
            Assert.AreEqual(1, buffer.Count);
            Assert.AreEqual(0, ArchetypeState<PermissionRetryWorld, StorageArchetype>.ActiveCount);
            Assert.ThrowsExactly<InvalidOperationException>(() => pending.Resolve());
        }
        finally
        {
            PermissionSet.Release([permission]);
        }

        buffer.Replay();
        Assert.IsTrue(pending.Resolve().IsAlive);
        Assert.AreEqual(0, buffer.Count);
    }

    [TestMethod]
    public void Multi_archetype_lock_failure_releases_every_writer_already_acquired()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<MultiArchetypeWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<MultiArchetypeWorld>();
        buffer.Spawn<StorageArchetype>();
        buffer.Spawn<OtherStorageArchetype>();
        var blocked = ArchetypeState<MultiArchetypeWorld, OtherStorageArchetype>.StructuralPermission;
        var blockedRead = PermissionRequest.StructuralRead<MultiArchetypeWorld, OtherStorageArchetype>(blocked);

        PermissionSet.Acquire([blockedRead]);
        try
        {
            Assert.ThrowsExactly<EcsPermissionException>(buffer.Replay);
            var firstGate = ArchetypeState<MultiArchetypeWorld, StorageArchetype>.StructuralPermission;
            Assert.AreEqual(0, firstGate.TryEnterWrite());
            firstGate.ExitWrite();
        }
        finally
        {
            PermissionSet.Release([blockedRead]);
        }

        buffer.Replay();
    }

    [TestMethod]
    public void Disjoint_replay_can_commit_while_an_overlapping_archetype_is_locked()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DisjointWorld>();
        using var overlapping = global::StarEcs.Ecs.CreateBuffer<DisjointWorld>();
        using var disjoint = global::StarEcs.Ecs.CreateBuffer<DisjointWorld>();
        overlapping.Spawn<StorageArchetype>();
        disjoint.Spawn<OtherStorageArchetype>();
        var gate = ArchetypeState<DisjointWorld, StorageArchetype>.StructuralPermission;
        var writer = PermissionRequest.StructuralWrite<DisjointWorld, StorageArchetype>(gate);

        PermissionSet.Acquire([writer]);
        try
        {
            Assert.ThrowsExactly<EcsPermissionException>(overlapping.Replay);
            disjoint.Replay();
        }
        finally
        {
            PermissionSet.Release([writer]);
        }

        overlapping.Replay();
        Assert.AreEqual(1, ArchetypeState<DisjointWorld, StorageArchetype>.ActiveCount);
        Assert.AreEqual(1, ArchetypeState<DisjointWorld, OtherStorageArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Invalid_destroy_commands_reject_the_whole_transaction_before_mutation()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ValidationWorld>();
        var first = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        var second = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        var duplicate = MutationCommand.ForDestroy(first);

        Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<ValidationWorld>([MutationCommand.ForDestroy(second), duplicate, duplicate]));
        Assert.IsTrue(first.IsAlive);
        Assert.IsTrue(second.IsAlive);

        global::StarEcs.Ecs.Destroy(first);
        var replacement = global::StarEcs.Ecs.Spawn<ValidationWorld, StorageArchetype>();
        Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<ValidationWorld>([MutationCommand.ForDestroy(first)]));
        Assert.IsTrue(replacement.IsAlive);
        global::StarEcs.Ecs.Destroy(replacement);
        Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<ValidationWorld>([MutationCommand.ForDestroy(replacement)]));
        Assert.IsTrue(second.IsAlive);
        Assert.ThrowsExactly<InvalidEntityException>(() =>
            MutationReplay.Execute<ValidationWorld>([MutationCommand.ForDestroy(new Entity<ValidationWorld, StorageArchetype>(int.MaxValue, 1))]));
        Assert.IsTrue(second.IsAlive);
    }

    [TestMethod]
    public void Complete_snapshot_capacity_is_prepared_before_fifo_commit()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<CapacityWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<CapacityWorld>();
        var pending = new PendingEntity<CapacityWorld, StorageArchetype>[17];
        for (var index = 0; index < pending.Length; index++)
        {
            buffer.Spawn<StorageArchetype>(out pending[index]);
        }

        buffer.Replay();

        Assert.HasCount(32, ArchetypeState<CapacityWorld, StorageArchetype>.Generations);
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
        Assert.AreEqual(0, buffer.Count);
    }
}
