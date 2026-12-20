namespace StarEcs.Tests.Ecs.Storage;

public partial struct StorageArchetype : IArchetype;

[Component, PartOf(typeof(StorageArchetype))]
public struct ScalarComponent
{
    public int Value;
}

[Component, PartOf(typeof(StorageArchetype))]
public struct ManagedReferenceComponent
{
    public string? Text;
    public int[]? Values;
}

public partial struct OtherStorageArchetype : IArchetype;

[Component, PartOf(typeof(OtherStorageArchetype))]
public struct OtherScalarComponent
{
    public int Value;
}
