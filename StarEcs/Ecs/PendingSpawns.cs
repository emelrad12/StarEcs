using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// One world's tracked buffered spawns: the ids behind their <see cref="PendingEntity{TWorld, TArchetype}"/> receipts, and the entities a replay spawned for
/// them until each receipt is resolved.
/// </summary>
internal static class PendingSpawns<TWorld> where TWorld : struct, IWorld
{
    private const int IdBlock = 256;

    private static readonly Lock Sync = new();
    private static Dictionary<long, Entity<TWorld>>? _results;

    // The ids reserved so far, across every lifetime of the world, which keeps them unique however long a thread holds an unused block.
    private static long _lastReservedId;

    // The calling thread's block: the next id it hands out, and the id after its block's last. Both start at 0, so the first tracked spawn reserves a block.
    [ThreadStatic]
    private static long t_nextId;

    [ThreadStatic]
    private static long t_idLimit;

    /// <summary>
    /// A pending id unique across the world's lifetimes. Each thread takes its ids from a block it reserves from the shared counter, so tracked spawns
    /// recorded by a parallel query neither take a lock nor contend on the counter. Ids left in a block are never used, which a long counter affords.
    /// </summary>
    internal static long AllocateId()
    {
        WorldState<TWorld>.ThrowIfInactive();
        var id = t_nextId;
        if (id == t_idLimit) id = ReserveIds();
        t_nextId = id + 1;
        return id;
    }

    /// <summary>Reserves the calling thread's next block of ids and returns its first.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long ReserveIds()
    {
        var last = Interlocked.Add(ref _lastReservedId, IdBlock);
        t_idLimit = last + 1;
        return last - IdBlock + 1;
    }

    /// <summary>Makes a replay's tracked spawns resolvable through their receipts.</summary>
    internal static void Publish(List<(long PendingId, Entity<TWorld> Entity)> publications)
    {
        lock (Sync)
        {
            _results ??= [];
            foreach (var publication in publications) _results.Add(publication.PendingId, publication.Entity);
        }
    }

    /// <summary>Returns the entity spawned for the id and forgets it, so a receipt resolves once.</summary>
    internal static Entity<TWorld> Resolve(long pendingId, int archetypeId)
    {
        WorldState<TWorld>.ThrowIfInactive();
        lock (Sync)
        {
            if (pendingId == 0 || _results is null || !_results.Remove(pendingId, out var result) || result.ArchetypeId != archetypeId)
                throw new InvalidOperationException("The pending entity has not completed or was already resolved.");

            return result;
        }
    }

    /// <summary>Forgets every unresolved result when the world is released.</summary>
    internal static void Clear()
    {
        lock (Sync) _results = null;
    }
}
