using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs;

internal static class ComponentArray<TWorld, TArchetype, TComponent> where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct
{
    internal static TComponent[] Items = Array.Empty<TComponent>();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref TComponent GetUnchecked(int slot) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Items), slot);
}

internal static class ArchetypeState<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    internal static int ActiveCount;
    internal static FreeSlot[] FreeSlots = Array.Empty<FreeSlot>();
    internal static int FreeSlotCount;
    internal static uint[] Generations = Array.Empty<uint>();

    // The generation each open reservation will commit, per slot, or 0 when the slot is not reserved. A reserved slot keeps generation 0 and a clear alive
    // bit, so only this array tells an open reservation from a closed one.
    internal static uint[] Reserved = Array.Empty<uint>();

    // Direct reservations opened and not yet committed or aborted. Structural operations on an archetype are exclusive, so a plain int suffices.
    internal static int OpenReservations;

    // Last issued generation across completed lifetimes; uint.MaxValue permanently retires a slot.
    internal static uint[] GenerationHistory = Array.Empty<uint>();
    internal static int UsedLength;

    /// <summary>
    /// One bit per slot, set while the slot is live (entity tags spec C15, P13). Its word count is the capacity in words rounded up to a multiple of 4, as for
    /// every bit array of the archetype.
    /// </summary>
    internal static ulong[] AliveWords = Array.Empty<ulong>();

    /// <summary>All-zero words of the archetype's word count, read for an excluded tag the archetype lacks so every archetype runs one loop shape (P16).</summary>
    internal static ulong[] ZeroWords = Array.Empty<ulong>();
}

/// <summary>One tag's bits in one archetype in one world, one bit per slot (entity tags spec C14, P13, P14). Null while the archetype lacks the tag.</summary>
internal static class TagArray<TWorld, TArchetype, TTag> where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TTag : struct
{
    internal static ulong[]? Words;
}

internal readonly record struct FreeSlot(int Slot, uint NextGeneration);

/// <summary>One component's array, or columns, for one archetype in one world. Its archetype's storage calls it for every structural change.</summary>
internal abstract class ComponentStorage<TWorld> where TWorld : struct, IWorld
{
    /// <summary>Replaces the component's storage with one of <paramref name="capacity"/> slots holding the same values, and publishes it to every reader.</summary>
    internal abstract void Grow(int capacity);

    internal abstract void Reset(int slot);

    internal abstract void Clear();
}

/// <summary>
/// Also keeps the component's per-world <see cref="ArchetypeTable{TWorld, TMember, TItem}"/> entry for its archetype (D29) and its entry in the world-agnostic
/// <see cref="ArchetypeTable{TMember, TItem}"/> in step with the array.
/// </summary>
internal sealed class ComponentStorage<TWorld, TArchetype, TComponent> : ComponentStorage<TWorld> where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct
{
    private readonly int _worldId;
    private readonly int _archetypeId;

    public ComponentStorage(int archetypeId, int archetypeCount)
    {
        _worldId = WorldId<TWorld>.Get();
        _archetypeId = archetypeId;
        TComponent[] items = ComponentArray<TWorld, TArchetype, TComponent>.Items;
        ArchetypeTable<TWorld, TComponent, TComponent[]>.Attach(archetypeId, archetypeCount, items);
        ArchetypeTable<TComponent, TComponent[]>.Attach(_worldId, archetypeId, ProgramState.Schema.Worlds.Count, archetypeCount, items);
    }

    internal override void Grow(int capacity)
    {
        TComponent[] items = StorageArrays.Copy(ComponentArray<TWorld, TArchetype, TComponent>.Items, capacity);
        ComponentArray<TWorld, TArchetype, TComponent>.Items = items;
        ArchetypeTable<TWorld, TComponent, TComponent[]>.Publish(_archetypeId, items);
        ArchetypeTable<TComponent, TComponent[]>.Publish(_worldId, _archetypeId, items);
    }

    internal override void Reset(int slot) => ComponentArray<TWorld, TArchetype, TComponent>.Items[slot] = default;

