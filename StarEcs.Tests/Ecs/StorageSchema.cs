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

[Archetype]
public partial struct OtherStorageArchetype;

[ComponentOf<OtherStorageArchetype>]
public struct OtherScalarComponent
{
    public int Value;
}
