using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Buffered spawns: staged values and tags, commits, abandoned spawns and spawns that outlive their chunk. Each test uses its own world.</summary>
[TestClass]
public sealed class BufferedSpawnTest
{
    [TestMethod]
    public void Replay_StagedValuesAndTags_SpawnsTheEntityWithThem()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<StagedWorld>();
        PendingEntity<StagedWorld, HookedArchetype> pending;
        using (var spawn = global::StarEcs.Ecs.SpawnBuffered<StagedWorld, HookedArchetype>())
        {
            spawn.Set(new CheckedBody { Mass = 3 });
            spawn.Set(new HookPayload { Value = 5, Name = "managed" });
            spawn.SetTag<HookTag>();
            spawn.Commit(out pending);
        }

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
        using (var spawn = global::StarEcs.Ecs.SpawnBuffered<LastWriteWorld, PlainArchetype>())
        {
            spawn.Set(new DestructorPayload { Value = 1 });
            spawn.Set(new DestructorPayload { Value = 2 });
            spawn.Commit(out pending);
        }

        global::StarEcs.Ecs.Replay<LastWriteWorld>();

        Assert.AreEqual(2, pending.Resolve().Read<DestructorPayload>().Value);
    }

    [TestMethod]
    public void Dispose_WithoutCommit_RecordsNothing()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<AbandonedWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<AbandonedWorld>();
        using (var spawn = buffer.Spawn<PlainArchetype>())
        {
            spawn.Set(new DestructorPayload { Value = 1 });
        }

        buffer.ThrowIfNotEmpty();
        buffer.Replay();

        Assert.AreEqual(0, ArchetypeState<AbandonedWorld, PlainArchetype>.ActiveCount);
    }

    [TestMethod]
    public void ThrowIfNotEmpty_OpenSpawn_CountsAsACommandUntilDisposed()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<OpenCountWorld>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<OpenCountWorld>();
        var spawn = buffer.Spawn<PlainArchetype>();

        Assert.ThrowsExactly<InvalidOperationException>(buffer.ThrowIfNotEmpty);
        spawn.Dispose();
        buffer.ThrowIfNotEmpty();
    }

    [TestMethod]
    public void Commit_Twice_Throws()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<TwiceWorld>();
        using var spawn = global::StarEcs.Ecs.SpawnBuffered<TwiceWorld, PlainArchetype>();
        spawn.Commit();

        Assert.AreEqual(typeof(InvalidOperationException), Catch(spawn, static (in BufferedSpawn<TwiceWorld, PlainArchetype> open) => open.Commit())?.GetType());
        Assert.AreEqual(typeof(InvalidOperationException), Catch(spawn, static (in BufferedSpawn<TwiceWorld, PlainArchetype> open) => open.Set(new DestructorPayload()))?.GetType());
        global::StarEcs.Ecs.Replay<TwiceWorld>();
        Assert.AreEqual(1, ArchetypeState<TwiceWorld, PlainArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Set_AfterItsBufferReplayedWhileOpen_ThrowsAndTheSpawnIsDropped()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReplayedWhileOpenWorld>();
        using var spawn = global::StarEcs.Ecs.SpawnBuffered<ReplayedWhileOpenWorld, PlainArchetype>();

        global::StarEcs.Ecs.Replay<ReplayedWhileOpenWorld>();
        global::StarEcs.Ecs.SpawnBuffered<ReplayedWhileOpenWorld, PlainArchetype>().Commit();

        var failure = Catch(spawn, static (in BufferedSpawn<ReplayedWhileOpenWorld, PlainArchetype> open) => open.Set(new DestructorPayload { Value = 1 }));
        Assert.AreEqual(typeof(InvalidOperationException), failure?.GetType());
        StringAssert.Contains(failure!.Message, "replayed or disposed while the spawn was open");
        global::StarEcs.Ecs.Replay<ReplayedWhileOpenWorld>();
        Assert.AreEqual(1, ArchetypeState<ReplayedWhileOpenWorld, PlainArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Replay_ParallelProducersStagingValues_SpawnsEachWithItsOwnValue()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ParallelWorld>();

        Parallel.For(0, 4_096, value =>
        {
            using var spawn = global::StarEcs.Ecs.SpawnBuffered<ParallelWorld, PlainArchetype>();
            spawn.Set(new DestructorPayload { Value = value });
            spawn.Commit();
        });
        global::StarEcs.Ecs.Replay<ParallelWorld>();

        var values = Enumerable.Range(0, ArchetypeState<ParallelWorld, PlainArchetype>.UsedLength)
            .Select(slot => ComponentArray<ParallelWorld, PlainArchetype, DestructorPayload>.Items[slot].Value).Order().ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(0, 4_096).ToArray(), values);
    }

    [TestMethod]
    public void Replay_AbandonedSpawnsStagedManagedValue_IsNotKeptAlive()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RetentionWorld>();
        var staged = StageAndAbandon();

        global::StarEcs.Ecs.Replay<RetentionWorld>();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.IsFalse(staged.IsAlive, "A replayed chunk kept a staged value alive.");
    }

    [TestMethod]
    public void Dispose_BufferWithAnOpenSpawn_ThrowsAndTheSpawnCannotRecordIntoIt()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DisposedWhileOpenWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<DisposedWhileOpenWorld>();
        using var spawn = buffer.Spawn<PlainArchetype>();
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(buffer.Dispose);

            var failure = Catch(spawn, static (in BufferedSpawn<DisposedWhileOpenWorld, PlainArchetype> open) => open.Commit(out _));
            Assert.AreEqual(typeof(InvalidOperationException), failure?.GetType());
            StringAssert.Contains(failure!.Message, "replayed or disposed while the spawn was open");
        }
        finally
        {
            // A failed buffer disposal is terminal; detach the buffer so the world can be disposed.
            WorldState<DisposedWhileOpenWorld>.UnregisterBuffer(buffer);
        }
    }

    [TestMethod]
    public void Dispose_BufferWithAnAbandonedSpawnsStagedManagedValue_DoesNotKeepItAlive()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DisposeRetentionWorld>();
        var buffer = global::StarEcs.Ecs.CreateBuffer<DisposeRetentionWorld>();
        var staged = StageAndAbandon(buffer);

        buffer.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.IsFalse(staged.IsAlive, "A disposed buffer kept a staged value alive.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference StageAndAbandon(MutationBuffer<DisposeRetentionWorld> buffer)
    {
        var name = new string('x', 32);
        using var spawn = buffer.Spawn<HookedArchetype>();
        spawn.Set(new HookPayload { Name = name });
        return new WeakReference(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference StageAndAbandon()
    {
        var name = new string('x', 32);
        using var spawn = global::StarEcs.Ecs.SpawnBuffered<RetentionWorld, HookedArchetype>();
        spawn.Set(new HookPayload { Name = name });
        return new WeakReference(name);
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

    private readonly struct AbandonedWorld : IWorld;

    private readonly struct OpenCountWorld : IWorld;

    private readonly struct TwiceWorld : IWorld;

    private readonly struct ReplayedWhileOpenWorld : IWorld;

    private readonly struct ParallelWorld : IWorld;

    private readonly struct RetentionWorld : IWorld;

    private readonly struct DisposedWhileOpenWorld : IWorld;

    private readonly struct DisposeRetentionWorld : IWorld;
}
