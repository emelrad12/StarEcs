using StarEcs;

namespace StarEcs.Example;

internal static class Program
{
    private static void Main()
    {
        using var ecs = Ecs.Initialize();

        Console.WriteLine("StarEcs Phase 4 example");
        Console.WriteLine("EntityWithOneComponent: SharedComponent");
        Console.WriteLine("EntityWithMultipleComponents: SharedComponent, ValueComponent, ManagedReferenceComponent");

        using (var world = Ecs.CreateWorld())
        {
            Entity<EntityWithMultipleComponents> entity = Ecs.Spawn<EntityWithMultipleComponents>();
            int[] entityVisits = [0];
            entity.Get<SharedComponent>().Value = 42;
            entity.Get<ValueComponent>().Value = 1.5f;
            entity.Get<ManagedReferenceComponent>().Value = "managed data";

            StaticExampleQueries.AddQuery(2).Complete();
            StaticExampleQueries.CountEntityQuery(entityVisits).Complete();
            new InstanceExampleQueries().PrefixQuery("main: ").Complete();

            Console.WriteLine(
                $"MainWorld entity: {entity.Get<SharedComponent>().Value}, {entity.Get<ValueComponent>().Value}, {entity.Get<ManagedReferenceComponent>().Value}, visits {entityVisits[0]}");
            Console.WriteLine($"Alive before destroy: {entity.IsAlive}");
            Ecs.Destroy(entity);
            Console.WriteLine($"Alive after destroy: {entity.IsAlive}");
        }

        using (var world = Ecs.CreateWorld<ExampleWorld>())
        {
            Entity<ExampleWorld, EntityWithMultipleComponents> entity = Ecs.Spawn<ExampleWorld, EntityWithMultipleComponents>();
            int[] entityVisits = [0];
            entity.Get<SharedComponent>().Value = 7;
            entity.Get<ValueComponent>().Value = 2;
            entity.Get<ManagedReferenceComponent>().Value = "managed data";

            StaticExampleQueries.AddQuery<ExampleWorld>(3).Complete();
            StaticExampleQueries.CountEntityQuery<ExampleWorld>(entityVisits).Complete();
            new InstanceExampleQueries().PrefixQuery<ExampleWorld>("typed: ").Complete();

            Console.WriteLine($"Typed world entity: {entity.Get<SharedComponent>().Value}, {entity.Get<ManagedReferenceComponent>().Value}, visits {entityVisits[0]}");
            Ecs.Destroy(entity);
        }
    }
}

public readonly struct ExampleWorld;

[Archetype]
public partial struct EntityWithOneComponent;

[Archetype]
public partial struct EntityWithMultipleComponents;

[ComponentOf<EntityWithOneComponent>]
[ComponentOf<EntityWithMultipleComponents>]
public struct SharedComponent
{
    public int Value;
}

[ComponentOf<EntityWithMultipleComponents>]
public struct ValueComponent
{
    public float Value;
}

[ComponentOf<EntityWithMultipleComponents>]
public struct ManagedReferenceComponent
{
    public string? Value;
}

public static partial class StaticExampleQueries
{
    [Query<EntityWithMultipleComponents>]
    private static void Add(ref SharedComponent shared, in ValueComponent value, int multiplier)
    {
        shared.Value += (int)value.Value * multiplier;
    }

    [Query<EntityWithMultipleComponents>]
    private static void CountEntity<TWorld>(Entity<TWorld, EntityWithMultipleComponents> _, int[] entityVisits)
    {
        Interlocked.Increment(ref entityVisits[0]);
    }
}

public sealed partial class InstanceExampleQueries
{
    [Query<EntityWithMultipleComponents>]
    private void Prefix(ref ManagedReferenceComponent managed, string prefix)
    {
        managed.Value = prefix + managed.Value;
    }
}
