using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class PendingEntityTest
{
    private readonly struct ReceiptWorld : IWorld;
    private readonly struct UntrackedWorld : IWorld;

    [TestMethod]
    public void Tracked_spawn_resolves_exactly_once_across_copied_receipts()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReceiptWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<ReceiptWorld>();
        buffer.Spawn<StorageArchetype>().Commit(out var pending);
        var copy = pending;

        Assert.ThrowsExactly<InvalidOperationException>(() => pending.Resolve());
        buffer.Replay();
        var entity = pending.Resolve();

        Assert.AreEqual(0, entity.Slot);
        Assert.AreEqual(1u, entity.Generation);
        Assert.IsTrue(entity.IsAlive);
        Assert.ThrowsExactly<InvalidOperationException>(() => copy.Resolve());
    }

    [TestMethod]
    public void Untracked_spawn_allocates_no_pending_identifier_or_result()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<UntrackedWorld>();
        using var firstBuffer = global::StarEcs.Ecs.CreateBuffer<UntrackedWorld>();
        using var secondBuffer = global::StarEcs.Ecs.CreateBuffer<UntrackedWorld>();
        firstBuffer.Spawn<StorageArchetype>().Commit(out var first);
        firstBuffer.Spawn<StorageArchetype>().Commit();
        secondBuffer.Spawn<StorageArchetype>().Commit(out var second);

        Assert.AreEqual(first.Id + 1, second.Id);
        firstBuffer.Replay();
        secondBuffer.Replay();
        Assert.IsTrue(first.Resolve().IsAlive);
        Assert.IsTrue(second.Resolve().IsAlive);
    }

    [TestMethod]
    public void No_buffered_destroy_overload_accepts_a_pending_entity()
    {
        var forbidden = typeof(global::StarEcs.Ecs).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(static method => method.Name == nameof(global::StarEcs.Ecs.DestroyBuffered))
            .SelectMany(static method => method.GetParameters())
            .Any(static parameter => parameter.ParameterType.Name.StartsWith("PendingEntity", StringComparison.Ordinal));

        Assert.IsFalse(forbidden);
        Assert.DoesNotContain(static parameter => parameter.ParameterType.Name.StartsWith("PendingEntity", StringComparison.Ordinal),
            typeof(MutationBuffer<ReceiptWorld>).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(static method => method.Name == nameof(MutationBuffer<ReceiptWorld>.Destroy))
                .SelectMany(static method => method.GetParameters()));
    }
}
