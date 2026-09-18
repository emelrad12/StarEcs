using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Storage;

[TestClass]
public sealed class StorageLifetimeTests
{
    private readonly struct FirstIsolatedWorld;
    private readonly struct SecondIsolatedWorld;
    private readonly struct RecreatedWorld;
    private readonly struct DuplicateCreationWorld;
    private readonly struct SecondDisposeWorld;
    private readonly struct GuardWorld;

    [TestMethod]
    public void Distinct_world_markers_have_isolated_closed_static_state()
    {
        using var firstWorld = global::StarEcs.Ecs.CreateWorld<FirstIsolatedWorld>();
        using var secondWorld = global::StarEcs.Ecs.CreateWorld<SecondIsolatedWorld>();
        global::StarEcs.Ecs.Spawn<FirstIsolatedWorld, StorageArchetype>();

        Assert.AreEqual(1, ArchetypeState<FirstIsolatedWorld, StorageArchetype>.ActiveCount);
        Assert.AreEqual(0, ArchetypeState<SecondIsolatedWorld, StorageArchetype>.ActiveCount);
        Assert.HasCount(16, ComponentArray<FirstIsolatedWorld, StorageArchetype, ScalarComponent>.Items);
        Assert.IsEmpty(ComponentArray<SecondIsolatedWorld, StorageArchetype, ScalarComponent>.Items);
    }

    [TestMethod]
    public void World_disposal_clears_storage_and_allows_the_marker_to_be_recreated()
    {
        using (var world = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>())
        {
            global::StarEcs.Ecs.Spawn<RecreatedWorld, StorageArchetype>();
        }

        Assert.AreEqual(0, ArchetypeState<RecreatedWorld, StorageArchetype>.ActiveCount);
        Assert.AreEqual(0, ArchetypeState<RecreatedWorld, StorageArchetype>.UsedLength);
        Assert.IsEmpty(ArchetypeState<RecreatedWorld, StorageArchetype>.Generations);
        Assert.IsEmpty(ComponentArray<RecreatedWorld, StorageArchetype, ScalarComponent>.Items);

        using var recreated = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
        var entity = global::StarEcs.Ecs.Spawn<RecreatedWorld, StorageArchetype>();
        Assert.AreEqual(0, entity.Slot);
        Assert.AreEqual(1u, entity.Generation);
    }

    [TestMethod]
    public void Duplicate_program_initialization_throws()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Initialize());
    }

    [TestMethod]
    public void Duplicate_active_world_creation_throws()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DuplicateCreationWorld>();
        Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.CreateWorld<DuplicateCreationWorld>());
    }

    [TestMethod]
    public void Program_disposal_guard_rejects_a_nonzero_active_world_count()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<GuardWorld>();
        Assert.ThrowsExactly<InvalidOperationException>(ProgramState.ThrowIfWorldsActive);
    }

    [TestMethod]
    public void One_shot_disposal_stays_consumed_when_the_disposal_body_throws()
    {
        var disposal = new OneShotDisposal();
        var expected = new TestFailureException();

        var actual = Assert.ThrowsExactly<TestFailureException>(() => disposal.Dispose(() => throw expected));
        Assert.AreSame(expected, actual);
        Assert.ThrowsExactly<ObjectDisposedException>(() => disposal.Dispose(static () => { }));
    }

    [TestMethod]
    public void World_lifetime_second_dispose_throws()
    {
        var world = global::StarEcs.Ecs.CreateWorld<SecondDisposeWorld>();
        world.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(world.Dispose);
    }

    [TestMethod]
    public void Lifetime_tokens_are_sealed_and_have_no_finalizers()
    {
        Assert.IsTrue(typeof(EcsLifetime).IsSealed);
        Assert.IsTrue(typeof(WorldLifetime<FirstIsolatedWorld>).IsSealed);
        Assert.IsNull(typeof(EcsLifetime).GetMethod("Finalize", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.IsNull(typeof(WorldLifetime<FirstIsolatedWorld>).GetMethod("Finalize", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
    }

    [TestMethod]
    public void Default_world_shorthand_uses_main_world_storage()
    {
        using var world = global::StarEcs.Ecs.CreateWorld();
        Entity<StorageArchetype> entity = global::StarEcs.Ecs.Spawn<StorageArchetype>();
        ref var scalar = ref entity.Get<ScalarComponent>();
        scalar.Value = 42;

        Assert.IsTrue(entity.IsAlive);
        Assert.AreEqual(42, scalar.Value);

        global::StarEcs.Ecs.Destroy(entity);
        Assert.IsFalse(entity.IsAlive);
    }

    private sealed class TestFailureException : Exception;
}