    /// <summary>Releases the array when the world is disposed, and detaches the archetype from the component's tables.</summary>
    internal override void Clear()
    {
        ComponentArray<TWorld, TArchetype, TComponent>.Items = Array.Empty<TComponent>();
        ArchetypeTable<TWorld, TComponent, TComponent[]>.Publish(_archetypeId, null);
        ArchetypeTable<TComponent, TComponent[]>.Publish(_worldId, _archetypeId, null);
    }
}

/// <summary>
/// One archetype's storage in one world, built from the runtime schema when the world is created. Structural operations go through it; queries and bare
/// component access read the closed static arrays directly.
/// </summary>
internal abstract class ArchetypeStorage<TWorld>(int id, ComponentStorage<TWorld>[] components, DestructorInvoker<TWorld>[] destructors, TagStorage<TWorld>[] tags,
    SpawnValidatorInvoker<TWorld>[] validators, SpawnedInvoker<TWorld>[] spawned)
    where TWorld : struct, IWorld
{
    internal int Id { get; } = id;

    /// <summary>One invoker per component validator and one for the archetype's own; empty when there are none, which keeps commits on the plain path.</summary>
    internal SpawnValidatorInvoker<TWorld>[] Validators { get; } = validators;

    /// <summary>One invoker per component <c>OnSpawned</c> hook and one for the archetype's own; empty when there are none.</summary>
    internal SpawnedInvoker<TWorld>[] Spawned { get; } = spawned;

    protected ComponentStorage<TWorld>[] Components { get; } = components;

    /// <summary>One bit array per tag, in tag id order; empty when the archetype has no tags.</summary>
    protected TagStorage<TWorld>[] Tags { get; } = tags;

    /// <summary>One invoker per destructor component; empty when the archetype has none, which keeps its destroys on the plain path (P6).</summary>
    internal DestructorInvoker<TWorld>[] Destructors { get; } = destructors;

    internal abstract int ActiveCount { get; }

    internal abstract int UsedLength { get; }

    /// <summary>The indices a query of <paramref name="slotsPerIndex"/> schedules over this archetype: <c>ceil(UsedLength / slotsPerIndex)</c> (runtime weight hints spec C7).</summary>
    internal int GetIndexCount(int slotsPerIndex) => StorageArrays.GetIndexCount(UsedLength, slotsPerIndex);

    /// <summary>Runs a cross-archetype query's loop over this archetype's slots, with the archetype's type closed for the loop.</summary>
    internal abstract void ExecuteRange<TJob>(TJob job, int start, int end) where TJob : struct, IArchetypeRangeJob;

    internal abstract bool IsAlive(int slot, uint generation);

    /// <summary>The generation of the entity in a used slot, or 0 when the slot is free.</summary>
    internal abstract uint GetGeneration(int slot);

    /// <summary>Direct reservations of this archetype that are still open.</summary>
    internal abstract int OpenReservations { get; }

    /// <summary>
    /// Takes a free slot and the generation its next entity gets, growing the arrays when none is free, for a direct reservation and a replayed spawn alike.
    /// The slot stays vacant: generation 0, alive bit clear, not counted as active.
    /// </summary>
    internal abstract (int Slot, uint Generation) TakeSlot();

    /// <summary>Makes the entity in a taken slot alive with <paramref name="generation"/>. The caller has run the validators.</summary>
    internal abstract void Activate(int slot, uint generation);

    /// <summary>Resets a taken slot and frees it with the generation after <paramref name="generation"/>, so a kept handle never matches a later occupant.</summary>
    internal abstract void FreeVacant(int slot, uint generation);

    /// <summary>Frees a live slot, growing the free-slot list as needed. The caller checks liveness and runs destructors first.</summary>
    internal abstract void DestroyDirect(int slot, uint generation);

    internal abstract void Clear();
}

