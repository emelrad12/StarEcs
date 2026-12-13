using StarEcs.Scheduling;

namespace StarEcs.Tests.Ecs.GeneratedQuery;

public partial struct EntityWithQueryComponents : IArchetype;

[PartOf(typeof(EntityWithQueryComponents))]
public struct FirstQueryComponent
{
    public int Id;
    public int Value;
}

[PartOf(typeof(EntityWithQueryComponents))]
public struct SecondQueryComponent
{
    public int Value;
}

[PartOf(typeof(EntityWithQueryComponents))]
public struct ManagedQueryComponent
{
    public string? Text;
    public int[]? Values;
}

public static partial class StaticQuerySystem
{
    [Query(typeof(EntityWithQueryComponents))]
    private static void Visit<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref FirstQueryComponent first, in SecondQueryComponent second, int multiplier, int[] visits,
        int[] slots, uint[] generations) where TWorld : struct, IWorld
    {
        Interlocked.Increment(ref visits[first.Id]);
        slots[first.Id] = entity.Slot;
        generations[first.Id] = entity.Generation;
        first.Value += second.Value * multiplier;
    }

    // The hold queries block slot 0 on a worker while the test acts. Batches of 64 cut the tests' two words of entities into two ranges, so the query runs on
    // workers instead of inline on the calling thread (batched queries spec C2).
    [Query(typeof(EntityWithQueryComponents), BatchSize = 64, Weight = JobWeightHint.Huge)]
    private static void HoldFirstRead<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, in FirstQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
        where TWorld : struct, IWorld
    {
        if (entity.Slot == 0)
        {
            entered.Signal();
            release.Wait();
        }
    }

    [Query(typeof(EntityWithQueryComponents), BatchSize = 64, Weight = JobWeightHint.Huge)]
    private static void HoldFirstWrite<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref FirstQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
        where TWorld : struct, IWorld
    {
        if (entity.Slot == 0)
        {
            entered.Signal();
            release.Wait();
        }
    }

    [Query(typeof(EntityWithQueryComponents), BatchSize = 64, Weight = JobWeightHint.Huge)]
    private static void HoldSecondWrite<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref SecondQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
        where TWorld : struct, IWorld
    {
        if (entity.Slot == 0)
        {
            entered.Signal();
            release.Wait();
        }
    }

    [Query(typeof(EntityWithQueryComponents))]
    private static void ReadManaged<TWorld>(ref FirstQueryComponent first, in ManagedQueryComponent managed) where TWorld : struct, IWorld
    {
        first.Value = managed.Text!.Length + managed.Values!.Length;
    }

    [Query(typeof(EntityWithQueryComponents))]
    private static void WriteManaged<TWorld>(ref ManagedQueryComponent managed, string suffix) where TWorld : struct, IWorld
    {
        managed.Text += suffix;
        managed.Values![0]++;
    }

    [Query(typeof(EntityWithQueryComponents))]
    private static void ThrowWhenIdMatches<TWorld>(in FirstQueryComponent first, int id) where TWorld : struct, IWorld
    {
        if (first.Id == id)
        {
            throw new QueryCallbackException(id);
        }
    }

}

public sealed partial class InstanceQuerySystem(CountdownEvent entered, ManualResetEventSlim release)
{
    public int Calls;

    [Query(typeof(EntityWithQueryComponents), BatchSize = 64, Weight = JobWeightHint.Huge)]
    private void Hold<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref FirstQueryComponent first) where TWorld : struct, IWorld
    {
        if (entity.Slot == 0)
        {
            entered.Signal();
            release.Wait();
        }

        first.Value++;
        Interlocked.Increment(ref Calls);
    }

}

public sealed class QueryCallbackException(int id) : Exception($"Query callback failed for component {id}.")
{
    public int Id { get; } = id;
}
