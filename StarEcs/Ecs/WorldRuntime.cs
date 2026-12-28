namespace StarEcs;

/// <summary>
/// One active world's operations for the plain <see cref="Entity"/>, which knows its world only by runtime id. Creating a world registers its runtime and
/// disposing it unregisters it; the sealed subclass forwards to the world's static state, as <see cref="ArchetypeStorage{TWorld, TArchetype}"/> does.
/// </summary>
internal abstract class WorldRuntime
{
    private static readonly Lock Sync = new();
    private static WorldRuntime?[] _active = [];

    /// <summary>The runtime of the active world with this id. A world that is not active throws, as <see cref="WorldState{TWorld}.ThrowIfInactive"/> does.</summary>
    internal static WorldRuntime Get(int worldId)
    {
        WorldRuntime?[] active = Volatile.Read(ref _active);
        WorldRuntime? runtime = (uint)worldId < (uint)active.Length ? Volatile.Read(ref active[worldId]) : null;
        return runtime ?? throw new InvalidOperationException($"World {EntityHandle.DescribeWorld(worldId)} is not active.");
    }

    /// <summary>Registers the runtime of a world being created. A schema with another world count gets a new registry, which only happens while no world is active.</summary>
    internal static void Register(int worldId, WorldRuntime runtime)
    {
        lock (Sync)
        {
            int count = ProgramState.Schema.Worlds.Count;
            if (_active.Length != count) Volatile.Write(ref _active, new WorldRuntime?[count]);
            Volatile.Write(ref _active[worldId], runtime);
        }
    }

    internal static void Unregister(int worldId)
    {
        lock (Sync)
            if ((uint)worldId < (uint)_active.Length) Volatile.Write(ref _active[worldId], null);
    }

    internal abstract void ThrowIfInactive();

    internal abstract bool IsAlive(int archetypeId, int slot, uint generation);

    /// <inheritdoc cref="LivenessChecks.ThrowIfDead{TWorld}" />
    internal abstract void ThrowIfDead(int archetypeId, int slot, uint generation);

    internal abstract void DestroyDirect(int archetypeId, int slot, uint generation);

    internal abstract void DestroyBuffered(int archetypeId, int slot, uint generation);
}

internal sealed class WorldRuntime<TWorld> : WorldRuntime where TWorld : struct, IWorld
{
    internal override void ThrowIfInactive() => WorldState<TWorld>.ThrowIfInactive();

    internal override bool IsAlive(int archetypeId, int slot, uint generation)
    {
        WorldState<TWorld>.ThrowIfInactive();
        return WorldState<TWorld>.GetStorage(archetypeId).IsAlive(slot, generation);
    }

    internal override void ThrowIfDead(int archetypeId, int slot, uint generation) => LivenessChecks.ThrowIfDead<TWorld>(archetypeId, slot, generation);

    internal override void DestroyDirect(int archetypeId, int slot, uint generation) => UntypedStorage<TWorld>.Destroy(archetypeId, slot, generation);

    internal override void DestroyBuffered(int archetypeId, int slot, uint generation) => WorldState<TWorld>.GetDefaultBuffer().Destroy(archetypeId, slot, generation);
}
