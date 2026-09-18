using System.Runtime.CompilerServices;

namespace StarEcs;

public readonly struct Entity<TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    private readonly int _slot;
    private readonly uint _generation;

    internal Entity(int slot, uint generation)
    {
        _slot = slot;
        _generation = generation;
    }

    internal int Slot => _slot;

    internal uint Generation => _generation;

    public bool IsAlive => EntityStorage<MainWorld, TArchetype>.IsAlive(_slot, _generation);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TComponent Get<TComponent>() where TComponent : struct => ref ComponentArray<MainWorld, TArchetype, TComponent>.GetUnchecked(_slot);
}

public readonly struct Entity<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    private readonly int _slot;
    private readonly uint _generation;

    internal Entity(int slot, uint generation)
    {
        _slot = slot;
        _generation = generation;
    }

    internal int Slot => _slot;

    internal uint Generation => _generation;

    public bool IsAlive => EntityStorage<TWorld, TArchetype>.IsAlive(_slot, _generation);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TComponent Get<TComponent>() where TComponent : struct => ref ComponentArray<TWorld, TArchetype, TComponent>.GetUnchecked(_slot);
}

internal static class EntityStorage<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal static bool IsAlive(int slot, uint generation)
    {
        WorldState<TWorld>.ThrowIfInactive();
        var generations = ArchetypeState<TWorld, TArchetype>.Generations;
        if ((uint)slot >= (uint)generations.Length || generation == 0)
        {
            return false;
        }

        return Volatile.Read(ref generations[slot]) == generation;
    }
}
