using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Storage;

[TestClass]
public sealed class MutationBufferLifecycleTests
{
    private readonly struct EmptyDisposeWorld;
    private readonly struct PreflightWorld;
    private readonly struct ResultCleanupWorld;
    private readonly struct FailedDisposeWorld;
    private readonly struct ActiveAppendWorld;
    private readonly struct RecreatedWorld;
    private readonly struct InvalidationWorld;

    [TestMethod]
    public void Empty_explicit_buffer_disposes_unregisters_and_is_one_shot()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<EmptyDisposeWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<EmptyDisposeWorld>();

        buffer.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(buffer.Dispose);
    }

    [TestMethod]
    public void Buffer_and_world_preflight_reject_pending_commands_without_changing_them()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PreflightWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<PreflightWorld>();
        buffer.Spawn<StorageArchetype>();

        Assert.ThrowsExactly<InvalidOperationException>(buffer.ThrowIfNotEmpty);
        Assert.ThrowsExactly<InvalidOperationException>(WorldState<PreflightWorld>.ThrowIfBuffersNotEmpty);
        Assert.AreEqual(1, buffer.Count);

        buffer.Replay();
    }

    [TestMethod]
    public void Failed_buffer_disposal_is_consumed_on_entry()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<FailedDisposeWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<FailedDisposeWorld>();
        buffer.EnterAppend();
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(buffer.Dispose);
        }
        finally
        {
            buffer.ExitAppend();
        }

        Assert.ThrowsExactly<ObjectDisposedException>(buffer.Dispose);
    }

    [TestMethod]
    public void World_preflight_fails_while_a_buffer_append_is_active()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ActiveAppendWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<ActiveAppendWorld>();
        buffer.EnterAppend();
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(WorldState<ActiveAppendWorld>.ThrowIfBuffersNotEmpty);
        }
        finally
        {
            buffer.ExitAppend();
        }
    }

    [TestMethod]
    public void Successful_world_disposal_clears_unresolved_results()
    {
        var world = global::StarEcs.Ecs.CreateWorld<ResultCleanupWorld>();
        MutationBuffer<ResultCleanupWorld> buffer;
        try
        {
            buffer = global::StarEcs.Ecs.CreateBuffer<ResultCleanupWorld>();
        }
        catch
        {
            world.Dispose();
            throw;
        }

        buffer.Spawn<StorageArchetype>(out var pending);
        buffer.Replay();
        buffer.Dispose();
        world.Dispose();

        Assert.ThrowsExactly<InvalidOperationException>(() => pending.Resolve());
    }

    [TestMethod]
    public void Explicit_buffer_cannot_cross_world_lifetimes()
    {
        var firstWorld = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<RecreatedWorld>();
        firstWorld.Dispose();

        using var secondWorld = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
        Assert.ThrowsExactly<InvalidOperationException>(() => buffer.Spawn<StorageArchetype>());
        buffer.Dispose();
    }

    [TestMethod]
    public void World_disposal_invalidates_registered_buffers_before_the_world_can_be_recreated()
    {
        var world = global::StarEcs.Ecs.CreateWorld<InvalidationWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<InvalidationWorld>();

        world.Dispose();

        Assert.ThrowsExactly<InvalidOperationException>(buffer.EnterAppend);
        buffer.Dispose();
    }
}
