using StarEcs;

namespace StarEcs.Example;

internal static class Program
{
    private static void Main()
    {
        using var ecs = Ecs.Initialize();

        Console.WriteLine("StarEcs Phase 2 example");
        Console.WriteLine("EntityWithOneComponent: SharedComponent");
        Console.WriteLine("EntityWithMultipleComponents: SharedComponent, ValueComponent, ManagedReferenceComponent");

        using (var world = Ecs.CreateWorld())
        {
            Entity<EntityWithMultipleComponents> entity = Ecs.Spawn<EntityWithMultipleComponents>();
            entity.Get<SharedComponent>().Value = 42;
            entity.Get<ValueComponent>().Value = 1.5f;
            entity.Get<ManagedReferenceComponent>().Value = "managed data";

            Console.WriteLine($"MainWorld entity: {entity.Get<SharedComponent>().Value}, {entity.Get<ValueComponent>().Value}, {entity.Get<ManagedReferenceComponent>().Value}");
            Console.WriteLine($"Alive before destroy: {entity.IsAlive}");
            Ecs.Destroy(entity);
            Console.WriteLine($"Alive after destroy: {entity.IsAlive}");
        }

        using (var world = Ecs.CreateWorld<ExampleWorld>())
        {
            Entity<ExampleWorld, EntityWithOneComponent> entity = Ecs.Spawn<ExampleWorld, EntityWithOneComponent>();
            entity.Get<SharedComponent>().Value = 7;
            Console.WriteLine($"Typed world entity: {entity.Get<SharedComponent>().Value}");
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
