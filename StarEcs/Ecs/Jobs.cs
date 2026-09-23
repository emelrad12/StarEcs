using System.ComponentModel;
using System.Runtime.CompilerServices;
using StarEcs.Scheduling;

namespace StarEcs;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedQuery
{
    public static void ValidateWorld<TWorld>() => WorldState<TWorld>.ThrowIfInactive();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetActiveCount<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => ArchetypeState<TWorld, TArchetype>.ActiveCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetUsedLength<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => ArchetypeState<TWorld, TArchetype>.UsedLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint[] GetGenerations<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        ArchetypeState<TWorld, TArchetype>.Generations;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TComponent[] GetComponents<TWorld, TArchetype, TComponent>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => ComponentArray<TWorld, TArchetype, TComponent>.Items;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity<TWorld, TArchetype> CreateEntity<TWorld, TArchetype>(int slot, uint generation) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        new(slot, generation);

    public static JobHandle Schedule<TWorld, TJob>(TJob job, int end) where TJob : struct, IRangeJob => Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, 0, end);
}
