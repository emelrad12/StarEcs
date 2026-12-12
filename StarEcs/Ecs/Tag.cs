namespace StarEcs;

/// <summary>
/// The index of <typeparamref name="TTag"/> among <typeparamref name="TArchetype"/>'s tags: dense from 0 in ordinal order of the tags' full names, resolved
/// once per closed type from the program's schema and resolved again when the program's schema changes.
/// </summary>
public static class Tag<TArchetype, TTag> where TArchetype : struct, IArchetype where TTag : struct
{
    private static Cache? _cache;

    /// <summary>The tag's index in the archetype. A tag the archetype lacks, an archetype outside the schema, or an uninitialized program throws.</summary>
    public static int Id
    {
        get
        {
            RuntimeSchema schema = ProgramState.Schema;
            Cache? cache = Volatile.Read(ref _cache);
            if (cache is null || !ReferenceEquals(cache.Schema, schema))
            {
                cache = new Cache(schema, Resolve(schema));
                Volatile.Write(ref _cache, cache);
            }

            return cache.Id >= 0 ? cache.Id : throw Missing(cache.Id);
        }
    }

    /// <summary>The tag's index, -1 for an archetype outside the schema, or -2 for a tag the archetype lacks.</summary>
    private static int Resolve(RuntimeSchema schema)
    {
        int archetypeId = schema.GetId(typeof(TArchetype));
        if (archetypeId < 0) return -1;
        int index = schema.Archetypes[archetypeId].GetTagIndex(typeof(TTag));
        return index >= 0 ? index : -2;
    }

    private static InvalidOperationException Missing(int id) => id == -1
        ? new($"Archetype {typeof(TArchetype)} is not in the StarEcs schema. List its assembly in EcsSettings.Assemblies.")
        : new($"Archetype {typeof(TArchetype)} has no tag {typeof(TTag)}.");

    private sealed record Cache(RuntimeSchema Schema, int Id);
}
