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

/// <summary>One component's array for one archetype in one world. Its archetype's storage calls it for every structural change.</summary>
internal abstract class ComponentStorage<TWorld> where TWorld : struct, IWorld
{
    internal abstract Array Copy(int capacity);

    internal abstract void Publish(Array items);

    internal abstract void Reset(int slot);

    internal abstract void Clear();
}

/// <summary>
/// Also keeps the component's per-world <see cref="ComponentTable{TWorld, TComponent}"/> entry for its archetype (D29) and its entry in the world-agnostic
/// <see cref="ComponentTable{TComponent}"/> in step with the array.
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
        ComponentTable<TWorld, TComponent>.Attach(archetypeId, archetypeCount, items);
        ComponentTable<TComponent>.Attach(_worldId, archetypeId, ProgramState.Schema.Worlds.Count, archetypeCount, items);
    }

    internal override Array Copy(int capacity) => StorageArrays.Copy(ComponentArray<TWorld, TArchetype, TComponent>.Items, capacity);

    internal override void Publish(Array items)
    {
        var typed = (TComponent[])items;
        ComponentArray<TWorld, TArchetype, TComponent>.Items = typed;
        ComponentTable<TWorld, TComponent>.Publish(_archetypeId, typed);
        ComponentTable<TComponent>.Publish(_worldId, _archetypeId, typed);
    }

    internal override void Reset(int slot) => ComponentArray<TWorld, TArchetype, TComponent>.Items[slot] = default;

    /// <summary>Releases the array when the world is disposed, and detaches the archetype from the component's tables.</summary>
    internal override void Clear()
    {
        ComponentArray<TWorld, TArchetype, TComponent>.Items = Array.Empty<TComponent>();
        ComponentTable<TWorld, TComponent>.Publish(_archetypeId, null);
        ComponentTable<TComponent>.Publish(_worldId, _archetypeId, null);
    }
}

/// <summary>Storage arrays copied for a replay before any of them is published, so a failed allocation publishes nothing.</summary>
internal sealed class PreparedStorage(uint[]? generations, FreeSlot[]? freeSlots, Array[]? components, PreparedBits? bits)
{
    internal uint[]? Generations { get; } = generations;

    internal FreeSlot[]? FreeSlots { get; } = freeSlots;

    internal Array[]? Components { get; } = components;

    internal PreparedBits? Bits { get; } = bits;
}

/// <summary>An archetype's bit arrays grown to a new capacity: alive, all-zero, and one per tag in tag id order (entity tags spec P13).</summary>
internal sealed record PreparedBits(ulong[] Alive, ulong[] Zero, ulong[][] Tags);

/// <summary>
/// One archetype's storage in one world, built from the runtime schema when the world is created. Structural operations go through it; queries and bare
/// component access read the closed static arrays directly.
/// </summary>
internal abstract class ArchetypeStorage<TWorld>(int id, ComponentStorage<TWorld>[] components, DestructorInvoker<TWorld>[] destructors, TagStorage<TWorld>[] tags)
    where TWorld : struct, IWorld
{
    internal int Id { get; } = id;

    protected ComponentStorage<TWorld>[] Components { get; } = components;

    /// <summary>One bit array per tag, in tag id order; empty when the archetype has no tags.</summary>
    protected TagStorage<TWorld>[] Tags { get; } = tags;

    /// <summary>One invoker per destructor component; empty when the archetype has none, which keeps its destroys on the plain path (P6).</summary>
    internal DestructorInvoker<TWorld>[] Destructors { get; } = destructors;

    internal abstract int ActiveCount { get; }

    internal abstract int UsedLength { get; }

    /// <summary>The batches a query of <paramref name="batchSize"/> schedules over this archetype: <c>ceil(UsedLength / batchSize)</c> (batched queries spec C2).</summary>
    internal int GetBatchCount(int batchSize) => StorageArrays.GetBatchCount(UsedLength, batchSize);

    internal abstract int FreeSlotCount { get; }

    /// <summary>Runs a cross-archetype query's loop over this archetype's slots, with the archetype's type closed for the loop.</summary>
    internal abstract void ExecuteRange<TJob>(TJob job, int start, int end) where TJob : struct, IArchetypeRangeJob;

    internal abstract bool IsAlive(int slot, uint generation);

    /// <summary>The generation of the entity in a used slot, or 0 when the slot is free.</summary>
    internal abstract uint GetGeneration(int slot);

    internal abstract PreparedStorage Prepare(int requiredCapacity, int requiredFreeSlotCapacity);

    internal abstract void Publish(PreparedStorage prepared);

    internal abstract (int Slot, uint Generation) SpawnPrepared();

    /// <summary>Frees a live slot, growing the free-slot list as needed. The caller checks liveness and runs destructors first.</summary>
    internal abstract void DestroyDirect(int slot, uint generation);

    internal abstract void DestroyPrepared(int slot, uint generation);

    internal abstract void Clear();
}

