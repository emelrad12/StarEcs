using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

/// <summary>Buffered spawns: staged values and tags, commits, and spawns a replay reaches before they are committed. Each test uses its own world.</summary>
[TestClass]
public sealed class BufferedSpawnTest
{
    [TestMethod]
    public void Replay_StagedValuesAndTags_SpawnsTheEntityWithThem()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<StagedWorld>();
        PendingEntity<StagedWorld, HookedArchetype> pending;
        var spawn = global::StarEcs.Ecs.SpawnBuffered<StagedWorld, HookedArchetype>();
        spawn.Set(new CheckedBody { Mass = 3 });
        spawn.Set(new HookPayload { Value = 5, Name = "managed" });
        spawn.SetTag<HookTag>();
        spawn.Commit(out pending);

        global::StarEcs.Ecs.Replay<StagedWorld>();
        var entity = pending.Resolve();

        Assert.AreEqual(3, entity.Read<CheckedBody>().Mass);
        Assert.AreEqual(5, entity.Read<HookPayload>().Value);
        Assert.AreEqual("managed", entity.Read<HookPayload>().Name);
        Assert.IsTrue(entity.HasTag<HookTag>());
    }

    [TestMethod]
    public void Set_SameComponentTwice_TheLastValueWins()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<LastWriteWorld>();
        PendingEntity<LastWriteWorld, PlainArchetype> pending;
        var spawn = global::StarEcs.Ecs.SpawnBuffered<LastWriteWorld, PlainArchetype>();
        spawn.Set(new DestructorPayload { Value = 1 });
        spawn.Set(new DestructorPayload { Value = 2 });
        spawn.Commit(out pending);

        global::StarEcs.Ecs.Replay<LastWriteWorld>();

        Assert.AreEqual(2, pending.Resolve().Read<DestructorPayload>().Value);
    }

    [TestMethod]
    public void ThrowIfNotEmpty_OpenSpawn_CountsAsACommand()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<OpenCountWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<OpenCountWorld>();
        var spawn = buffer.Spawn<PlainArchetype>();

        Assert.ThrowsExactly<InvalidOperationException>(buffer.ThrowIfNotEmpty);

        spawn.Commit();
        buffer.Replay();
        buffer.ThrowIfNotEmpty();
    }

    [TestMethod]
    public void Commit_Twice_Throws()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<TwiceWorld>();
        var spawn = global::StarEcs.Ecs.SpawnBuffered<TwiceWorld, PlainArchetype>();
        spawn.Commit();

        Assert.AreEqual(typeof(InvalidOperationException), Catch(spawn, static (in BufferedSpawn<TwiceWorld, PlainArchetype> open) => open.Commit())?.GetType());
        Assert.AreEqual(typeof(InvalidOperationException), Catch(spawn, static (in BufferedSpawn<TwiceWorld, PlainArchetype> open) => open.Set(new DestructorPayload()))?.GetType());
        global::StarEcs.Ecs.Replay<TwiceWorld>();
        Assert.AreEqual(1, ArchetypeState<TwiceWorld, PlainArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Replay_ReachesASpawnNeverCommitted_Throws()
    {
        using var world = OffPathWorld.Create<NeverCommittedWorld>();
#pragma warning disable SECS023 // The replay reports a spawn that the analyzer could not see being left open, so this one is left open.
        global::StarEcs.Ecs.SpawnBuffered<NeverCommittedWorld, PlainArchetype>().Set(new DestructorPayload { Value = 1 });
#pragma warning restore SECS023

        var failure = Assert.ThrowsExactly<InvalidOperationException>(global::StarEcs.Ecs.Replay<NeverCommittedWorld>);

        Assert.Contains("without a commit", failure.Message);
        Assert.AreEqual(0, ArchetypeState<NeverCommittedWorld, PlainArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Replay_ParallelProducersStagingValues_SpawnsEachWithItsOwnValue()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ParallelWorld>();

        Parallel.For(0, 4_096, value =>
        {
            var spawn = global::StarEcs.Ecs.SpawnBuffered<ParallelWorld, PlainArchetype>();
            spawn.Set(new DestructorPayload { Value = value });
            spawn.Commit();
        });
        global::StarEcs.Ecs.Replay<ParallelWorld>();

        var values = Enumerable.Range(0, ArchetypeState<ParallelWorld, PlainArchetype>.UsedLength)
            .Select(slot => ComponentArray<ParallelWorld, PlainArchetype, DestructorPayload>.Items[slot].Value).Order().ToArray();
        Assert.AreSequenceEqual(Enumerable.Range(0, 4_096).ToArray(), values);
    }

    [TestMethod]
    public void Replay_StagedManagedValue_IsNotKeptAliveByTheBuffer()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RetentionWorld>();
        var (staged, pending) = StageManagedValue();

        global::StarEcs.Ecs.Replay<RetentionWorld>();
        global::StarEcs.Ecs.Destroy(pending.Resolve());
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.IsFalse(staged.IsAlive, "A replayed chunk kept a staged value alive.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Staged, PendingEntity<RetentionWorld, HookedArchetype> Pending) StageManagedValue()
    {
        var name = new string('x', 32);
        var spawn = global::StarEcs.Ecs.SpawnBuffered<RetentionWorld, HookedArchetype>();
        spawn.Set(new CheckedBody { Mass = 1 });
        spawn.Set(new HookPayload { Name = name });
        spawn.Commit(out var pending);
        return (new WeakReference(name), pending);
    }

    /// <summary>What <paramref name="action"/> throws, or null. A lambda cannot capture a ref struct, so the spawn is passed to it.</summary>
    private static Exception? Catch<TWorld, TArchetype>(in BufferedSpawn<TWorld, TArchetype> spawn, SpawnAction<TWorld, TArchetype> action)
        where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        try
        {
            action(spawn);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private delegate void SpawnAction<TWorld, TArchetype>(in BufferedSpawn<TWorld, TArchetype> spawn) where TWorld : struct, IWorld where TArchetype : struct, IArchetype;

    private readonly struct StagedWorld : IWorld;

    private readonly struct LastWriteWorld : IWorld;

    private readonly struct OpenCountWorld : IWorld;

    private readonly struct TwiceWorld : IWorld;

    private readonly struct NeverCommittedWorld : IWorld;

    private readonly struct ParallelWorld : IWorld;

    private readonly struct RetentionWorld : IWorld;
}
