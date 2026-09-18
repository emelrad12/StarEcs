namespace StarEcs;

internal static class ComponentArray<TWorld, TArchetype, TComponent> where TArchetype : struct, IArchetypeSchema<TArchetype> where TComponent : struct
{
    internal static TComponent[] Items = Array.Empty<TComponent>();
}

internal static class ArchetypeState<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    internal static int ActiveCount;
    internal static int UsedLength;
    internal static uint[] Generations = Array.Empty<uint>();
}
