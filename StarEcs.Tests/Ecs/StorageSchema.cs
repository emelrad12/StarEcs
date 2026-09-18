namespace StarEcs.Tests.Ecs.Storage;

[Archetype]
public partial struct StorageArchetype;

[ComponentOf<StorageArchetype>]
public struct ScalarComponent
{
    public int Value;
}

[ComponentOf<StorageArchetype>]
public struct ManagedReferenceComponent
{
    public string? Text;
    public int[]? Values;
}
