using System.Diagnostics.CodeAnalysis;

namespace StarEcs;

/// <summary>
/// The index of <typeparamref name="TTag"/> among <typeparamref name="TArchetype"/>'s tags: dense from 0 in ordinal order of the tags' full names, resolved
/// once per closed type from the program's schema and resolved again when the program's schema changes.
/// </summary>
public static class Tag<TArchetype, TTag> where TArchetype : struct, IArchetype where TTag : struct
{
    private static SchemaCache<int>? _cache;

    /// <summary>The tag's index in the archetype. A tag the archetype lacks, an archetype outside the schema, or an uninitialized program throws.</summary>
    [SuppressMessage("Design", "CA1000", Justification = "The index belongs to the closed type.")]
    public static unsafe int Id => SchemaCache<int>.Get(ref _cache, &Resolve);

    private static int Resolve(RuntimeSchema schema)
    {
        int archetypeId = schema.GetId(typeof(TArchetype));
        if (archetypeId < 0) throw new InvalidOperationException($"Archetype {typeof(TArchetype)} is not in the StarEcs schema. List its assembly in EcsSettings.Assemblies.");
        int index = schema.Archetypes[archetypeId].GetTagIndex(typeof(TTag));
        return index >= 0 ? index : throw new InvalidOperationException($"Archetype {typeof(TArchetype)} has no tag {typeof(TTag)}.");
    }
}
