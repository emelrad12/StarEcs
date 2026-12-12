using System.ComponentModel;
using System.Runtime.CompilerServices;
using StarEcs.Scheduling;

namespace StarEcs;

/// <summary>A generated cross-archetype query's loop, which StarEcs calls for each range of each matching archetype with the archetype's type closed.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IArchetypeRangeJob
{
    void ExecuteRange<TArchetype>(int archetypeId, int start, int end) where TArchetype : struct, IArchetype;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedQuery
{
    /// <summary>Checks the world is active and the archetype is in the schema, once per query call.</summary>
    public static void ValidateWorld<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        WorldState<TWorld>.ThrowIfInactive();
        ArchetypeId<TArchetype>.Get();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetActiveCount<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype => ArchetypeState<TWorld, TArchetype>.ActiveCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetUsedLength<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype => ArchetypeState<TWorld, TArchetype>.UsedLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint[] GetGenerations<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        ArchetypeState<TWorld, TArchetype>.Generations;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TComponent[] GetComponents<TWorld, TArchetype, TComponent>()
        where TWorld : struct, IWorld
        where TArchetype : struct, IArchetype
        where TComponent : struct => ComponentArray<TWorld, TArchetype, TComponent>.Items;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity<TWorld, TArchetype> CreateEntity<TWorld, TArchetype>(int slot, uint generation) where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        new(slot, generation);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity<TWorld> CreateEntity<TWorld>(int archetypeId, int slot, uint generation) where TWorld : struct, IWorld => new(archetypeId, slot, generation);

    public static JobHandle Schedule<TWorld, TJob>(TJob job, int end) where TWorld : struct, IWorld where TJob : struct, IRangeJob => Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, 0, end);

    /// <summary>
    /// Schedules an argument-free query over every archetype in the world that has all of <paramref name="components"/> and none of <paramref name="without"/>,
    /// as one job. Matching archetypes are resolved once per world type and query, then cached.
    /// </summary>
    public static JobHandle ScheduleMatching<TWorld, TJob>(TJob job, string query, Type[] components, Type[] without) where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob =>
        ScheduleMatching<TWorld, TJob>(job, query, components, without, [], []);

    /// <summary>
    /// Schedules an argument-free query with tag filters. An archetype that lacks an <paramref name="ifTags"/> tag cannot match and is skipped; one that lacks
    /// an <paramref name="ifNotTags"/> tag matches with every entity untagged. A filter tag no archetype in the schema has throws (entity tags spec C11).
    /// </summary>
    public static JobHandle ScheduleMatching<TWorld, TJob>(TJob job, string query, Type[] components, Type[] without, Type[] ifTags, Type[] ifNotTags)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob
    {
        WorldState<TWorld>.ThrowIfInactive();
        return ScheduleArchetypes<TWorld, TJob>(job, QueryArchetypes<TJob>.Match(query, components, without, ifTags, ifNotTags));
    }

    /// <summary>
    /// A filtered query's tag test for one archetype, resolved outside the per-slot loop. The masks are resolved once per query and archetype; the words are
    /// the archetype's current tag words.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TagFilter GetTagFilter<TWorld, TArchetype, TJob>(Type[] ifTags, Type[] ifNotTags) where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        new(ArchetypeState<TWorld, TArchetype>.TagWords, ArchetypeState<TWorld, TArchetype>.TagStride, TagFilterTerms<TJob, TArchetype>.Get(ifTags, ifNotTags));

    /// <summary>Schedules a query over exactly the named archetypes, as one job. A named archetype outside the schema throws.</summary>
    public static JobHandle ScheduleNamed<TWorld, TJob>(TJob job, string query, Type[] archetypes) where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob
    {
        WorldState<TWorld>.ThrowIfInactive();
        return ScheduleArchetypes<TWorld, TJob>(job, QueryArchetypes<TJob>.Name(query, archetypes));
    }

    private static JobHandle ScheduleArchetypes<TWorld, TJob>(TJob job, int[] archetypeIds) where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob
    {
        var storages = new List<ArchetypeStorage<TWorld>>(archetypeIds.Length);
        var starts = new List<int>(archetypeIds.Length + 1);
        var total = 0;
        foreach (var archetypeId in archetypeIds)
        {
            var storage = WorldState<TWorld>.GetStorage(archetypeId);
            if (storage.ActiveCount == 0)
            {
                continue;
            }

            storages.Add(storage);
            starts.Add(total);
            total = checked(total + storage.UsedLength);
        }

        if (storages.Count == 0)
        {
            return default;
        }

        starts.Add(total);
        return Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, new ArchetypeRangesJob<TWorld, TJob>(job, [.. storages], [.. starts]), 0, total);
    }
}

/// <summary>Runs one job over the concatenated slot ranges of several archetypes, dispatching once per archetype and range, never per entity.</summary>
internal readonly struct ArchetypeRangesJob<TWorld, TJob>(TJob job, ArchetypeStorage<TWorld>[] storages, int[] starts) : IRangeJob where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob
{
    public void ExecuteRange(int start, int end)
    {
        for (var index = 0; index < storages.Length; index++)
        {
            var from = Math.Max(start, starts[index]);
            var to = Math.Min(end, starts[index + 1]);
            if (from < to)
            {
                storages[index].ExecuteRange(job, from - starts[index], to - starts[index]);
            }
        }
    }
}

