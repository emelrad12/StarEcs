using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// An entity of any world and archetype, for data that every world shares. It carries the world's and the archetype's runtime ids with the slot and
/// generation, and answers through runtime dispatch on the world id. It narrows to the faster handles with <see cref="As{TWorld}"/> and
/// <see cref="As{TWorld, TArchetype}"/>, and the faster handles widen to it implicitly.
/// </summary>
public readonly struct Entity : IEntity, IEquatable<Entity>
{
    private readonly int _worldId;
    private readonly int _archetypeId;
    private readonly int _slot;
    private readonly uint _generation;

    internal Entity(int worldId, int archetypeId, int slot, uint generation)
    {
        _worldId = worldId;
        _archetypeId = archetypeId;
        _slot = slot;
        _generation = generation;
    }

    internal int WorldId => _worldId;

    internal int ArchetypeId => _archetypeId;

    internal int Slot => _slot;

    internal uint Generation => _generation;

    /// <inheritdoc />
    public bool IsNone => _generation == 0;

    /// <inheritdoc />
    public bool IsAlive => _generation != 0 && WorldRuntime.Get(_worldId).IsAlive(_archetypeId, _slot, _generation);

    /// <inheritdoc />
    public bool Has<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        WorldRuntime.Get(_worldId).ThrowIfInactive();
        return Columnar<TComponent>.IsColumnar
            ? ArchetypeTable<TComponent, ColumnSet>.Find(_worldId, _archetypeId) is not null
            : ArchetypeTable<TComponent, TComponent[]>.Find(_worldId, _archetypeId) is not null;
    }

    /// <inheritdoc />
    public ref TComponent Get<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        if (Columnar<TComponent>.IsColumnar) throw Columnar<TComponent>.NoReference();
        TComponent[]? items = ArchetypeTable<TComponent, TComponent[]>.Find(_worldId, _archetypeId);
        if (items is null)
        {
            WorldRuntime.Get(_worldId).ThrowIfInactive();
            throw Columnar<TComponent>.Missing();
        }

        return ref items[_slot];
    }

    /// <inheritdoc />
    public void Set<TComponent>(in TComponent value) where TComponent : struct
    {
        if (Columnar<TComponent>.IsColumnar)
        {
            Columnar<TComponent>.Store(GeneratedColumns.Locate<TComponent>(this), value);
            return;
        }

        Get<TComponent>() = value;
    }

    /// <inheritdoc />
    public TComponent Read<TComponent>() where TComponent : struct =>
        Columnar<TComponent>.IsColumnar ? Columnar<TComponent>.Load(GeneratedColumns.Locate<TComponent>(this)) : Get<TComponent>();

    /// <inheritdoc />
    public bool ArchetypeHasTag<TTag>() where TTag : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        WorldRuntime.Get(_worldId).ThrowIfInactive();
        return ArchetypeTable<TTag, ulong[]>.Find(_worldId, _archetypeId) is not null;
    }

    /// <inheritdoc />
    public bool HasTag<TTag>() where TTag : struct => TagBits.Has(ref TagWord<TTag>(), _slot);

    /// <inheritdoc />
    public void SetTag<TTag>() where TTag : struct => TagBits.Set(ref TagWord<TTag>(), _slot);

    /// <inheritdoc />
    public void ClearTag<TTag>() where TTag : struct => TagBits.Clear(ref TagWord<TTag>(), _slot);

    /// <summary>The same entity as a world handle. An entity of another world throws; a none handle narrows to none.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity<TWorld> As<TWorld>() where TWorld : struct, IWorld
    {
        if (_generation == 0)
        {
            WorldId<TWorld>.Get();
            return default;
        }

        ThrowIfNotIn<TWorld>();
        return new(_archetypeId, _slot, _generation);
    }

    /// <summary>Narrows to a world handle when the entity belongs to <typeparamref name="TWorld"/>. A none handle narrows to none.</summary>
    public bool TryAs<TWorld>(out Entity<TWorld> entity) where TWorld : struct, IWorld
    {
        if (_generation == 0)
        {
            WorldId<TWorld>.Get();
            entity = default;
            return true;
        }

        if (IsIn<TWorld>())
        {
            entity = new(_archetypeId, _slot, _generation);
            return true;
        }

        entity = default;
        return false;
    }

    /// <summary>The same entity as a typed handle. An entity of another world or archetype throws; a none handle narrows to none.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity<TWorld, TArchetype> As<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        if (_generation == 0)
        {
            WorldId<TWorld>.Get();
            ArchetypeId<TArchetype>.Get();
            return default;
        }

        if (!IsIn<TWorld>() || ArchetypeId<TArchetype>.Get() != _archetypeId) ThrowNotOf<TWorld, TArchetype>();
        return new(_slot, _generation);
    }

    /// <summary>Narrows to a typed handle when the entity belongs to <typeparamref name="TWorld"/> and <typeparamref name="TArchetype"/>. A none handle narrows to none.</summary>
    public bool TryAs<TWorld, TArchetype>(out Entity<TWorld, TArchetype> entity) where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        if (_generation == 0)
        {
            WorldId<TWorld>.Get();
            ArchetypeId<TArchetype>.Get();
            entity = default;
            return true;
        }

        if (IsIn<TWorld>() && ArchetypeId<TArchetype>.Get() == _archetypeId)
        {
            entity = new(_slot, _generation);
            return true;
        }

        entity = default;
        return false;
    }

    public bool Equals(Entity other) => _worldId == other._worldId && _archetypeId == other._archetypeId && _slot == other._slot && _generation == other._generation;

    public override bool Equals(object? obj) => obj is Entity other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_worldId, _archetypeId, _slot, _generation);

    /// <summary>The four ids the handle stores: <c>Entity(world 0, archetype 1, slot 2, generation 3)</c>.</summary>
    public override string ToString() => $"Entity(world {_worldId}, archetype {_archetypeId}, slot {_slot}, generation {_generation})";

    public static bool operator ==(Entity left, Entity right) => left.Equals(right);

    public static bool operator !=(Entity left, Entity right) => !left.Equals(right);

    int IEntity.ArchetypeId => _archetypeId;

    int IEntity.Slot => _slot;

    uint IEntity.Generation => _generation;

    void IEntity.DestroyDirect()
    {
        ThrowIfNoneEntity();
        WorldRuntime.Get(_worldId).DestroyDirect(_archetypeId, _slot, _generation);
    }

    void IEntity.DestroyBuffered()
    {
        ThrowIfNoneEntity();
        WorldRuntime.Get(_worldId).DestroyBuffered(_archetypeId, _slot, _generation);
    }

    private bool IsIn<TWorld>() where TWorld : struct, IWorld => _worldId == WorldId<TWorld>.Get();

    // The throws live outside the As overloads and ThrowIfNotIn, so those stay small enough to inline where a query narrows a stored handle per entity.
    private void ThrowIfNotIn<TWorld>() where TWorld : struct, IWorld
    {
        if (!IsIn<TWorld>()) ThrowNotIn<TWorld>();
    }

    [DoesNotReturn]
    private void ThrowNotIn<TWorld>() where TWorld : struct, IWorld =>
        throw new InvalidOperationException($"The entity belongs to world {EntityHandle.DescribeWorld(_worldId)}, not to world {typeof(TWorld)}.");

    /// <summary>Throws for an entity outside <typeparamref name="TWorld"/> or <typeparamref name="TArchetype"/>, naming the world when that is what differs.</summary>
    [DoesNotReturn]
    private void ThrowNotOf<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        ThrowIfNotIn<TWorld>();
        throw EntityHandle.WrongArchetype<TArchetype>(_archetypeId);
    }

    /// <summary>The word holding this entity's <typeparamref name="TTag"/>, through the table spanning every world. None, an inactive world or a tag the archetype lacks throws.</summary>
    private ref ulong TagWord<TTag>() where TTag : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        ulong[]? words = ArchetypeTable<TTag, ulong[]>.Find(_worldId, _archetypeId);
        if (words is null)
        {
            WorldRuntime.Get(_worldId).ThrowIfInactive();
            throw TagBits.Missing<TTag>(_archetypeId);
        }

        return ref TagBits.Word(words, _slot);
    }

    /// <summary>A none handle names no world to destroy in, so a destroy rejects it as an invalid entity, as the world handle's path does.</summary>
    private void ThrowIfNoneEntity()
    {
        if (_generation == 0) throw new InvalidEntityException();
    }
}

