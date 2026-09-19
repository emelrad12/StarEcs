using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs;

internal static class ComponentArray<TWorld, TArchetype, TComponent> where TArchetype : struct, IArchetypeSchema<TArchetype> where TComponent : struct
{
    internal static TComponent[] Items = Array.Empty<TComponent>();
    internal static readonly PermissionGate Permission = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref TComponent GetUnchecked(int slot) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Items), slot);
}

internal static class ArchetypeState<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal static int ActiveCount;
    internal static FreeSlot[] FreeSlots = Array.Empty<FreeSlot>();
    internal static int FreeSlotCount;
    internal static uint[] Generations = Array.Empty<uint>();
    // Last issued generation across completed lifetimes; uint.MaxValue permanently retires a slot.
    internal static uint[] GenerationHistory = Array.Empty<uint>();
    internal static readonly PermissionGate StructuralPermission = new();
    internal static int UsedLength;
}

internal readonly record struct FreeSlot(int Slot, uint NextGeneration);

[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedStorage
{
    public static int GetGrowthCapacity<TWorld, TArchetype>(int requiredCapacity) where TArchetype : struct, IArchetypeSchema<TArchetype>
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

    public static uint[] CopyGenerations<TWorld, TArchetype>(int capacity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        Copy(ArchetypeState<TWorld, TArchetype>.Generations, capacity);

    public static TComponent[] CopyComponents<TWorld, TArchetype, TComponent>(int capacity)
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => Copy(ComponentArray<TWorld, TArchetype, TComponent>.Items, capacity);

    internal static FreeSlot[] CopyFreeSlots<TWorld, TArchetype>(int capacity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        Copy(ArchetypeState<TWorld, TArchetype>.FreeSlots, capacity);

    public static void PublishGenerations<TWorld, TArchetype>(uint[] generations) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        ArchetypeState<TWorld, TArchetype>.Generations = generations;

    public static void PublishComponents<TWorld, TArchetype, TComponent>(TComponent[] components)
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => ComponentArray<TWorld, TArchetype, TComponent>.Items = components;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ResetComponent<TWorld, TArchetype, TComponent>(int slot)
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => ComponentArray<TWorld, TArchetype, TComponent>.Items[slot] = default;

    public static void ClearComponent<TWorld, TArchetype, TComponent>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => ComponentArray<TWorld, TArchetype, TComponent>.Items = Array.Empty<TComponent>();

    public static void ClearArchetype<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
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

    private static T[] Copy<T>(T[] source, int capacity)
    {
        var replacement = new T[capacity];
        source.CopyTo(replacement, 0);
        return replacement;
    }
}

internal static class DirectStorage<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal static Entity<TWorld, TArchetype> Spawn()
    {
        WorldState<TWorld>.ThrowIfInactive();
        StorageRegistration<TWorld, TArchetype>.EnsureRegistered();
        EnterStructuralWrite();
        try
        {
            return StorageMutation<TWorld, TArchetype>.SpawnDirect();
        }
        finally
        {
            ArchetypeState<TWorld, TArchetype>.StructuralPermission.ExitWrite();
        }
    }

    internal static void Destroy(Entity<TWorld, TArchetype> entity)
    {
        WorldState<TWorld>.ThrowIfInactive();
        EnterStructuralWrite();
        try
        {
            if (!StorageMutation<TWorld, TArchetype>.IsAlive(entity.Slot, entity.Generation))
            {
                throw new InvalidEntityException();
            }

            StorageMutation<TWorld, TArchetype>.EnsureFreeSlotCapacity(entity.Generation);
            StorageMutation<TWorld, TArchetype>.DestroyPrepared(entity.Slot, entity.Generation);
        }
        finally
        {
            ArchetypeState<TWorld, TArchetype>.StructuralPermission.ExitWrite();
        }
    }

    internal static void Clear()
    {
        EnterStructuralWrite();
        try
        {
            TArchetype.Clear<TWorld>();
        }
        finally
        {
            ArchetypeState<TWorld, TArchetype>.StructuralPermission.ExitWrite();
        }
    }

    private static void EnterStructuralWrite()
    {
        var observedState = ArchetypeState<TWorld, TArchetype>.StructuralPermission.TryEnterWrite();
        if (observedState != 0)
        {
            throw new EcsPermissionException(typeof(TWorld), typeof(TArchetype), null, EcsPermissionAccess.Write, observedState);
        }
    }

}

internal static class StorageMutation<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal static Entity<TWorld, TArchetype> SpawnDirect()
    {
        if (ArchetypeState<TWorld, TArchetype>.FreeSlotCount == 0)
        {
            TArchetype.EnsureCapacity<TWorld>(ArchetypeState<TWorld, TArchetype>.UsedLength + 1);
        }

        return SpawnPrepared(resetSlot: false);
    }

    internal static Entity<TWorld, TArchetype> SpawnPrepared() => SpawnPrepared(resetSlot: true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Entity<TWorld, TArchetype> SpawnPrepared(bool resetSlot)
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
            TArchetype.ResetSlot<TWorld>(slot);
        }

        Volatile.Write(ref ArchetypeState<TWorld, TArchetype>.Generations[slot], generation);
        ArchetypeState<TWorld, TArchetype>.ActiveCount++;
        return new(slot, generation);
    }

    internal static bool IsAlive(int slot, uint generation) =>
        (uint)slot < (uint)ArchetypeState<TWorld, TArchetype>.UsedLength && generation != 0 &&
        Volatile.Read(ref ArchetypeState<TWorld, TArchetype>.Generations[slot]) == generation;

    internal static void DestroyPrepared(int slot, uint generation)
    {
        var nextGeneration = generation + 1;
        if (nextGeneration != 0 && ArchetypeState<TWorld, TArchetype>.FreeSlotCount == ArchetypeState<TWorld, TArchetype>.FreeSlots.Length)
        {
            throw new InvalidOperationException("Buffered mutation replay did not prepare enough free-slot capacity.");
        }

        TArchetype.ResetSlot<TWorld>(slot);
        Volatile.Write(ref ArchetypeState<TWorld, TArchetype>.Generations[slot], 0);
        ArchetypeState<TWorld, TArchetype>.ActiveCount--;

        if (nextGeneration != 0)
        {
            var count = ArchetypeState<TWorld, TArchetype>.FreeSlotCount;
            ArchetypeState<TWorld, TArchetype>.FreeSlots[count] = new(slot, nextGeneration);
            ArchetypeState<TWorld, TArchetype>.FreeSlotCount = count + 1;
        }
    }

    internal static void EnsureFreeSlotCapacity(uint generation)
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
}

internal static class StorageRegistration<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    private static readonly Action ClearAction = DirectStorage<TWorld, TArchetype>.Clear;
    private static int _registeredWorldVersion;

    internal static void EnsureRegistered()
    {
        var worldVersion = WorldState<TWorld>.Version;
        if (Volatile.Read(ref _registeredWorldVersion) == worldVersion)
        {
            return;
        }

        WorldState<TWorld>.RegisterStorage(TArchetype.Module, TArchetype.LocalId, ClearAction);
        Volatile.Write(ref _registeredWorldVersion, worldVersion);
    }
}
