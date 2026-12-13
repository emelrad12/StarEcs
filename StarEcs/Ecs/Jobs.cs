using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using StarEcs.Scheduling;

namespace StarEcs;

/// <summary>A generated cross-archetype query's loop, which StarEcs calls for each range of each matching archetype with the archetype's type closed.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IArchetypeRangeJob
{
    void ExecuteRange<TArchetype>(int archetypeId, int start, int end) where TArchetype : struct, IArchetype;
}

/// <summary>A generated query's per-slot work: the walk calls <see cref="Visit"/> for each slot it visits, specialized per visitor struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface ISlotVisitor
{
    void Visit(int slot);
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

    /// <summary>The number of 64-slot words a query over the archetype schedules: <c>ceil(UsedLength / 64)</c> (entity tags spec P15).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetUsedWords<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype => (ArchetypeState<TWorld, TArchetype>.UsedLength + 63) >> 6;

    /// <summary>The archetype's alive bits, which every generated query walks (C15).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong[] GetAliveWords<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype => ArchetypeState<TWorld, TArchetype>.AliveWords;

    /// <summary>The tag's bits in the archetype, or the archetype's all-zero words when it lacks the tag, which only an excluded tag can (P16).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong[] GetTagWords<TWorld, TArchetype, TTag>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TTag : struct =>
        TagArray<TWorld, TArchetype, TTag>.Words ?? ArchetypeState<TWorld, TArchetype>.ZeroWords;

    /// <summary>
    /// Visits every slot in words <paramref name="startWord"/> to <paramref name="endWord"/> whose bit is set in <paramref name="alive"/> and in every
    /// <paramref name="required"/> array and clear in every <paramref name="excluded"/> array, in ascending order (entity tags spec C17, C20, P15). Whole
    /// 4-word blocks are combined with AVX2 and skipped when empty; words at the range edges are combined one at a time. A full word visits its 64 slots
    /// directly, and any other is walked by its set bits.
    /// </summary>
    // Optimized from the first call: a query's range runs one call, so tiering would leave short ranges in unoptimized code (2026-12-12 measurement).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void WalkWords<TVisitor>(ref TVisitor visitor, ulong[] alive, ReadOnlySpan<ulong[]> required, ReadOnlySpan<ulong[]> excluded, int startWord, int endWord)
        where TVisitor : struct, ISlotVisitor
    {
        // The block loads below skip bounds checks, so every array must cover the range rounded up to its last 4-word block, as the padded storage does.
        var blockEnd = (endWord + 3) & ~3;
        if ((uint)startWord > (uint)endWord || alive.Length < blockEnd)
        {
            throw new ArgumentOutOfRangeException(nameof(endWord), $"Words {startWord} to {endWord} are outside the alive words.");
        }

        ThrowIfShort(required, blockEnd);
        ThrowIfShort(excluded, blockEnd);

        // A local copy lets the JIT keep the visitor's arrays in registers; through the reference it reloads them for every slot, since the callback's
        // writes could alias it. The copy is written back, so a visitor that keeps state still sees its own updates.
        var local = visitor;
        var word = startWord;
        for (; word < endWord && (word & 3) != 0; word++)
        {
            VisitWord(ref local, CombineWord(alive, required, excluded, word), word);
        }

        for (; word + 4 <= endWord; word += 4)
        {
            var block = LoadBlock(alive, word);
            foreach (var words in required)
            {
                block &= LoadBlock(words, word);
            }

            foreach (var words in excluded)
            {
                block = Vector256.AndNot(block, LoadBlock(words, word));
            }

            if (Avx.TestZ(block, block))
            {
                continue;
            }

            for (var lane = 0; lane < 4; lane++)
            {
                var bits = block.GetElement(lane);
                if (bits != 0)
                {
                    VisitWord(ref local, bits, word + lane);
                }
            }
        }

        for (; word < endWord; word++)
        {
            VisitWord(ref local, CombineWord(alive, required, excluded, word), word);
        }

        visitor = local;
    }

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

    public static JobHandle Schedule<TWorld, TJob>(TJob job, int end, JobWeightHint weight) where TWorld : struct, IWorld where TJob : struct, IRangeJob =>
        Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, 0, end, JobGranularity.ForQueryWords(weight));

    /// <summary>
    /// Schedules an argument-free query over every archetype in the world that has all of <paramref name="components"/> and none of <paramref name="without"/>,
    /// as one job. Matching archetypes are resolved once per world type and query, then cached.
    /// </summary>
    public static JobHandle ScheduleMatching<TWorld, TJob>(TJob job, string query, Type[] components, Type[] without, JobWeightHint weight)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob => ScheduleMatching<TWorld, TJob>(job, query, components, without, [], [], weight);

    /// <summary>
    /// Schedules an argument-free query with tag filters. An archetype that lacks an <paramref name="ifTags"/> tag cannot match and is skipped; one that lacks
    /// an <paramref name="ifNotTags"/> tag matches with every entity untagged. A filter tag no archetype in the schema has throws (entity tags spec C11).
    /// </summary>
    public static JobHandle ScheduleMatching<TWorld, TJob>(TJob job, string query, Type[] components, Type[] without, Type[] ifTags, Type[] ifNotTags, JobWeightHint weight)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob
    {
        WorldState<TWorld>.ThrowIfInactive();
        return ScheduleArchetypes<TWorld, TJob>(job, QueryArchetypes<TJob>.Match(query, components, without, ifTags, ifNotTags), weight);
    }

    /// <summary>Schedules a query over exactly the named archetypes, as one job. A named archetype outside the schema throws.</summary>
    public static JobHandle ScheduleNamed<TWorld, TJob>(TJob job, string query, Type[] archetypes, JobWeightHint weight) where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob
    {
        WorldState<TWorld>.ThrowIfInactive();
        return ScheduleArchetypes<TWorld, TJob>(job, QueryArchetypes<TJob>.Name(query, archetypes), weight);
    }

    private static JobHandle ScheduleArchetypes<TWorld, TJob>(TJob job, int[] archetypeIds, JobWeightHint weight) where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob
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
            total = checked(total + storage.UsedWords);
        }

        if (storages.Count == 0)
        {
            return default;
        }

        starts.Add(total);
        return Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, new ArchetypeRangesJob<TWorld, TJob>(job, [.. storages], [.. starts]), 0, total, JobGranularity.ForQueryWords(weight));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> LoadBlock(ulong[] words, int word) => Vector256.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(words), (nuint)word);

    private static ulong CombineWord(ulong[] alive, ReadOnlySpan<ulong[]> required, ReadOnlySpan<ulong[]> excluded, int word)
    {
        var bits = alive[word];
        foreach (var words in required)
        {
            bits &= words[word];
        }

        foreach (var words in excluded)
        {
            bits &= ~words[word];
        }

        return bits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void VisitWord<TVisitor>(ref TVisitor visitor, ulong bits, int word) where TVisitor : struct, ISlotVisitor
    {
        var first = word << 6;
        if (bits == ulong.MaxValue)
        {
            for (var bit = 0; bit < 64; bit++)
            {
                visitor.Visit(first + bit);
            }

            return;
        }

        while (bits != 0)
        {
            visitor.Visit(first + (int)Bmi1.X64.TrailingZeroCount(bits));
            bits = Bmi1.X64.ResetLowestSetBit(bits);
        }
    }

    private static void ThrowIfShort(ReadOnlySpan<ulong[]> arrays, int blockEnd)
    {
        foreach (var words in arrays)
        {
            if (words.Length < blockEnd)
            {
                throw new ArgumentOutOfRangeException(nameof(arrays), "A filter's words do not cover the range.");
            }
        }
    }
}

/// <summary>Runs one job over the concatenated word ranges of several archetypes, dispatching once per archetype and range, never per entity.</summary>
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
