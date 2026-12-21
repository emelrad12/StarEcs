using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// An entity of <typeparamref name="TArchetype"/> reserved by <see cref="Ecs.Spawn{TWorld, TArchetype}"/>: write its components and tags, then
/// <see cref="Commit"/> it, which runs its validators, makes it alive and runs its <c>OnSpawned</c> hooks. <see cref="Dispose"/> before the commit aborts
/// it, so <c>using</c> never leaves a half-written entity behind. A <c>ref struct</c>, so it cannot outlive the method that opened it.
/// </summary>
/// <remarks>
/// The access members are unchecked like the typed handle's, and the analyzer proves them in the same way. The world counts its open reservations: disposing
/// it with one still open is a fatal error.
/// </remarks>
public readonly ref struct SpawnReservation<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    private readonly int _slot;
    private readonly uint _generation;

    internal SpawnReservation(int slot, uint generation)
    {
        _slot = slot;
        _generation = generation;
    }

    /// <summary>The handle the entity will have once committed. It is not alive until then, but its component and tag access reaches the reserved slot.</summary>
    public Entity<TWorld, TArchetype> Entity => new(_slot, _generation);

    /// <summary>The component's slot, unchecked: the analyzer proves the archetype has it. A columnar component has none; use <see cref="Set{TComponent}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TComponent Get<TComponent>() where TComponent : struct => ref Entity.Get<TComponent>();

    /// <summary>Writes the whole component, unchecked like <see cref="Get{TComponent}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<TComponent>(in TComponent value) where TComponent : struct => Entity.Set(value);

    /// <summary>A copy of the whole component, unchecked like <see cref="Get{TComponent}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TComponent Read<TComponent>() where TComponent : struct => Entity.Read<TComponent>();

    /// <summary>Whether the reserved entity's <typeparamref name="TTag"/> is set. The analyzer proves the archetype declares the tag.</summary>
    public bool HasTag<TTag>() where TTag : struct => Entity.HasTag<TTag>();

    /// <summary>Sets the reserved entity's <typeparamref name="TTag"/>.</summary>
    public void SetTag<TTag>() where TTag : struct => Entity.SetTag<TTag>();

    /// <summary>Clears the reserved entity's <typeparamref name="TTag"/>.</summary>
    public void ClearTag<TTag>() where TTag : struct => Entity.ClearTag<TTag>();

    /// <summary>
    /// Validates the entity, makes it alive, runs its <c>OnSpawned</c> hooks and returns its handle. If any validator fails, the reservation is aborted and
    /// this throws <see cref="SpawnValidationException"/> listing every failure. A reservation that was already committed or aborted throws
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    public Entity<TWorld, TArchetype> Commit() => DirectStorage<TWorld, TArchetype>.Commit(_slot, _generation);

    /// <summary>Aborts the reservation if it is still open: its components and tags are reset and its slot is freed. After a commit it does nothing.</summary>
    public void Dispose() => DirectStorage<TWorld, TArchetype>.Dispose(_slot, _generation);
}