/// <summary>
/// An entity of any archetype in <typeparamref name="TWorld"/>, for code that works across archetypes it does not know (D12). It carries the archetype's
/// runtime id with the slot and generation. Component access is checked at runtime against the archetype's components; like typed access, it does not
/// check liveness. It narrows to the typed handle with <see cref="As{TArchetype}"/> and widens to the plain <see cref="Entity"/> implicitly.
/// </summary>
public readonly struct Entity<TWorld> : IEntity<TWorld>, IEquatable<Entity<TWorld>> where TWorld : struct, IWorld
{
    private readonly int _archetypeId;
    private readonly int _slot;
    private readonly uint _generation;

    internal Entity(int archetypeId, int slot, uint generation)
    {
        _archetypeId = archetypeId;
        _slot = slot;
        _generation = generation;
    }

    internal int ArchetypeId => _archetypeId;

    internal int Slot => _slot;

    internal uint Generation => _generation;

    /// <inheritdoc />
    public bool IsNone => _generation == 0;

    /// <summary>Whether the entity is still alive. A none handle is never alive.</summary>
    public bool IsAlive
    {
        get
        {
            if (_generation == 0) return false;
            WorldState<TWorld>.ThrowIfInactive();
            return WorldState<TWorld>.GetStorage(_archetypeId).IsAlive(_slot, _generation);
        }
    }

    /// <summary>Whether the entity's archetype has <typeparamref name="TComponent"/>. A type that is no component anywhere answers false.</summary>
    public bool Has<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        WorldState<TWorld>.ThrowIfInactive();
        return Columnar<TComponent>.IsColumnar
            ? ArchetypeTable<TWorld, TComponent, ColumnSet>.Find(_archetypeId) is not null
            : ArchetypeTable<TWorld, TComponent, TComponent[]>.Find(_archetypeId) is not null;
    }

    /// <summary>The component's slot. Throws when the entity's archetype lacks <typeparamref name="TComponent"/> or the world is inactive.</summary>
    public ref TComponent Get<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        if (Columnar<TComponent>.IsColumnar) throw Columnar<TComponent>.NoReference();
        TComponent[]? items = ArchetypeTable<TWorld, TComponent, TComponent[]>.Find(_archetypeId);
        if (items is null)
        {
            WorldState<TWorld>.ThrowIfInactive();
            throw Columnar<TComponent>.Missing();
        }

        return ref items[_slot];
    }

    /// <inheritdoc />
    public void Set<TComponent>(in TComponent value) where TComponent : struct
    {
        if (Columnar<TComponent>.IsColumnar)
        {
            Columnar<TComponent>.Store(GeneratedColumns.Locate<TWorld, TComponent>(this), value);
            return;
        }

        Get<TComponent>() = value;
    }

    /// <inheritdoc />
    public TComponent Read<TComponent>() where TComponent : struct =>
        Columnar<TComponent>.IsColumnar ? Columnar<TComponent>.Load(GeneratedColumns.Locate<TWorld, TComponent>(this)) : Get<TComponent>();

    /// <inheritdoc />
    public bool ArchetypeHasTag<TTag>() where TTag : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        WorldState<TWorld>.ThrowIfInactive();
        return ArchetypeTable<TWorld, TTag, ulong[]>.Find(_archetypeId) is not null;
    }

    /// <inheritdoc />
    public bool HasTag<TTag>() where TTag : struct => TagBits.Has(ref TagWord<TTag>(), _slot);

    /// <inheritdoc />
    public void SetTag<TTag>() where TTag : struct => TagBits.Set(ref TagWord<TTag>(), _slot);

    /// <inheritdoc />
    public void ClearTag<TTag>() where TTag : struct => TagBits.Clear(ref TagWord<TTag>(), _slot);

    /// <summary>The same entity as a typed handle. An entity of another archetype throws; a none handle narrows to none. An archetype outside the schema throws.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entity<TWorld, TArchetype> As<TArchetype>() where TArchetype : struct, IArchetype
    {
        int archetypeId = ArchetypeId<TArchetype>.Get();
        if (_generation == 0) return default;
        if (archetypeId != _archetypeId) throw EntityHandle.WrongArchetype<TArchetype>(_archetypeId);
        return new(_slot, _generation);
    }

    /// <summary>Narrows to a typed handle when the entity belongs to <typeparamref name="TArchetype"/>. A none handle narrows to none. An archetype outside the schema throws.</summary>
    public bool TryAs<TArchetype>(out Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetype
    {
        int archetypeId = ArchetypeId<TArchetype>.Get();
        if (_generation == 0)
        {
            entity = default;
            return true;
        }

        if (archetypeId == _archetypeId)
        {
            entity = new(_slot, _generation);
            return true;
        }

        entity = default;
        return false;
    }

    public bool Equals(Entity<TWorld> other) => _archetypeId == other._archetypeId && _slot == other._slot && _generation == other._generation;

    public override bool Equals(object? obj) => obj is Entity<TWorld> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_archetypeId, _slot, _generation);

    /// <summary>The world's name and the ids the handle stores: <c>Entity&lt;MainWorld&gt;(archetype 1, slot 2, generation 3)</c>.</summary>
    public override string ToString() => $"Entity<{typeof(TWorld).Name}>(archetype {_archetypeId}, slot {_slot}, generation {_generation})";

    public static bool operator ==(Entity<TWorld> left, Entity<TWorld> right) => left.Equals(right);

    public static bool operator !=(Entity<TWorld> left, Entity<TWorld> right) => !left.Equals(right);

    /// <summary>The same entity as a plain <see cref="Entity"/>, which adds the world's runtime id. A world outside the schema throws.</summary>
    public static implicit operator Entity(Entity<TWorld> entity)
    {
        int worldId = WorldId<TWorld>.Get();
        return entity._generation == 0 ? default : new(worldId, entity._archetypeId, entity._slot, entity._generation);
    }

    int IEntity.ArchetypeId => _archetypeId;

    int IEntity.Slot => _slot;

    uint IEntity.Generation => _generation;

    void IEntity.DestroyDirect() => UntypedStorage<TWorld>.Destroy(_archetypeId, _slot, _generation);

    void IEntity.DestroyBuffered() => WorldState<TWorld>.GetDefaultBuffer().Destroy(_archetypeId, _slot, _generation);

    /// <summary>The word holding this entity's <typeparamref name="TTag"/>, through the world's table. None, an inactive world or a tag the archetype lacks throws.</summary>
    private ref ulong TagWord<TTag>() where TTag : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        ulong[]? words = ArchetypeTable<TWorld, TTag, ulong[]>.Find(_archetypeId);
        if (words is null)
        {
            WorldState<TWorld>.ThrowIfInactive();
            throw TagBits.Missing<TTag>(_archetypeId);
        }

        return ref TagBits.Word(words, _slot);
    }
}