internal sealed class ArchetypeStorage<TWorld, TArchetype>(int id, ComponentStorage<TWorld>[] components, DestructorInvoker<TWorld>[] destructors, TagStorage<TWorld>[] tags,
    SpawnValidatorInvoker<TWorld>[] validators, SpawnedInvoker<TWorld>[] spawned)
    : ArchetypeStorage<TWorld>(id, components, destructors, tags, validators, spawned)
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
{
    internal override int ActiveCount => ArchetypeState<TWorld, TArchetype>.ActiveCount;

    internal override int UsedLength => ArchetypeState<TWorld, TArchetype>.UsedLength;

    internal override int OpenReservations => ArchetypeState<TWorld, TArchetype>.OpenReservations;

    internal override void ExecuteRange<TJob>(TJob job, int start, int end) => job.ExecuteRange<TArchetype>(Id, start, end);

    internal override bool IsAlive(int slot, uint generation) =>
        (uint)slot < (uint)ArchetypeState<TWorld, TArchetype>.UsedLength && generation != 0 &&
        Volatile.Read(ref ArchetypeState<TWorld, TArchetype>.Generations[slot]) == generation;

    internal override uint GetGeneration(int slot) => Volatile.Read(ref ArchetypeState<TWorld, TArchetype>.Generations[slot]);

    /// <inheritdoc />
    /// <remarks>A freed slot was reset when its entity was destroyed or its reservation aborted, and a new slot is still default, so neither is reset here.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal override (int Slot, uint Generation) TakeSlot()
    {
        int slot;
        uint generation;
        if (ArchetypeState<TWorld, TArchetype>.FreeSlotCount != 0)
        {
            var freeSlot = ArchetypeState<TWorld, TArchetype>.FreeSlots[--ArchetypeState<TWorld, TArchetype>.FreeSlotCount];
            slot = freeSlot.Slot;
            generation = freeSlot.NextGeneration;
        }
        else
        {
            EnsureCapacity(ArchetypeState<TWorld, TArchetype>.UsedLength + 1);
            var history = ArchetypeState<TWorld, TArchetype>.GenerationHistory;
            do
            {
                slot = ArchetypeState<TWorld, TArchetype>.UsedLength++;
                generation = slot < history.Length ? unchecked(history[slot] + 1) : 1;
            }
            while (generation == 0);
        }

        return (slot, generation);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal override void Activate(int slot, uint generation)
    {
        Volatile.Write(ref ArchetypeState<TWorld, TArchetype>.Generations[slot], generation);
        TagBits.SetUnsynchronized(ArchetypeState<TWorld, TArchetype>.AliveWords, slot);
        ArchetypeState<TWorld, TArchetype>.ActiveCount++;
    }

    internal override void FreeVacant(int slot, uint generation)
    {
        ResetSlot(slot);
        Free(slot, generation);
    }

    internal override void DestroyDirect(int slot, uint generation)
    {
        ResetSlot(slot);
        TagBits.ClearUnsynchronized(ArchetypeState<TWorld, TArchetype>.AliveWords, slot);
        Volatile.Write(ref ArchetypeState<TWorld, TArchetype>.Generations[slot], 0);
        ArchetypeState<TWorld, TArchetype>.ActiveCount--;
        Free(slot, generation);
    }

    /// <summary>Pushes a vacant slot onto the free stack with the generation after <paramref name="generation"/>, or retires it when that would wrap to 0.</summary>
    private static void Free(int slot, uint generation)
    {
        var nextGeneration = generation + 1;
        if (nextGeneration == 0) return;

        var count = ArchetypeState<TWorld, TArchetype>.FreeSlotCount;
        if (count == ArchetypeState<TWorld, TArchetype>.FreeSlots.Length) Array.Resize(ref ArchetypeState<TWorld, TArchetype>.FreeSlots, Math.Max(16, count * 2));
        ArchetypeState<TWorld, TArchetype>.FreeSlots[count] = new(slot, nextGeneration);
        ArchetypeState<TWorld, TArchetype>.FreeSlotCount = count + 1;
    }

    internal override void Clear()
    {
        foreach (var component in Components) component.Clear();

        // The bit arrays do not survive a world lifetime (P13); the lookup tables forget the archetype as the component tables do.
        ArchetypeState<TWorld, TArchetype>.AliveWords = Array.Empty<ulong>();
        ArchetypeState<TWorld, TArchetype>.ZeroWords = Array.Empty<ulong>();
        foreach (var tag in Tags) tag.Publish(null);

        var usedLength = ArchetypeState<TWorld, TArchetype>.UsedLength;
        if (ArchetypeState<TWorld, TArchetype>.GenerationHistory.Length < usedLength)
            Array.Resize(ref ArchetypeState<TWorld, TArchetype>.GenerationHistory, usedLength);

        var history = ArchetypeState<TWorld, TArchetype>.GenerationHistory;
        for (var slot = 0; slot < usedLength; slot++)
        {
            var generation = ArchetypeState<TWorld, TArchetype>.Generations[slot];
            history[slot] = generation == 0 ? uint.MaxValue : generation;
        }

        for (var index = 0; index < ArchetypeState<TWorld, TArchetype>.FreeSlotCount; index++)
        {
            var freeSlot = ArchetypeState<TWorld, TArchetype>.FreeSlots[index];
            history[freeSlot.Slot] = freeSlot.NextGeneration - 1;
        }

        ArchetypeState<TWorld, TArchetype>.ActiveCount = 0;
        ArchetypeState<TWorld, TArchetype>.OpenReservations = 0;
        ArchetypeState<TWorld, TArchetype>.Reserved = Array.Empty<uint>();
        ArchetypeState<TWorld, TArchetype>.FreeSlots = Array.Empty<FreeSlot>();
        ArchetypeState<TWorld, TArchetype>.FreeSlotCount = 0;
        ArchetypeState<TWorld, TArchetype>.Generations = Array.Empty<uint>();
        ArchetypeState<TWorld, TArchetype>.UsedLength = 0;
    }

    /// <summary>
    /// Grows every array of the archetype to fit <paramref name="requiredCapacity"/> slots, one array at a time. An exception partway, such as running out of
    /// memory, leaves the arrays inconsistent, so it faults the world; growth does not stage its arrays to stay all-or-nothing.
    /// </summary>
    private void EnsureCapacity(int requiredCapacity)
    {
        var capacity = GetGrowthCapacity(requiredCapacity);
        if (capacity == 0) return;

        try
        {
            // The bit arrays cover the same slots: alive, all-zero, and one per tag in tag id order (entity tags spec P13).
            var wordCount = TagBits.WordCount(capacity);
            ArchetypeState<TWorld, TArchetype>.Generations = StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.Generations, capacity);
            ArchetypeState<TWorld, TArchetype>.Reserved = StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.Reserved, capacity);
            foreach (var component in Components) component.Grow(capacity);
            ArchetypeState<TWorld, TArchetype>.AliveWords = StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.AliveWords, wordCount);
            ArchetypeState<TWorld, TArchetype>.ZeroWords = new ulong[wordCount];
            foreach (var tag in Tags) tag.Grow(wordCount);
        }
        catch (Exception exception)
        {
            WorldState<TWorld>.Fault(exception);
            throw;
        }
    }

    private void ResetSlot(int slot)
    {
        foreach (var component in Components) component.Reset(slot);
        foreach (var tag in Tags) tag.Reset(slot);
    }

    /// <summary>The capacity to grow to, or 0 when the arrays already fit. Retired slots that the growth would reach count as extra required slots.</summary>
    private static int GetGrowthCapacity(int requiredCapacity)
    {
        var history = ArchetypeState<TWorld, TArchetype>.GenerationHistory;
        for (var slot = ArchetypeState<TWorld, TArchetype>.UsedLength; slot < requiredCapacity && slot < history.Length; slot++)
            if (history[slot] == uint.MaxValue) requiredCapacity = checked(requiredCapacity + 1);

        if (requiredCapacity <= ArchetypeState<TWorld, TArchetype>.Generations.Length) return 0;
        if (requiredCapacity <= StorageArrays.MinimumCapacity) return StorageArrays.MinimumCapacity;
        var capacity = BitOperations.RoundUpToPowerOf2((uint)requiredCapacity);
        if (capacity == 0 || capacity > Array.MaxLength) throw new OutOfMemoryException($"StarEcs cannot grow an archetype to {requiredCapacity} slots.");
        return (int)capacity;
    }
}