/// <summary>A cross-archetype query's archetype ids, resolved once per world type and query, and again only when the program's schema changes.</summary>
internal static class QueryArchetypes<TJob>
{
    private static Cache? _cache;

    internal static int[] Match(string query, Type[] components, Type[] without, Type[] ifTags, Type[] ifNotTags) => Resolve(schema =>
    {
        foreach (Type excluded in without)
        {
            if (!schema.Archetypes.Any(archetype => archetype.Components.Contains(excluded)))
            {
                throw new InvalidOperationException($"Query {query} has a [Without] naming {excluded}, which no archetype in the schema has.");
            }
        }

        foreach (Type tag in ifTags.Concat(ifNotTags))
        {
            if (!schema.Archetypes.Any(archetype => archetype.GetTagIndex(tag) >= 0))
            {
                throw new InvalidOperationException($"Query {query} has a tag filter naming {tag}, which no archetype in the schema has.");
            }
        }

        return [.. schema.Archetypes.Where(archetype => components.All(archetype.Components.Contains) && !without.Any(archetype.Components.Contains) &&
            ifTags.All(tag => archetype.GetTagIndex(tag) >= 0)).Select(archetype => archetype.Id)];
    });

    internal static int[] Name(string query, Type[] archetypes) => Resolve(schema => [.. archetypes.Select(archetype => schema.GetId(archetype) is var id and >= 0
        ? id
        : throw new InvalidOperationException($"Query {query} names archetype {archetype}, which is not in the StarEcs schema. List its assembly in EcsSettings.Assemblies."))]);

    private static int[] Resolve(Func<RuntimeSchema, int[]> resolve)
    {
        RuntimeSchema schema = ProgramState.Schema;
        Cache? cache = Volatile.Read(ref _cache);
        if (cache is null || !ReferenceEquals(cache.Schema, schema))
        {
            cache = new Cache(schema, resolve(schema));
            Volatile.Write(ref _cache, cache);
        }

        return cache.ArchetypeIds;
    }

    private sealed record Cache(RuntimeSchema Schema, int[] ArchetypeIds);
}

/// <summary>
/// A filtered query's per-slot tag test for one archetype (entity tags spec P9): one term per tag word the filters touch, each naming the bits that must be
/// set and the bits that must be clear. A tag the archetype lacks is clear, so it adds no term.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct TagFilter
{
    private readonly ulong[] _words;
    private readonly int _stride;
    private readonly TagTerm[] _terms;

    internal TagFilter(ulong[] words, int stride, TagTerm[] terms)
    {
        _words = words;
        _stride = stride;
        _terms = terms;
    }

    /// <summary>Whether the slot's tags pass every filter. The query's slot range lies within the archetype's arrays, so its words do too.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Matches(int slot)
    {
        var first = slot * _stride;
        foreach (var term in _terms)
        {
            var word = Volatile.Read(ref _words[first + term.Offset]);
            if ((word & term.Set) != term.Set || (word & term.Clear) != 0)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>The bits one tag word must have set and clear for a slot to pass a tag filter.</summary>
internal readonly record struct TagTerm(int Offset, ulong Set, ulong Clear);

/// <summary>A filtered query's terms for one archetype, resolved once per query and archetype, and again only when the program's schema changes.</summary>
internal static class TagFilterTerms<TJob, TArchetype> where TArchetype : struct, IArchetype
{
    private static Cache? _cache;

    internal static TagTerm[] Get(Type[] ifTags, Type[] ifNotTags)
    {
        RuntimeSchema schema = ProgramState.Schema;
        Cache? cache = Volatile.Read(ref _cache);
        if (cache is null || !ReferenceEquals(cache.Schema, schema))
        {
            cache = new Cache(schema, Resolve(schema.Archetypes[ArchetypeId<TArchetype>.Get()], ifTags, ifNotTags));
            Volatile.Write(ref _cache, cache);
        }

        return cache.Terms;
    }

    /// <summary>
    /// Every required tag must exist in the archetype: the analyzer proves it for a named query and matching guarantees it for an argument-free one, so a
    /// missing one throws. An excluded tag the archetype lacks is never set and adds nothing.
    /// </summary>
    private static TagTerm[] Resolve(ArchetypeDescriptor archetype, Type[] ifTags, Type[] ifNotTags)
    {
        var terms = new SortedDictionary<int, (ulong Set, ulong Clear)>();
        foreach (Type tag in ifTags)
        {
            int index = archetype.GetTagIndex(tag);
            if (index < 0) throw new InvalidOperationException($"Archetype {archetype.Type} has no tag {tag}.");
            var (set, clear) = terms.GetValueOrDefault(index >> 6);
            terms[index >> 6] = (set | 1UL << index, clear);
        }

        foreach (Type tag in ifNotTags)
        {
            int index = archetype.GetTagIndex(tag);
            if (index < 0) continue;
            var (set, clear) = terms.GetValueOrDefault(index >> 6);
            terms[index >> 6] = (set, clear | 1UL << index);
        }

        return [.. terms.Select(entry => new TagTerm(entry.Key, entry.Value.Set, entry.Value.Clear))];
    }

    private sealed record Cache(RuntimeSchema Schema, TagTerm[] Terms);
}
