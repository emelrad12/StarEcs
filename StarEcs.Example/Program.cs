using StarEcs;

namespace StarEcs.Example;

internal static class Program
{
    private static void Main()
    {
        Console.WriteLine("StarEcs Phase 1 example");
        Console.WriteLine("EntityWithOneComponent: SharedComponent");
        Console.WriteLine("EntityWithMultipleComponents: SharedComponent, ValueComponent, ManagedReferenceComponent");
    }
}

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