internal sealed class ArchetypeStorage<TWorld, TArchetype>(int id, ComponentStorage<TWorld>[] components, DestructorInvoker<TWorld>[] destructors, TagStorage<TWorld>[] tags)
    : ArchetypeStorage<TWorld>(id, components, destructors, tags)
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
{
    internal override int ActiveCount => ArchetypeState<TWorld, TArchetype>.ActiveCount;

    internal override int UsedLength => ArchetypeState<TWorld, TArchetype>.UsedLength;

    internal override void ExecuteRange<TJob>(TJob job, int start, int end) => job.ExecuteRange<TArchetype>(Id, start, end);

    internal override int FreeSlotCount => ArchetypeState<TWorld, TArchetype>.FreeSlotCount;

    internal override bool IsAlive(int slot, uint generation) =>
        (uint)slot < (uint)ArchetypeState<TWorld, TArchetype>.UsedLength && generation != 0 &&
        Volatile.Read(ref ArchetypeState<TWorld, TArchetype>.Generations[slot]) == generation;

    internal override uint GetGeneration(int slot) => Volatile.Read(ref ArchetypeState<TWorld, TArchetype>.Generations[slot]);

    internal Entity<TWorld, TArchetype> SpawnDirect()
    {
        if (ArchetypeState<TWorld, TArchetype>.FreeSlotCount == 0)
        {
            EnsureCapacity(ArchetypeState<TWorld, TArchetype>.UsedLength + 1);
        }

        var (slot, generation) = Spawn(resetSlot: false);
        return new(slot, generation);
    }

    internal override (int Slot, uint Generation) SpawnPrepared() => Spawn(resetSlot: true);

    internal override void DestroyDirect(int slot, uint generation)
    {
        EnsureFreeSlotCapacity(generation);
        DestroyPrepared(slot, generation);
    }

    internal override void DestroyPrepared(int slot, uint generation)
    {
        var nextGeneration = generation + 1;
        if (nextGeneration != 0 && ArchetypeState<TWorld, TArchetype>.FreeSlotCount == ArchetypeState<TWorld, TArchetype>.FreeSlots.Length)
        {
            throw new InvalidOperationException("Buffered mutation replay did not prepare enough free-slot capacity.");
        }

        ResetSlot(slot);
        TagBits.ClearUnsynchronized(ArchetypeState<TWorld, TArchetype>.AliveWords, slot);
        Volatile.Write(ref ArchetypeState<TWorld, TArchetype>.Generations[slot], 0);
        ArchetypeState<TWorld, TArchetype>.ActiveCount--;

        if (nextGeneration != 0)
        {
            var count = ArchetypeState<TWorld, TArchetype>.FreeSlotCount;
            ArchetypeState<TWorld, TArchetype>.FreeSlots[count] = new(slot, nextGeneration);
            ArchetypeState<TWorld, TArchetype>.FreeSlotCount = count + 1;
        }
    }

    internal override PreparedStorage Prepare(int requiredCapacity, int requiredFreeSlotCapacity)
    {
        var capacity = GetGrowthCapacity(requiredCapacity);
        var freeSlots = requiredFreeSlotCapacity <= ArchetypeState<TWorld, TArchetype>.FreeSlots.Length
            ? null
            : StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.FreeSlots, Math.Max(16, requiredFreeSlotCapacity));
        if (capacity == 0)
        {
            return new(null, freeSlots, null, null);
        }

        var generations = StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.Generations, capacity);
        var components = new Array[Components.Length];
        for (var index = 0; index < components.Length; index++)
        {
            components[index] = Components[index].Copy(capacity);
        }

        return new(generations, freeSlots, components, CopyBits(capacity));
    }

    internal override void Publish(PreparedStorage prepared)
    {
        if (prepared.Generations is not null)
        {
            ArchetypeState<TWorld, TArchetype>.Generations = prepared.Generations;
            for (var index = 0; index < Components.Length; index++)
            {
                Components[index].Publish(prepared.Components![index]);
            }

            PublishBits(prepared.Bits!);
        }

        if (prepared.FreeSlots is not null)
        {
            ArchetypeState<TWorld, TArchetype>.FreeSlots = prepared.FreeSlots;
        }
    }

    internal override void Clear()
    {
        foreach (var component in Components)
        {
            component.Clear();
        }

        // The bit arrays do not survive a world lifetime (P13); the lookup tables forget the archetype as the component tables do.
        ArchetypeState<TWorld, TArchetype>.AliveWords = Array.Empty<ulong>();
        ArchetypeState<TWorld, TArchetype>.ZeroWords = Array.Empty<ulong>();
        foreach (var tag in Tags)
        {
            tag.Publish(null);
        }

        var usedLength = ArchetypeState<TWorld, TArchetype>.UsedLength;
        if (ArchetypeState<TWorld, TArchetype>.GenerationHistory.Length < usedLength)
        {
            Array.Resize(ref ArchetypeState<TWorld, TArchetype>.GenerationHistory, usedLength);
        }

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
        ArchetypeState<TWorld, TArchetype>.FreeSlots = Array.Empty<FreeSlot>();
        ArchetypeState<TWorld, TArchetype>.FreeSlotCount = 0;
        ArchetypeState<TWorld, TArchetype>.Generations = Array.Empty<uint>();
        ArchetypeState<TWorld, TArchetype>.UsedLength = 0;
    }

    private void EnsureCapacity(int requiredCapacity)
    {
        var capacity = GetGrowthCapacity(requiredCapacity);
        if (capacity == 0)
        {
            return;
        }

        var generations = StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.Generations, capacity);
        var components = new Array[Components.Length];
        for (var index = 0; index < components.Length; index++)
        {
            components[index] = Components[index].Copy(capacity);
        }

        var bits = CopyBits(capacity);
        ArchetypeState<TWorld, TArchetype>.Generations = generations;
        for (var index = 0; index < components.Length; index++)
        {
            Components[index].Publish(components[index]);
        }

        PublishBits(bits);
    }

    /// <summary>The bit arrays grown to cover <paramref name="capacity"/> slots, allocated before anything is published.</summary>
    private PreparedBits CopyBits(int capacity)
    {
        var wordCount = TagBits.WordCount(capacity);
        var tags = new ulong[Tags.Length][];
        for (var index = 0; index < tags.Length; index++)
        {
            tags[index] = Tags[index].Copy(wordCount);
        }

        return new(StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.AliveWords, wordCount), new ulong[wordCount], tags);
    }

    private void PublishBits(PreparedBits bits)
    {
        ArchetypeState<TWorld, TArchetype>.AliveWords = bits.Alive;
        ArchetypeState<TWorld, TArchetype>.ZeroWords = bits.Zero;
        for (var index = 0; index < Tags.Length; index++)
        {
            Tags[index].Publish(bits.Tags[index]);
        }
    }

    private void EnsureFreeSlotCapacity(uint generation)
    {
        if (generation == uint.MaxValue)
        {
            return;
        }

        var count = ArchetypeState<TWorld, TArchetype>.FreeSlotCount;
        if (count == ArchetypeState<TWorld, TArchetype>.FreeSlots.Length)
        {
            Array.Resize(ref ArchetypeState<TWorld, TArchetype>.FreeSlots, Math.Max(16, count * 2));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (int Slot, uint Generation) Spawn(bool resetSlot)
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
            var history = ArchetypeState<TWorld, TArchetype>.GenerationHistory;
            do
            {
                slot = ArchetypeState<TWorld, TArchetype>.UsedLength++;
                generation = slot < history.Length ? unchecked(history[slot] + 1) : 1;
            }
            while (generation == 0);
        }

        if (resetSlot)
        {
            ResetSlot(slot);
        }

        Volatile.Write(ref ArchetypeState<TWorld, TArchetype>.Generations[slot], generation);
        TagBits.SetUnsynchronized(ArchetypeState<TWorld, TArchetype>.AliveWords, slot);
        ArchetypeState<TWorld, TArchetype>.ActiveCount++;
        return (slot, generation);
    }

    private void ResetSlot(int slot)
    {
        foreach (var component in Components)
        {
            component.Reset(slot);
        }

        foreach (var tag in Tags)
        {
            tag.Reset(slot);
        }
    }

    /// <summary>The capacity to grow to, or 0 when the arrays already fit. Retired slots that the growth would reach count as extra required slots.</summary>
    private static int GetGrowthCapacity(int requiredCapacity)
    {
        var history = ArchetypeState<TWorld, TArchetype>.GenerationHistory;
        for (var slot = ArchetypeState<TWorld, TArchetype>.UsedLength; slot < requiredCapacity && slot < history.Length; slot++)
        {
            if (history[slot] == uint.MaxValue)
            {
                requiredCapacity = checked(requiredCapacity + 1);
            }
        }

        if (requiredCapacity <= ArchetypeState<TWorld, TArchetype>.Generations.Length)
        {
            return 0;
        }

        if (requiredCapacity <= StorageArrays.MinimumCapacity)
        {
            return StorageArrays.MinimumCapacity;
        }

        var capacity = BitOperations.RoundUpToPowerOf2((uint)requiredCapacity);
        if (capacity == 0 || capacity > Array.MaxLength)
        {
            throw new OutOfMemoryException($"StarEcs cannot grow an archetype to {requiredCapacity} slots.");
        }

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

    /// <summary><c>ceil(usedLength / batchSize)</c>: the batches covering the used slots. The batch size is a power of two from 1 to 256 (batched queries spec D1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int GetBatchCount(int usedLength, int batchSize) => (int)(((long)usedLength + batchSize - 1) / batchSize);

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
        Destruction<TWorld>.ThrowIfRunning();
        // A none handle names no archetype, so it is rejected before its archetype id is used.
        if (generation == 0)
        {
            throw new InvalidEntityException();
        }

        ArchetypeStorage<TWorld> storage = WorldState<TWorld>.GetStorage(archetypeId);
        if (!storage.IsAlive(slot, generation))
        {
            throw new InvalidEntityException();
        }

        Destruction<TWorld>.Destroy(storage, slot, generation);
    }
}

