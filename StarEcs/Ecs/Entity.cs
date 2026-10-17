using System.Runtime.CompilerServices;

namespace StarEcs;

public readonly struct Entity<TArchetype> where TArchetype : struct, IArchetype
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

    /// <summary>The same entity as an <see cref="AnyEntity"/>. An archetype outside the schema throws.</summary>
    public static implicit operator AnyEntity(Entity<TArchetype> entity) => new(new AnyEntity<MainWorld>(ArchetypeId<TArchetype>.Get(), entity._slot, entity._generation));
}

public readonly struct Entity<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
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

    /// <summary>The same entity as an <see cref="AnyEntity{TWorld}"/>. An archetype outside the schema throws.</summary>
    public static implicit operator AnyEntity<TWorld>(Entity<TWorld, TArchetype> entity) => new(ArchetypeId<TArchetype>.Get(), entity._slot, entity._generation);
}

internal static class EntityStorage<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    internal static bool IsAlive(int slot, uint generation)
    {
        WorldState<TWorld>.ThrowIfInactive();
        ArchetypeId<TArchetype>.Get();
        var generations = ArchetypeState<TWorld, TArchetype>.Generations;
        if ((uint)slot >= (uint)generations.Length || generation == 0)
        {
            return false;
        }

        return Volatile.Read(ref generations[slot]) == generation;
    }
}
