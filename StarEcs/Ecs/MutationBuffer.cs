using System.ComponentModel;

namespace StarEcs;

public sealed class MutationBuffer<TWorld> : IDisposable
{
    internal MutationBuffer()
    {
    }

    public void Spawn<TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => throw new NotImplementedException();

    public void Spawn<TArchetype>(out PendingEntity<TWorld, TArchetype> pending) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        throw new NotImplementedException();

    public void Destroy<TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> => throw new NotImplementedException();

    public void Replay() => throw new NotImplementedException();

    public void Dispose() => throw new NotImplementedException();

    internal int Count => throw new NotImplementedException();

    internal MutationCommand[] Snapshot() => throw new NotImplementedException();

    internal void EnterAppend() => throw new NotImplementedException();

    internal void ExitAppend() => throw new NotImplementedException();

    internal void EnterReplay() => throw new NotImplementedException();

    internal void ExitReplay() => throw new NotImplementedException();

    internal void ThrowIfNotEmpty() => throw new NotImplementedException();
}

public readonly struct PendingEntity<TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal long Id => throw new NotImplementedException();

    public Entity<TArchetype> Resolve() => throw new NotImplementedException();
}

public readonly struct PendingEntity<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal long Id => throw new NotImplementedException();

    public Entity<TWorld, TArchetype> Resolve() => throw new NotImplementedException();
}

internal enum MutationOperation : byte
{
    Spawn,
    Destroy,
}

internal readonly struct MutationCommand
{
    internal readonly MutationOperation Operation;
    internal readonly ulong ArchetypeKey;
    internal readonly int Slot;
    internal readonly uint Generation;
    internal readonly long PendingId;

    internal MutationCommand(MutationOperation operation, ulong archetypeKey, int slot, uint generation, long pendingId)
    {
        Operation = operation;
        ArchetypeKey = archetypeKey;
        Slot = slot;
        Generation = generation;
        PendingId = pendingId;
    }

    internal static MutationCommand ForDestroy<TWorld, TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        new(MutationOperation.Destroy, (uint)TArchetype.LocalId, entity.Slot, entity.Generation, 0);
}

[EditorBrowsable(EditorBrowsableState.Never)]
internal static class MutationReplay
{
    internal static void Execute<TWorld>(ReadOnlySpan<MutationCommand> commands) => throw new NotImplementedException();
}