/// <summary>
/// An entity of <typeparamref name="TArchetype"/> in <typeparamref name="TWorld"/>: the fastest handle. The analyzer proves its component access at compile
/// time (SECS005), and that access checks neither liveness nor none. It widens to <see cref="Entity{TWorld}"/> and to the plain <see cref="Entity"/>
/// implicitly.
/// </summary>
public readonly struct Entity<TWorld, TArchetype> : IEntity<TWorld>, IEquatable<Entity<TWorld, TArchetype>> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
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

    /// <inheritdoc />
    public bool IsNone => _generation == 0;

    public bool IsAlive => EntityStorage<TWorld, TArchetype>.IsAlive(_slot, _generation);

    /// <summary>Whether <typeparamref name="TArchetype"/> has <typeparamref name="TComponent"/>, which its type argument answers. A none handle or inactive world throws.</summary>
    public bool Has<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        WorldState<TWorld>.ThrowIfInactive();
        return Columnar<TComponent>.IsColumnar
            ? ArchetypeTable<TWorld, TComponent, ColumnSet>.Find(ArchetypeId<TArchetype>.Get()) is not null
            : ArchetypeTable<TWorld, TComponent, TComponent[]>.Find(ArchetypeId<TArchetype>.Get()) is not null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TComponent Get<TComponent>() where TComponent : struct
    {
        if (Columnar<TComponent>.IsColumnar) throw Columnar<TComponent>.NoReference();
        return ref ComponentArray<TWorld, TArchetype, TComponent>.GetUnchecked(_slot);
    }

    /// <summary>Writes the whole component, unchecked like <see cref="Get{TComponent}"/>: the analyzer proves the archetype has it (SECS005).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<TComponent>(in TComponent value) where TComponent : struct
    {
        if (Columnar<TComponent>.IsColumnar)
        {
            Columnar<TComponent>.Store(GeneratedColumns.Locate<TWorld, TArchetype, TComponent>(this), value);
            return;
        }

        Get<TComponent>() = value;
    }

    /// <summary>A copy of the whole component, unchecked like <see cref="Get{TComponent}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TComponent Read<TComponent>() where TComponent : struct =>
        Columnar<TComponent>.IsColumnar ? Columnar<TComponent>.Load(GeneratedColumns.Locate<TWorld, TArchetype, TComponent>(this)) : Get<TComponent>();

    /// <summary>Whether <typeparamref name="TArchetype"/> declares <typeparamref name="TTag"/>. A none handle or inactive world throws (C12).</summary>
    public bool ArchetypeHasTag<TTag>() where TTag : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        WorldState<TWorld>.ThrowIfInactive();
        return ArchetypeTable<TWorld, TTag, ulong[]>.Find(ArchetypeId<TArchetype>.Get()) is not null;
    }

    /// <summary>
    /// Whether this entity's <typeparamref name="TTag"/> is set. The analyzer proves the archetype declares the tag (SECS015); the access is bounds-checked
    /// and a none handle throws, but liveness is not checked.
    /// </summary>
    public bool HasTag<TTag>() where TTag : struct => TagBits.Has(ref TagWord<TTag>(), _slot);

    /// <summary>Sets this entity's <typeparamref name="TTag"/> atomically; setting a set tag does nothing. Checked as <see cref="HasTag{TTag}"/> is.</summary>
    public void SetTag<TTag>() where TTag : struct => TagBits.Set(ref TagWord<TTag>(), _slot);

    /// <summary>Clears this entity's <typeparamref name="TTag"/> atomically; clearing a clear tag does nothing. Checked as <see cref="HasTag{TTag}"/> is.</summary>
    public void ClearTag<TTag>() where TTag : struct => TagBits.Clear(ref TagWord<TTag>(), _slot);

    public bool Equals(Entity<TWorld, TArchetype> other) => _slot == other._slot && _generation == other._generation;

    public override bool Equals(object? obj) => obj is Entity<TWorld, TArchetype> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_slot, _generation);

    /// <summary>The type arguments' names and the ids the handle stores: <c>Entity&lt;MainWorld, Ship&gt;(slot 2, generation 3)</c>.</summary>
    public override string ToString() => $"Entity<{typeof(TWorld).Name}, {typeof(TArchetype).Name}>(slot {_slot}, generation {_generation})";

    public static bool operator ==(Entity<TWorld, TArchetype> left, Entity<TWorld, TArchetype> right) => left.Equals(right);

    public static bool operator !=(Entity<TWorld, TArchetype> left, Entity<TWorld, TArchetype> right) => !left.Equals(right);

    /// <summary>The same entity as an <see cref="Entity{TWorld}"/>. An archetype outside the schema throws.</summary>
    public static implicit operator Entity<TWorld>(Entity<TWorld, TArchetype> entity)
    {
        int archetypeId = ArchetypeId<TArchetype>.Get();
        return entity._generation == 0 ? default : new(archetypeId, entity._slot, entity._generation);
    }

    /// <summary>The same entity as a plain <see cref="Entity"/>. An archetype or world outside the schema throws.</summary>
    public static implicit operator Entity(Entity<TWorld, TArchetype> entity)
    {
        int worldId = WorldId<TWorld>.Get();
        int archetypeId = ArchetypeId<TArchetype>.Get();
        return entity._generation == 0 ? default : new(worldId, archetypeId, entity._slot, entity._generation);
    }

    ref TComponent IEntity.Get<TComponent>() => ref GetChecked<TComponent>();

    void IEntity.Set<TComponent>(in TComponent value)
    {
        if (Columnar<TComponent>.IsColumnar)
        {
            Columnar<TComponent>.Store(LocateChecked<TComponent>(), value);
            return;
        }

        GetChecked<TComponent>() = value;
    }

    TComponent IEntity.Read<TComponent>() =>
        Columnar<TComponent>.IsColumnar ? Columnar<TComponent>.Load(LocateChecked<TComponent>()) : GetChecked<TComponent>();

    int IEntity.ArchetypeId => ArchetypeId<TArchetype>.Get();

    int IEntity.Slot => _slot;

    uint IEntity.Generation => _generation;

    void IEntity.DestroyDirect() => DirectStorage<TWorld, TArchetype>.Destroy(this);

    void IEntity.DestroyBuffered() => WorldState<TWorld>.GetDefaultBuffer().Destroy(ArchetypeId<TArchetype>.Get(), _slot, _generation);

    private ref TComponent GetChecked<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        if (Columnar<TComponent>.IsColumnar) throw Columnar<TComponent>.NoReference();
        TComponent[]? items = ArchetypeTable<TWorld, TComponent, TComponent[]>.Find(ArchetypeId<TArchetype>.Get());
        if (items is null)
        {
            WorldState<TWorld>.ThrowIfInactive();
            throw Columnar<TComponent>.Missing();
        }

        return ref items[_slot];
    }

    private ColumnSlot LocateChecked<TComponent>() where TComponent : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        ColumnSet? columns = ArchetypeTable<TWorld, TComponent, ColumnSet>.Find(ArchetypeId<TArchetype>.Get());
        if (columns is null)
        {
            WorldState<TWorld>.ThrowIfInactive();
            throw Columnar<TComponent>.Missing();
        }

        return new(columns, _slot, 1);
    }

    /// <summary>
    /// The word holding this entity's <typeparamref name="TTag"/>, straight from the tag's static bit array (P14). None, a tag the archetype lacks, or an
    /// inactive world throws.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref ulong TagWord<TTag>() where TTag : struct
    {
        EntityHandle.ThrowIfNone(_generation);
        ulong[]? words = TagArray<TWorld, TArchetype, TTag>.Words;
        if (words is null)
        {
            WorldState<TWorld>.ThrowIfInactive();
            throw TagBits.Missing<TArchetype, TTag>();
        }

        return ref TagBits.Word(words, _slot);
    }
}

internal static class EntityStorage<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    internal static bool IsAlive(int slot, uint generation)
    {
        ArchetypeId<TArchetype>.Get();
        if (generation == 0) return false;
        WorldState<TWorld>.ThrowIfInactive();
        var generations = ArchetypeState<TWorld, TArchetype>.Generations;
        return (uint)slot < (uint)generations.Length && Volatile.Read(ref generations[slot]) == generation;
    }
}