internal static class StorageArrays
{
    /// <summary>
    /// An archetype's first capacity. Capacities are powers of two from here, so every capacity is a multiple of the largest query batch (batched queries
    /// spec D7), and every batch and vector piece lies inside the arrays.
    /// </summary>
    internal const int MinimumCapacity = 256;

    /// <summary>
    /// <c>ceil(usedLength / slotsPerIndex)</c>: the indices covering the used slots, one slot each for a per-entity query or one vector piece each, a power of two
    /// from 1 to 256, for a vectorized one (runtime weight hints spec C7).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int GetIndexCount(int usedLength, int slotsPerIndex) => (int)(((long)usedLength + slotsPerIndex - 1) / slotsPerIndex);

    internal static T[] Copy<T>(T[] source, int capacity)
    {
        var replacement = new T[capacity];
        source.CopyTo(replacement, 0);
        return replacement;
    }
}

/// <summary>Direct structural operations on an entity known only by runtime ids, for the world handle and the plain handle's runtime dispatch.</summary>
internal static class UntypedStorage<TWorld> where TWorld : struct, IWorld
{
    internal static void Destroy(int archetypeId, int slot, uint generation)
    {
        WorldState<TWorld>.ThrowIfInactive();
        WorldGuard<TWorld>.ThrowIfEntered();
        // A none handle names no archetype, so it is rejected before its archetype id is used.
        if (generation == 0) throw new InvalidEntityException();
        ArchetypeStorage<TWorld> storage = WorldState<TWorld>.GetStorage(archetypeId);
        if (!storage.IsAlive(slot, generation)) throw new InvalidEntityException();
        Destruction<TWorld>.Destroy(storage, slot, generation);
    }
}

