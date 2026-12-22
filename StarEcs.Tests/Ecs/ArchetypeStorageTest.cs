using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed partial class ArchetypeStorageTest
{
    private readonly struct SizeWorld : IWorld;
    private readonly struct InitialWorld : IWorld;
    private readonly struct GrowthWorld : IWorld;
    private readonly struct GenerationWorld : IWorld;
    private readonly struct ResetWorld : IWorld;
    private readonly struct ReuseWorld : IWorld;
    private readonly struct StaleWorld : IWorld;
    private readonly struct InvalidWorld : IWorld;
    private readonly struct WrapWorld : IWorld;
    private readonly struct CountWorld : IWorld;

    [TestMethod]
    public void Entity_handles_are_exactly_eight_bytes()
    {
        Assert.AreEqual(8, Unsafe.SizeOf<Entity<SizeWorld, StorageArchetype>>());
    }

    [TestMethod]
    public void Archetype_starts_without_allocated_storage()
    {
        Assert.IsEmpty(ArchetypeState<InitialWorld, StorageArchetype>.Generations);
        Assert.IsEmpty(ComponentArray<InitialWorld, StorageArchetype, ScalarComponent>.Items);
        Assert.IsEmpty(ComponentArray<InitialWorld, StorageArchetype, ManagedReferenceComponent>.Items);
        Assert.AreEqual(0, ArchetypeState<InitialWorld, StorageArchetype>.ActiveCount);
        Assert.AreEqual(0, ArchetypeState<InitialWorld, StorageArchetype>.UsedLength);
    }

    [TestMethod]
    public void First_spawn_allocates_256_slots_and_spawn_257_doubles_capacity()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<GrowthWorld>();

        global::StarEcs.Ecs.Spawn<GrowthWorld, StorageArchetype>().Commit();
        AssertStorageCapacity<GrowthWorld>(256);

        for (var index = 1; index < 257; index++)
        {
            global::StarEcs.Ecs.Spawn<GrowthWorld, StorageArchetype>().Commit();
        }

        AssertStorageCapacity<GrowthWorld>(512);
        Assert.AreEqual(257, ArchetypeState<GrowthWorld, StorageArchetype>.ActiveCount);
        Assert.AreEqual(257, ArchetypeState<GrowthWorld, StorageArchetype>.UsedLength);
    }

    [TestMethod]
    public void First_live_generation_is_one_and_zero_marks_a_destroyed_slot()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<GenerationWorld>();
        var entity = global::StarEcs.Ecs.Spawn<GenerationWorld, StorageArchetype>().Commit();

        Assert.AreEqual(0, entity.Slot);
        Assert.AreEqual(1u, entity.Generation);
        Assert.AreEqual(1u, ArchetypeState<GenerationWorld, StorageArchetype>.Generations[entity.Slot]);
        Assert.IsTrue(entity.IsAlive);

        global::StarEcs.Ecs.Destroy(entity);

        Assert.AreEqual(0u, ArchetypeState<GenerationWorld, StorageArchetype>.Generations[entity.Slot]);
        Assert.IsFalse(entity.IsAlive);
    }

    [TestMethod]
    public void Destroyed_managed_reference_slot_is_reset_and_immediately_reused_after_growth()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ResetWorld>();
        for (var index = 0; index < 256; index++)
        {
            global::StarEcs.Ecs.Spawn<ResetWorld, StorageArchetype>().Commit();
        }

        var stale = global::StarEcs.Ecs.Spawn<ResetWorld, StorageArchetype>().Commit();
        ref var scalar = ref stale.Get<ScalarComponent>();
        ref var managed = ref stale.Get<ManagedReferenceComponent>();
        scalar.Value = 42;
        managed.Text = "retained";
        managed.Values = [1, 2, 3];

        global::StarEcs.Ecs.Destroy(stale);
        var replacement = global::StarEcs.Ecs.Spawn<ResetWorld, StorageArchetype>().Commit();

        Assert.AreEqual(stale.Slot, replacement.Slot);
        Assert.AreNotEqual(stale.Generation, replacement.Generation);
        Assert.AreEqual(0, replacement.Get<ScalarComponent>().Value);
        Assert.IsNull(replacement.Get<ManagedReferenceComponent>().Text);
        Assert.IsNull(replacement.Get<ManagedReferenceComponent>().Values);
    }

    [TestMethod]
    public void Free_slots_are_reused_in_lifo_order_before_used_length_grows()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReuseWorld>();
        var first = global::StarEcs.Ecs.Spawn<ReuseWorld, StorageArchetype>().Commit();
        global::StarEcs.Ecs.Spawn<ReuseWorld, StorageArchetype>().Commit();
        var third = global::StarEcs.Ecs.Spawn<ReuseWorld, StorageArchetype>().Commit();
        global::StarEcs.Ecs.Destroy(first);
        global::StarEcs.Ecs.Destroy(third);

        var firstReuse = global::StarEcs.Ecs.Spawn<ReuseWorld, StorageArchetype>().Commit();
        var secondReuse = global::StarEcs.Ecs.Spawn<ReuseWorld, StorageArchetype>().Commit();

        Assert.AreEqual(third.Slot, firstReuse.Slot);
        Assert.AreEqual(first.Slot, secondReuse.Slot);
        Assert.AreEqual(3, ArchetypeState<ReuseWorld, StorageArchetype>.UsedLength);
        Assert.AreEqual(3, ArchetypeState<ReuseWorld, StorageArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Reused_slot_invalidates_the_stale_handle()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<StaleWorld>();
        var stale = global::StarEcs.Ecs.Spawn<StaleWorld, StorageArchetype>().Commit();
        global::StarEcs.Ecs.Destroy(stale);
        var replacement = global::StarEcs.Ecs.Spawn<StaleWorld, StorageArchetype>().Commit();

        Assert.AreEqual(stale.Slot, replacement.Slot);
        Assert.AreNotEqual(stale.Generation, replacement.Generation);
        Assert.IsFalse(stale.IsAlive);
        Assert.IsTrue(replacement.IsAlive);
        Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(stale));
    }

    [TestMethod]
    public void Dead_and_out_of_range_handles_are_rejected()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<InvalidWorld>();
        var dead = global::StarEcs.Ecs.Spawn<InvalidWorld, StorageArchetype>().Commit();
        global::StarEcs.Ecs.Destroy(dead);

        Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(dead));
        Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(new Entity<InvalidWorld, StorageArchetype>(-1, 1)));
        Assert.ThrowsExactly<InvalidEntityException>(() => global::StarEcs.Ecs.Destroy(new Entity<InvalidWorld, StorageArchetype>(int.MaxValue, 1)));
    }

    [TestMethod]
    public void Generation_wrap_retires_the_slot_instead_of_reusing_generation_zero()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<WrapWorld>();
        var entity = global::StarEcs.Ecs.Spawn<WrapWorld, StorageArchetype>().Commit();
        ArchetypeState<WrapWorld, StorageArchetype>.Generations[entity.Slot] = uint.MaxValue;
        var wrapped = new Entity<WrapWorld, StorageArchetype>(entity.Slot, uint.MaxValue);

        global::StarEcs.Ecs.Destroy(wrapped);
        var next = global::StarEcs.Ecs.Spawn<WrapWorld, StorageArchetype>().Commit();

        Assert.AreEqual(0u, ArchetypeState<WrapWorld, StorageArchetype>.Generations[wrapped.Slot]);
        Assert.AreEqual(1, next.Slot);
        Assert.AreEqual(1u, next.Generation);
        Assert.AreEqual(2, ArchetypeState<WrapWorld, StorageArchetype>.UsedLength);
    }

    [TestMethod]
    public void Active_count_changes_while_used_length_remains_a_high_water_mark()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<CountWorld>();
        global::StarEcs.Ecs.Spawn<CountWorld, StorageArchetype>().Commit();
        var second = global::StarEcs.Ecs.Spawn<CountWorld, StorageArchetype>().Commit();
        global::StarEcs.Ecs.Destroy(second);

        Assert.AreEqual(1, ArchetypeState<CountWorld, StorageArchetype>.ActiveCount);
        Assert.AreEqual(2, ArchetypeState<CountWorld, StorageArchetype>.UsedLength);
    }

    private static void AssertStorageCapacity<TWorld>(int expected) where TWorld : struct, IWorld
    {
        Assert.HasCount(expected, ArchetypeState<TWorld, StorageArchetype>.Generations);
        Assert.HasCount(expected, ComponentArray<TWorld, StorageArchetype, ScalarComponent>.Items);
        Assert.HasCount(expected, ComponentArray<TWorld, StorageArchetype, ManagedReferenceComponent>.Items);
    }
}