internal static class DirectStorage<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    internal static Entity<TWorld, TArchetype> Spawn()
    {
        WorldState<TWorld>.ThrowIfInactive();
        Destruction<TWorld>.ThrowIfRunning();
        return WorldState<TWorld>.GetStorage<TArchetype>().SpawnDirect();
    }

    internal static void Destroy(Entity<TWorld, TArchetype> entity)
    {
        WorldState<TWorld>.ThrowIfInactive();
        Destruction<TWorld>.ThrowIfRunning();
        var storage = WorldState<TWorld>.GetStorage<TArchetype>();
        if (!storage.IsAlive(entity.Slot, entity.Generation))
        {
            throw new InvalidEntityException();
        }

        Destruction<TWorld>.Destroy(storage, entity.Slot, entity.Generation);
    }
}

/// <summary>
/// One component's arrays in one world, indexed by runtime archetype id (D29). An entry is the archetype's current array when the archetype has the
/// component and null otherwise. Storage updates an entry wherever it publishes or clears that array, so <see cref="Entity{TWorld}"/> needs no lookup.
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

/// <summary>
/// One component's arrays in every world, indexed by world id times the archetype count plus archetype id, for the plain <see cref="Entity"/>. Storage
/// keeps it in step with the per-world <see cref="ComponentTable{TWorld, TComponent}"/>, so a plain handle pays one more array read than a world handle.
/// </summary>
internal static class ComponentTable<TComponent> where TComponent : struct
{
    private static readonly Lock Sync = new();
    private static Table _table = new([], 0);

    internal static TComponent[]? Find(int worldId, int archetypeId)
    {
        Table table = Volatile.Read(ref _table);
        int index = worldId * table.ArchetypeCount + archetypeId;
        return (uint)index < (uint)table.Arrays.Length ? table.Arrays[index] : null;
    }

    /// <summary>Marks the archetype as having the component when a world's storage is created. A schema with different counts gets a new table, which only happens while no world is active.</summary>
    internal static void Attach(int worldId, int archetypeId, int worldCount, int archetypeCount, TComponent[] items)
    {
        lock (Sync)
        {
            Table table = _table;
            if (table.ArchetypeCount != archetypeCount || table.Arrays.Length != worldCount * archetypeCount)
            {
                table = new Table(new TComponent[]?[worldCount * archetypeCount], archetypeCount);
                Volatile.Write(ref _table, table);
            }

            table.Arrays[worldId * archetypeCount + archetypeId] = items;
        }
    }

    internal static void Publish(int worldId, int archetypeId, TComponent[]? items)
    {
        Table table = Volatile.Read(ref _table);
        table.Arrays[worldId * table.ArchetypeCount + archetypeId] = items;
    }

    private sealed record Table(TComponent[]?[] Arrays, int ArchetypeCount);
}