/// <summary>Direct spawns and destroys of one archetype: the paths behind <see cref="Ecs.Spawn{TWorld, TArchetype}"/> and the typed handle's destroy.</summary>
internal static class DirectStorage<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    internal static SpawnReservation<TWorld, TArchetype> Reserve()
    {
        WorldState<TWorld>.ThrowIfInactive();
        WorldGuard<TWorld>.ThrowIfEntered();
        var (slot, generation) = WorldState<TWorld>.GetStorage<TArchetype>().TakeSlot();
        ArchetypeState<TWorld, TArchetype>.Reserved[slot] = generation;
        ArchetypeState<TWorld, TArchetype>.OpenReservations++;
        return new(slot, generation);
    }

    /// <summary>
    /// Validates the reserved entity, then makes it alive and runs its <c>OnSpawned</c> hooks. A failed validation aborts the reservation and throws
    /// <see cref="SpawnValidationException"/>; a validator that throws leaves the reservation open for its <c>Dispose</c> to abort.
    /// </summary>
    internal static Entity<TWorld, TArchetype> Commit(int slot, uint generation)
    {
        WorldState<TWorld>.ThrowIfInactive();
        WorldGuard<TWorld>.ThrowIfEntered();
        var storage = WorldState<TWorld>.GetStorage<TArchetype>();
        if (!IsReserved(slot, generation)) throw new InvalidOperationException("The spawn reservation is not open: it was committed or aborted, or never opened.");

        var entity = new Entity<TWorld>(storage.Id, slot, generation);
        if (storage.Validators.Length != 0 && SpawnHooks<TWorld>.Validate(storage, entity) is { } failures)
        {
            Abort(storage, slot, generation);
            throw new SpawnValidationException(failures);
        }

        ArchetypeState<TWorld, TArchetype>.Reserved[slot] = 0;
        ArchetypeState<TWorld, TArchetype>.OpenReservations--;
        storage.Activate(slot, generation);
        if (storage.Spawned.Length != 0) SpawnHooks<TWorld>.RunSpawned(storage, entity);
        return new(slot, generation);
    }

    /// <summary>
    /// Aborts the reservation if it is still open. After a commit, and on a world that is no longer active or is faulted, it does nothing, so a <c>using</c>
    /// block never hides the error it unwinds from.
    /// </summary>
    internal static void Dispose(int slot, uint generation)
    {
        if (WorldState<TWorld>.IsUsable && IsReserved(slot, generation)) Abort(WorldState<TWorld>.GetStorage<TArchetype>(), slot, generation);
    }

    internal static void Destroy(Entity<TWorld, TArchetype> entity)
    {
        WorldState<TWorld>.ThrowIfInactive();
        WorldGuard<TWorld>.ThrowIfEntered();
        var storage = WorldState<TWorld>.GetStorage<TArchetype>();
        if (!storage.IsAlive(entity.Slot, entity.Generation)) throw new InvalidEntityException();
        Destruction<TWorld>.Destroy(storage, entity.Slot, entity.Generation);
    }

    /// <summary>Whether the slot is reserved for <paramref name="generation"/>, so that reservation is still open.</summary>
    private static bool IsReserved(int slot, uint generation)
    {
        var reserved = ArchetypeState<TWorld, TArchetype>.Reserved;
        return generation != 0 && (uint)slot < (uint)reserved.Length && reserved[slot] == generation;
    }

    private static void Abort(ArchetypeStorage<TWorld> storage, int slot, uint generation)
    {
        ArchetypeState<TWorld, TArchetype>.Reserved[slot] = 0;
        ArchetypeState<TWorld, TArchetype>.OpenReservations--;
        storage.FreeVacant(slot, generation);
    }
}

