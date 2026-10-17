namespace StarEcs;

/// <summary>
/// An entity of any archetype, for code that works across archetypes it does not know (D12). It carries the archetype's runtime id with the slot and
/// generation. Component access is checked at runtime against the archetype's components; like typed access, it does not check liveness.
/// </summary>
public readonly struct AnyEntity<TWorld> : IEquatable<AnyEntity<TWorld>> where TWorld : struct, IWorld
{
    private readonly int _archetypeId;
    private readonly int _slot;
    private readonly uint _generation;

    internal AnyEntity(int archetypeId, int slot, uint generation)
    {
        _archetypeId = archetypeId;
        _slot = slot;
        _generation = generation;
    }

    /// <summary>Whether the entity is still alive. A default handle is never alive.</summary>
    public bool IsAlive
    {
        get
        {
            if (_generation == 0)
            {
                return false;
            }

            WorldState<TWorld>.ThrowIfInactive();
            return WorldState<TWorld>.GetStorage(_archetypeId).IsAlive(_slot, _generation);
        }
    }

    /// <summary>Whether the entity's archetype has <typeparamref name="TComponent"/>. A type that is no component anywhere answers false.</summary>
    public bool Has<TComponent>() where TComponent : struct
    {
        ThrowIfDefault();
        return ComponentTable<TWorld, TComponent>.Find(_archetypeId) is not null;
    }

    /// <summary>The component's slot. Throws when the entity's archetype lacks <typeparamref name="TComponent"/>.</summary>
    public ref TComponent Get<TComponent>() where TComponent : struct
    {
        ThrowIfDefault();
        TComponent[] items = ComponentTable<TWorld, TComponent>.Find(_archetypeId) ??
            throw new InvalidOperationException($"The entity's archetype has no {typeof(TComponent)} component.");
        return ref items[_slot];
    }

    /// <summary>Converts to a typed entity when the entity belongs to <typeparamref name="TArchetype"/>. An archetype outside the schema throws.</summary>
    public bool TryAs<TArchetype>(out Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetype
    {
        ThrowIfDefault();
        if (ArchetypeId<TArchetype>.Get() == _archetypeId)
        {
            entity = new(_slot, _generation);
            return true;
        }

        entity = default;
        return false;
    }

    public bool Equals(AnyEntity<TWorld> other) => _archetypeId == other._archetypeId && _slot == other._slot && _generation == other._generation;

    public override bool Equals(object? obj) => obj is AnyEntity<TWorld> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_archetypeId, _slot, _generation);

    public static bool operator ==(AnyEntity<TWorld> left, AnyEntity<TWorld> right) => left.Equals(right);

    public static bool operator !=(AnyEntity<TWorld> left, AnyEntity<TWorld> right) => !left.Equals(right);

    private void ThrowIfDefault()
    {
        if (_generation == 0)
        {
            throw new InvalidOperationException("A default AnyEntity refers to no entity.");
        }
    }
}

/// <summary>An entity of any archetype in <see cref="MainWorld"/>, the shorthand for <see cref="AnyEntity{TWorld}"/>.</summary>
public readonly struct AnyEntity : IEquatable<AnyEntity>
{
    private readonly AnyEntity<MainWorld> _entity;

    internal AnyEntity(AnyEntity<MainWorld> entity) => _entity = entity;

    /// <inheritdoc cref="AnyEntity{TWorld}.IsAlive"/>
    public bool IsAlive => _entity.IsAlive;

    /// <inheritdoc cref="AnyEntity{TWorld}.Has{TComponent}"/>
    public bool Has<TComponent>() where TComponent : struct => _entity.Has<TComponent>();

    /// <inheritdoc cref="AnyEntity{TWorld}.Get{TComponent}"/>
    public ref TComponent Get<TComponent>() where TComponent : struct => ref _entity.Get<TComponent>();

    /// <inheritdoc cref="AnyEntity{TWorld}.TryAs{TArchetype}"/>
    public bool TryAs<TArchetype>(out Entity<TArchetype> entity) where TArchetype : struct, IArchetype
    {
        if (_entity.TryAs<TArchetype>(out var typed))
        {
            entity = new(typed.Slot, typed.Generation);
            return true;
        }

        entity = default;
        return false;
    }

    public bool Equals(AnyEntity other) => _entity.Equals(other._entity);

    public override bool Equals(object? obj) => obj is AnyEntity other && Equals(other);

    public override int GetHashCode() => _entity.GetHashCode();

    public static bool operator ==(AnyEntity left, AnyEntity right) => left.Equals(right);

    public static bool operator !=(AnyEntity left, AnyEntity right) => !left.Equals(right);
}

/// <summary>
/// One component's arrays in one world, indexed by runtime archetype id (D29). An entry is the archetype's current array when the archetype has the
/// component and null otherwise. Storage updates an entry wherever it publishes or clears that array, so <see cref="AnyEntity{TWorld}"/> needs no lookup.
/// </summary>
internal static class ComponentTable<TWorld, TComponent> where TWorld : struct, IWorld where TComponent : struct
{
    private static TComponent[]?[] _arrays = [];

    internal static TComponent[]? Find(int archetypeId)
    {
        var arrays = _arrays;
        return (uint)archetypeId < (uint)arrays.Length ? arrays[archetypeId] : null;
    }

    /// <summary>Marks the archetype as having the component when its world's storage is created. A schema with a different archetype count gets a new table.</summary>
    internal static void Attach(int archetypeId, int archetypeCount, TComponent[] items)
    {
        if (_arrays.Length != archetypeCount)
        {
            _arrays = new TComponent[]?[archetypeCount];
        }

        _arrays[archetypeId] = items;
    }

    internal static void Publish(int archetypeId, TComponent[]? items) => _arrays[archetypeId] = items;
}
