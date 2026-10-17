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

/// <summary>Also keeps the component's per-world <see cref="ComponentTable{TWorld, TComponent}"/> entry for its archetype in step with the array (D29).</summary>
internal sealed class ComponentStorage<TWorld, TArchetype, TComponent> : ComponentStorage<TWorld> where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct
{
    private readonly int _archetypeId;

    public ComponentStorage(int archetypeId, int archetypeCount)
    {
        _archetypeId = archetypeId;
        ComponentTable<TWorld, TComponent>.Attach(archetypeId, archetypeCount, ComponentArray<TWorld, TArchetype, TComponent>.Items);
    }

    internal override Array Copy(int capacity) => StorageArrays.Copy(ComponentArray<TWorld, TArchetype, TComponent>.Items, capacity);

    internal override void Publish(Array items)
    {
        var typed = (TComponent[])items;
        ComponentArray<TWorld, TArchetype, TComponent>.Items = typed;
        ComponentTable<TWorld, TComponent>.Publish(_archetypeId, typed);
    }

    internal override void Reset(int slot) => ComponentArray<TWorld, TArchetype, TComponent>.Items[slot] = default;

    /// <summary>Releases the array when the world is disposed, and detaches the archetype from the component's table.</summary>
    internal override void Clear()
    {
        ComponentArray<TWorld, TArchetype, TComponent>.Items = Array.Empty<TComponent>();
        ComponentTable<TWorld, TComponent>.Publish(_archetypeId, null);
    }
}

/// <summary>Storage arrays copied for a replay before any of them is published, so a failed allocation publishes nothing.</summary>
internal sealed class PreparedStorage(uint[]? generations, FreeSlot[]? freeSlots, Array[]? components)
{
    internal uint[]? Generations { get; } = generations;

    internal FreeSlot[]? FreeSlots { get; } = freeSlots;

    internal Array[]? Components { get; } = components;
}

/// <summary>
/// One archetype's storage in one world, built from the runtime schema when the world is created. Structural operations go through it; queries and bare
/// component access read the closed static arrays directly.
/// </summary>
internal abstract class ArchetypeStorage<TWorld>(int id, ComponentStorage<TWorld>[] components) where TWorld : struct, IWorld
{
    internal int Id { get; } = id;

    protected ComponentStorage<TWorld>[] Components { get; } = components;

    internal abstract int ActiveCount { get; }

    internal abstract int UsedLength { get; }

    internal abstract int FreeSlotCount { get; }

    /// <summary>Runs a cross-archetype query's loop over this archetype's slots, with the archetype's type closed for the loop.</summary>
    internal abstract void ExecuteRange<TJob>(TJob job, int start, int end) where TJob : struct, IArchetypeRangeJob;

    internal abstract bool IsAlive(int slot, uint generation);

    internal abstract PreparedStorage Prepare(int requiredCapacity, int requiredFreeSlotCapacity);

    internal abstract void Publish(PreparedStorage prepared);

    internal abstract (int Slot, uint Generation) SpawnPrepared();

    internal abstract void DestroyPrepared(int slot, uint generation);

    internal abstract void Clear();
}

internal sealed class ArchetypeStorage<TWorld, TArchetype>(int id, ComponentStorage<TWorld>[] components) : ArchetypeStorage<TWorld>(id, components)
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

    internal void DestroyDirect(Entity<TWorld, TArchetype> entity)
    {
        if (!IsAlive(entity.Slot, entity.Generation))
        {
            throw new InvalidEntityException();
        }

        EnsureFreeSlotCapacity(entity.Generation);
        DestroyPrepared(entity.Slot, entity.Generation);
    }

    internal override void DestroyPrepared(int slot, uint generation)
    {
        var nextGeneration = generation + 1;
        if (nextGeneration != 0 && ArchetypeState<TWorld, TArchetype>.FreeSlotCount == ArchetypeState<TWorld, TArchetype>.FreeSlots.Length)
        {
            throw new InvalidOperationException("Buffered mutation replay did not prepare enough free-slot capacity.");
        }

        ResetSlot(slot);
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
            return new(null, freeSlots, null);
        }

        var generations = StorageArrays.Copy(ArchetypeState<TWorld, TArchetype>.Generations, capacity);
        var components = new Array[Components.Length];
        for (var index = 0; index < components.Length; index++)
        {
            components[index] = Components[index].Copy(capacity);
        }

        return new(generations, freeSlots, components);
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

        ArchetypeState<TWorld, TArchetype>.Generations = generations;
        for (var index = 0; index < components.Length; index++)
        {
            Components[index].Publish(components[index]);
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
        ArchetypeState<TWorld, TArchetype>.ActiveCount++;
        return (slot, generation);
    }

    private void ResetSlot(int slot)
    {
        foreach (var component in Components)
        {
            component.Reset(slot);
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

        if (requiredCapacity <= 16)
        {
            return 16;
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
    internal static T[] Copy<T>(T[] source, int capacity)
    {
        var replacement = new T[capacity];
        source.CopyTo(replacement, 0);
        return replacement;
    }
}

internal static class DirectStorage<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    internal static Entity<TWorld, TArchetype> Spawn()
    {
        WorldState<TWorld>.ThrowIfInactive();
        return WorldState<TWorld>.GetStorage<TArchetype>().SpawnDirect();
    }

    internal static void Destroy(Entity<TWorld, TArchetype> entity)
    {
        WorldState<TWorld>.ThrowIfInactive();
        WorldState<TWorld>.GetStorage<TArchetype>().DestroyDirect(entity);
    }
}
