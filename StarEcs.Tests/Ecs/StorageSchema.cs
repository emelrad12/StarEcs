namespace StarEcs.Tests.Ecs.Storage;

public partial struct StorageArchetype : IArchetype;

[PartOf(typeof(StorageArchetype))]
public struct ScalarComponent
{
    public int Value;
}

[PartOf(typeof(StorageArchetype))]
public struct ManagedReferenceComponent
{
    public string? Text;
    public int[]? Values;
}

public partial struct OtherStorageArchetype : IArchetype;

[PartOf(typeof(OtherStorageArchetype))]
public struct OtherScalarComponent
{
    public int Value;
}