/// <summary>
/// One member's storage in one world, indexed by runtime archetype id (D29): a component's array, a columnar component's <see cref="ColumnSet"/> (columnar
/// components spec C2), or a tag's bits (entity tags spec P14). An entry is the archetype's current storage when the archetype has the member and null
/// otherwise. Storage updates an entry wherever it publishes or clears that storage, so <see cref="Entity{TWorld}"/> needs no lookup.
/// <typeparamref name="TMember"/> only keys the table; <typeparamref name="TEntry"/> is what an entry holds.
/// </summary>
internal static class ArchetypeTable<TWorld, TMember, TEntry> where TWorld : struct, IWorld where TMember : struct where TEntry : class
{
    private static TEntry?[] _entries = [];

    internal static TEntry? Find(int archetypeId)
    {
        var entries = _entries;
        return (uint)archetypeId < (uint)entries.Length ? entries[archetypeId] : null;
    }

    /// <summary>Marks the archetype as having the member when its world's storage is created. A schema with a different archetype count gets a new table.</summary>
    internal static void Attach(int archetypeId, int archetypeCount, TEntry entry)
    {
        if (_entries.Length != archetypeCount) _entries = new TEntry?[archetypeCount];
        _entries[archetypeId] = entry;
    }

    internal static void Publish(int archetypeId, TEntry? entry) => _entries[archetypeId] = entry;
}

/// <summary>
/// One member's storage in every world, indexed by world id times the archetype count plus archetype id, for the plain <see cref="Entity"/>. Storage keeps
/// it in step with the per-world <see cref="ArchetypeTable{TWorld, TMember, TEntry}"/>, so a plain handle pays one more array read than a world handle.
/// </summary>
internal static class ArchetypeTable<TMember, TEntry> where TMember : struct where TEntry : class
{
    private static readonly Lock Sync = new();
    private static Table _table = new([], 0);

    internal static TEntry? Find(int worldId, int archetypeId)
    {
        Table table = Volatile.Read(ref _table);
        if (worldId < 0 || (uint)archetypeId >= (uint)table.ArchetypeCount) return null;
        long index = (long)worldId * table.ArchetypeCount + archetypeId;
        return (ulong)index < (ulong)table.Entries.Length ? table.Entries[(int)index] : null;
    }

    /// <summary>Marks the archetype as having the member when a world's storage is created. A schema with different counts gets a new table, which only happens while no world is active.</summary>
    internal static void Attach(int worldId, int archetypeId, int worldCount, int archetypeCount, TEntry entry)
    {
        lock (Sync)
        {
            Table table = _table;
            if (table.ArchetypeCount != archetypeCount || table.Entries.Length != worldCount * archetypeCount)
            {
                table = new Table(new TEntry?[worldCount * archetypeCount], archetypeCount);
                Volatile.Write(ref _table, table);
            }

            table.Entries[worldId * archetypeCount + archetypeId] = entry;
        }
    }

    internal static void Publish(int worldId, int archetypeId, TEntry? entry)
    {
        Table table = Volatile.Read(ref _table);
        table.Entries[worldId * table.ArchetypeCount + archetypeId] = entry;
    }

    private sealed record Table(TEntry?[] Entries, int ArchetypeCount);
}
