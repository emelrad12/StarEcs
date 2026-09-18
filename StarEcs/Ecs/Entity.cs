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

    public bool IsAlive => throw new NotSupportedException();

    public ref TComponent Get<TComponent>() where TComponent : struct => throw new NotSupportedException();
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

    public bool IsAlive => throw new NotSupportedException();

    public ref TComponent Get<TComponent>() where TComponent : struct => throw new NotSupportedException();
}
