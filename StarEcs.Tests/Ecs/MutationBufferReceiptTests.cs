using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Storage;

[TestClass]
public sealed class MutationBufferReceiptTests
{
    private readonly struct ReceiptWorld;
    private readonly struct PublicationWorld;
    private readonly struct UntrackedWorld;

    [TestMethod]
    public void Tracked_spawn_resolves_exactly_once_across_copied_receipts()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReceiptWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<ReceiptWorld>();
        buffer.Spawn<StorageArchetype>(out var pending);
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
        firstBuffer.Spawn<StorageArchetype>(out var first);
        firstBuffer.Spawn<StorageArchetype>();
        secondBuffer.Spawn<StorageArchetype>(out var second);

        Assert.AreEqual(first.Id + 1, second.Id);
        firstBuffer.Replay();
        secondBuffer.Replay();
        Assert.IsTrue(first.Resolve().IsAlive);
        Assert.IsTrue(second.Resolve().IsAlive);
    }

    [TestMethod]
    public void Tracked_spawn_cannot_resolve_until_the_whole_replay_has_committed()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PublicationWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<PublicationWorld>();
        using var secondSpawnStarted = new ManualResetEventSlim();
        using var allowSecondSpawn = new ManualResetEventSlim();
        InstrumentedArchetypeState<PublicationWorld>.BeforeSpawn = spawnCount =>
        {
            if (spawnCount == 2)
            {
                secondSpawnStarted.Set();
                allowSecondSpawn.Wait();
            }
        };
        buffer.Spawn<InstrumentedArchetype>(out var pending);
        buffer.Spawn<InstrumentedArchetype>();
        var replay = Task.Run(buffer.Replay);

        Assert.IsTrue(secondSpawnStarted.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => pending.Resolve());
        }
        finally
        {
            allowSecondSpawn.Set();
            replay.GetAwaiter().GetResult();
        }

        Assert.IsTrue(pending.Resolve().IsAlive);
    }

    [TestMethod]
    public void No_buffered_destroy_overload_accepts_a_pending_entity()
    {
        var forbidden = typeof(global::StarEcs.Ecs).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(static method => method.Name == nameof(global::StarEcs.Ecs.DestroyBuffered))
            .SelectMany(static method => method.GetParameters())
            .Any(static parameter => parameter.ParameterType.Name.StartsWith("PendingEntity", StringComparison.Ordinal));

        Assert.IsFalse(forbidden);
        Assert.IsFalse(typeof(MutationBuffer<ReceiptWorld>).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(static method => method.Name == nameof(MutationBuffer<ReceiptWorld>.Destroy))
            .SelectMany(static method => method.GetParameters())
            .Any(static parameter => parameter.ParameterType.Name.StartsWith("PendingEntity", StringComparison.Ordinal)));
    }
}
