namespace StarEcs.Tests.Ecs.GeneratedQuery;

[Archetype]
public partial struct EntityWithQueryComponents;

[ComponentOf<EntityWithQueryComponents>]
public struct FirstQueryComponent
{
    public int Id;
    public int Value;
}

[ComponentOf<EntityWithQueryComponents>]
public struct SecondQueryComponent
{
    public int Value;
}

[ComponentOf<EntityWithQueryComponents>]
public struct ManagedQueryComponent
{
    public string? Text;
    public int[]? Values;
}

public static partial class StaticQuerySystem
{
    [Query<EntityWithQueryComponents>]
    private static void Visit<TWorld>(Entity<TWorld, EntityWithQueryComponents> entity, ref FirstQueryComponent first, in SecondQueryComponent second, int multiplier, int[] visits,
        int[] slots, uint[] generations)
    {
        Interlocked.Increment(ref visits[first.Id]);
        slots[first.Id] = entity.Slot;
        generations[first.Id] = entity.Generation;
        first.Value += second.Value * multiplier;
    }

    [Query<EntityWithQueryComponents>]
    private static void HoldFirstRead<TWorld>(in FirstQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
    {
        entered.Signal();
        release.Wait();
    }

    [Query<EntityWithQueryComponents>]
    private static void HoldFirstWrite<TWorld>(ref FirstQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
    {
        entered.Signal();
        release.Wait();
    }

    [Query<EntityWithQueryComponents>]
    private static void HoldSecondWrite<TWorld>(ref SecondQueryComponent _, CountdownEvent entered, ManualResetEventSlim release)
    {
        entered.Signal();
        release.Wait();
    }

    [Query<EntityWithQueryComponents>]
    private static void ReadManaged<TWorld>(ref FirstQueryComponent first, in ManagedQueryComponent managed)
    {
        first.Value = managed.Text!.Length + managed.Values!.Length;
    }

    [Query<EntityWithQueryComponents>]
    private static void WriteManaged<TWorld>(ref ManagedQueryComponent managed, string suffix)
    {
        managed.Text += suffix;
        managed.Values![0]++;
    }

    [Query<EntityWithQueryComponents>]
    private static void ThrowWhenIdMatches<TWorld>(in FirstQueryComponent first, int id)
    {
        if (first.Id == id)
        {
            throw new QueryCallbackException(id);
        }
    }

    // Temporary red-phase scaffolding. The generator replaces these signatures after this contract is approved.
    public static JobHandle VisitQuery<TWorld>(int multiplier, int[] visits, int[] slots, uint[] generations) => throw new NotSupportedException("Generated queries are not implemented.");

    public static JobHandle HoldFirstReadQuery<TWorld>(CountdownEvent entered, ManualResetEventSlim release) => throw new NotSupportedException("Generated queries are not implemented.");

    public static JobHandle HoldFirstWriteQuery<TWorld>(CountdownEvent entered, ManualResetEventSlim release) => throw new NotSupportedException("Generated queries are not implemented.");

    public static JobHandle HoldSecondWriteQuery<TWorld>(CountdownEvent entered, ManualResetEventSlim release) => throw new NotSupportedException("Generated queries are not implemented.");

    public static JobHandle ReadManagedQuery<TWorld>() => throw new NotSupportedException("Generated queries are not implemented.");

    public static JobHandle WriteManagedQuery<TWorld>(string suffix) => throw new NotSupportedException("Generated queries are not implemented.");

    public static JobHandle ThrowWhenIdMatchesQuery<TWorld>(int id) => throw new NotSupportedException("Generated queries are not implemented.");
}

public sealed partial class InstanceQuerySystem(CountdownEvent entered, ManualResetEventSlim release)
{
    public int Calls;

    [Query<EntityWithQueryComponents>]
    private void Hold<TWorld>(ref FirstQueryComponent first)
    {
        entered.Signal();
        release.Wait();
        first.Value++;
        Interlocked.Increment(ref Calls);
    }

    // Temporary red-phase scaffolding. The generator replaces this signature after this contract is approved.
    public JobHandle HoldQuery<TWorld>() => throw new NotSupportedException("Generated queries are not implemented.");
}

public sealed class QueryCallbackException(int id) : Exception($"Query callback failed for component {id}.")
{
    public int Id { get; } = id;
}
