using StarEcs.Scheduling;

namespace StarEcs.Tests.Ecs.GeneratedQuery;

public partial struct EntityWithQueryComponents : IArchetype;

[Component, PartOf(typeof(EntityWithQueryComponents))]
public struct FirstQueryComponent
{
    public int Id;
    public int Value;
}

[Component, PartOf(typeof(EntityWithQueryComponents))]
public struct SecondQueryComponent
{
    public int Value;
}

[Component, PartOf(typeof(EntityWithQueryComponents))]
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

    /// <summary>
    /// The slot the hold queries block at while the test acts: the last of the tests' entities. A Huge query over them is cut into ranges, and the calling thread
    /// runs the first one, at slot 0, before the query method returns; the last range runs on a worker.
    /// </summary>
    internal const int HeldSlot = 64;

    [Query(typeof(EntityWithQueryComponents), Weight = JobWeightHint.Huge)]
    private static void HoldFirstRead<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, in FirstQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
        where TWorld : struct, IWorld
    {
        if (entity.Slot == HeldSlot)
        {
            entered.Signal();
            release.Wait();
        }
    }

    [Query(typeof(EntityWithQueryComponents), Weight = JobWeightHint.Huge)]
    private static void HoldFirstWrite<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref FirstQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
        where TWorld : struct, IWorld
    {
        if (entity.Slot == HeldSlot)
        {
            entered.Signal();
            release.Wait();
        }
    }

    [Query(typeof(EntityWithQueryComponents), Weight = JobWeightHint.Huge)]
    private static void HoldSecondWrite<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref SecondQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
        where TWorld : struct, IWorld
    {
        if (entity.Slot == HeldSlot)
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
    private int _calls;

    public int Calls => _calls;

    [Query(typeof(EntityWithQueryComponents), Weight = JobWeightHint.Huge)]
    private void Hold<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref FirstQueryComponent first) where TWorld : struct, IWorld
    {
        if (entity.Slot == StaticQuerySystem.HeldSlot)
        {
            entered.Signal();
            release.Wait();
        }

        first.Value++;
        Interlocked.Increment(ref _calls);
    }

}

public sealed class QueryCallbackException(int id) : Exception($"Query callback failed for component {id}.")
{
    public int Id { get; } = id;
}
