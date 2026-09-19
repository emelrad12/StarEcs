namespace StarEcs.Tests.Ecs.Storage;

internal readonly struct InstrumentedArchetype : IArchetypeSchema<InstrumentedArchetype>
{
    private static readonly InstrumentedSchemaModule SchemaModule = new();

    public static int LocalId => 0;

    public static int ComponentCount => 0;

    public static SchemaModule Module => SchemaModule;

    public static void EnsureCapacity<TWorld>(int requiredCapacity)
    {
        var capacity = GeneratedStorage.GetGrowthCapacity<TWorld, InstrumentedArchetype>(requiredCapacity);
        if (capacity != 0)
        {
            GeneratedStorage.PublishGenerations<TWorld, InstrumentedArchetype>(GeneratedStorage.CopyGenerations<TWorld, InstrumentedArchetype>(capacity));
        }
    }

    public static void ResetSlot<TWorld>(int slot) => InstrumentedArchetypeState<TWorld>.ResetCount++;

    public static void Clear<TWorld>()
    {
        GeneratedStorage.ClearArchetype<TWorld, InstrumentedArchetype>();
        InstrumentedArchetypeState<TWorld>.Reset();
    }
}

internal static class InstrumentedArchetypeState<TWorld>
{
    internal static Action<int>? BeforeSpawn;
    internal static int ResetCount;
    internal static int SpawnCount;

    internal static void Reset()
    {
        BeforeSpawn = null;
        ResetCount = 0;
        SpawnCount = 0;
    }
}

internal sealed class InstrumentedSchemaModule : SchemaModule
{
    public override int ArchetypeCount => 1;

    public override PermissionRequest GetStructuralWrite<TWorld>(int localId) => GeneratedMutation.StructuralWrite<TWorld, InstrumentedArchetype>();

    public override ArchetypeMutationState GetMutationState<TWorld>(int localId) => GeneratedMutation.GetState<TWorld, InstrumentedArchetype>();

    public override bool IsAlive<TWorld>(int localId, int slot, uint generation) => GeneratedMutation.IsAlive<TWorld, InstrumentedArchetype>(slot, generation);

    public override PreparedArchetypeStorage Prepare<TWorld>(int localId, int requiredCapacity, int requiredFreeSlotCapacity) =>
        GeneratedMutation.Prepare<TWorld, InstrumentedArchetype>(requiredCapacity, requiredFreeSlotCapacity, InstrumentedArchetype.ComponentCount);

    public override void Publish<TWorld>(int localId, PreparedArchetypeStorage prepared) => GeneratedMutation.Publish<TWorld, InstrumentedArchetype>(prepared);

    public override GeneratedEntity Spawn<TWorld>(int localId)
    {
        var spawnCount = Interlocked.Increment(ref InstrumentedArchetypeState<TWorld>.SpawnCount);
        InstrumentedArchetypeState<TWorld>.BeforeSpawn?.Invoke(spawnCount);
        return GeneratedMutation.Spawn<TWorld, InstrumentedArchetype>();
    }

    public override void Destroy<TWorld>(int localId, int slot, uint generation) => GeneratedMutation.Destroy<TWorld, InstrumentedArchetype>(slot, generation);
}
