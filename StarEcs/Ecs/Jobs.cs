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

/// <summary>
/// A per-entity query's work: the walk calls <see cref="VisitWord"/> for each 64-slot word with a slot to visit, specialized per visitor struct. The
/// generated visitor views its arrays as 64-element spans from <c>first</c>, so the indexes it takes from <c>bits</c> need no bounds checks.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface ISlotVisitor
{
    /// <summary>Visits slot <paramref name="first"/> + <c>i</c> for every set bit <c>i</c> of <paramref name="bits"/>, in ascending order.</summary>
    void VisitWord(int first, ulong bits);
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

    /// <summary>
    /// The indices a query over the archetype schedules: <c>ceil(UsedLength / slotsPerIndex)</c>, slots for a per-entity query and vector pieces for a
    /// vectorized one (runtime weight hints spec C7). Capacity is a multiple of every vector size (batched queries spec D7), so the last piece lies inside the arrays.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetIndexCount<TWorld, TArchetype>(int slotsPerIndex) where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        StorageArrays.GetIndexCount(ArchetypeState<TWorld, TArchetype>.UsedLength, slotsPerIndex);

    /// <summary>The archetype's alive bits, which every generated query walks (C15).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong[] GetAliveWords<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype => ArchetypeState<TWorld, TArchetype>.AliveWords;

    /// <summary>The tag's bits in the archetype, or the archetype's all-zero words when it lacks the tag, which only an excluded tag can (P16).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong[] GetTagWords<TWorld, TArchetype, TTag>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TTag : struct =>
        TagArray<TWorld, TArchetype, TTag>.Words ?? ArchetypeState<TWorld, TArchetype>.ZeroWords;

    /// <summary>
    /// Visits every slot from <paramref name="startSlot"/> to <paramref name="endSlot"/> whose bit is set in <paramref name="alive"/> and in every
    /// <paramref name="required"/> array and clear in every <paramref name="excluded"/> array, in ascending order (batched queries spec C3, C4; entity tags
    /// spec C17, C20). The range is walked in aligned 256-slot blocks, each combined with AVX2 and skipped when empty; the blocks at the range's edges are
    /// clipped to it. Each non-empty word goes to the visitor whole, which loops over its bits with its arrays seen as 64-element spans.
    /// </summary>
    // Optimized from the first call: a query's range runs one call, so tiering would leave short ranges in unoptimized code (2026-12-12 measurement).
    // Never inlined: with tiering on, the caller's Tier1 compile inlined the walk, ran out of inline budget, and called the per-block helpers out of line
    // (2026-12-13, 100k entities, c1 += c2: a 256-slot vector query took 17.1 us tiered against 12.2 us untiered; see the vectorized queries spec).
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static void WalkSlots<TVisitor>(ref TVisitor visitor, ulong[] alive, ReadOnlySpan<ulong[]> required, ReadOnlySpan<ulong[]> excluded, int startSlot, int endSlot)
        where TVisitor : struct, ISlotVisitor
    {
        var firstBlock = startSlot >> BlockShift;
        var endBlock = GetEndBlock(alive, required, excluded, startSlot, endSlot);

        // A local copy lets the JIT keep the visitor's arrays in registers; through the reference it reloads them for every slot, since the callback's
        // writes could alias it. The copy is written back, so a visitor that keeps state still sees its own updates.
        var local = visitor;
        for (var block = firstBlock; block < endBlock; block++)
        {
            var bits = CombineBlock(alive, required, excluded, block, startSlot, endSlot);
            if (Avx.TestZ(bits, bits))
            {
                continue;
            }

            // The four words are read out of the block at once and rotated through registers by one loop. Indexing the vector inside the loop made the JIT
            // store it to the stack and load one word back on every pass, which cost a fifth of a 50% scattered tag query; visiting the four words by name
            // instead put four copies of the visitor's unrolled loops in this method, and past the JIT's inlining budget the callback became a call at
            // most of them (2026-12-13 measurements).
            var first = block << BlockShift;
            var word = bits.GetElement(0);
            var next1 = bits.GetElement(1);
            var next2 = bits.GetElement(2);
            var next3 = bits.GetElement(3);
            for (var lane = 0; lane < 4; lane++, first += 64)
            {
                if (word != 0)
                {
                    local.VisitWord(first, word);
                }

                word = next1;
                next1 = next2;
                next2 = next3;
            }
        }

        visitor = local;
    }

    /// <summary>
    /// Delivers every piece of <c>TVisitor.VectorSize</c> slots from <paramref name="startSlot"/> to <paramref name="endSlot"/> that has a match, in ascending
    /// order (batched queries spec C3, C4). The blocks are combined and clipped as in <see cref="WalkSlots{TVisitor}"/>, then stored to a stack buffer and
    /// split; a piece's mask is a slice of that buffer, or for a piece of fewer than 64 slots its bits moved down into a word of its own. The range starts and
    /// ends on multiples of the vector size (runtime weight hints spec C7), so no piece straddles the range's edges. The vector size is a constant of
    /// the visitor type, so the JIT compiles this walk once per size, with its piece loops unrolled.
    /// </summary>
    // Optimized from the first call and never inlined, as WalkSlots is.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static void WalkBatches<TVisitor>(ref TVisitor visitor, ulong[] alive, ReadOnlySpan<ulong[]> required, ReadOnlySpan<ulong[]> excluded, int startSlot, int endSlot)
        where TVisitor : struct, IBatchVisitor
    {
        if (TVisitor.VectorSize <= 0 || TVisitor.VectorSize > BlockSlots || !int.IsPow2(TVisitor.VectorSize))
        {
            throw new ArgumentOutOfRangeException(nameof(visitor), TVisitor.VectorSize, "A vector size is a power of two from 1 to 256.");
        }

        var firstBlock = startSlot >> BlockShift;
        var endBlock = GetEndBlock(alive, required, excluded, startSlot, endSlot);
        Span<ulong> words = stackalloc ulong[4];
        Span<ulong> piece = stackalloc ulong[1];
        var local = visitor;
        for (var block = firstBlock; block < endBlock; block++)
        {
            var bits = CombineBlock(alive, required, excluded, block, startSlot, endSlot);
            if (Avx.TestZ(bits, bits))
            {
                continue;
            }

            bits.CopyTo(words);
            var blockStart = block << BlockShift;
            if (TVisitor.VectorSize >= 64)
            {
                VisitWholeWordPieces(ref local, words, blockStart);
            }
            else
            {
                VisitSubWordPieces(ref local, words, piece, blockStart);
            }
        }

        visitor = local;
    }

    /// <summary>Pieces of one or more whole words: each is a slice of the block's words.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void VisitWholeWordPieces<TVisitor>(ref TVisitor visitor, Span<ulong> words, int blockStart) where TVisitor : struct, IBatchVisitor
    {
        var wordsPerPiece = TVisitor.VectorSize >> 6;
        for (var first = 0; first < 4; first += wordsPerPiece)
        {
            var mask = words.Slice(first, wordsPerPiece);
            var any = 0UL;
            var all = ulong.MaxValue;
            foreach (var word in mask)
            {
                any |= word;
                all &= word;
            }

            if (any != 0)
            {
                visitor.Visit(new QueryBatch(mask, blockStart + (first << 6), TVisitor.VectorSize, all == ulong.MaxValue));
            }
        }
    }

    /// <summary>Pieces of fewer than 64 slots: each gets its bits moved down into <paramref name="piece"/>, a word of its own.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void VisitSubWordPieces<TVisitor>(ref TVisitor visitor, Span<ulong> words, Span<ulong> piece, int blockStart) where TVisitor : struct, IBatchVisitor
    {
        var pieceBits = (1UL << TVisitor.VectorSize) - 1;
        for (var lane = 0; lane < 4; lane++)
        {
            var word = words[lane];
            for (var offset = 0; word != 0; offset += TVisitor.VectorSize, word >>= TVisitor.VectorSize)
            {
                var bits = word & pieceBits;
                if (bits == 0)
                {
                    continue;
                }

                piece[0] = bits;
                visitor.Visit(new QueryBatch(piece, blockStart + (lane << 6) + offset, TVisitor.VectorSize, bits == pieceBits));
            }
        }
    }

    /// <summary>Slots in one aligned block, whose mask is one <see cref="Vector256{T}"/> of four words (batched queries spec D1).</summary>
    internal const int BlockSlots = 256;

    private const int BlockShift = 8;

    /// <summary>
    /// The block after the range's last, once the range and the arrays are checked. Every array must cover the range rounded up to its last 256-slot block,
    /// because the block loads skip bounds checks; the padded storage always does (D7).
    /// </summary>
    private static int GetEndBlock(ulong[] alive, ReadOnlySpan<ulong[]> required, ReadOnlySpan<ulong[]> excluded, int startSlot, int endSlot)
    {
        if (startSlot < 0 || startSlot > endSlot)
        {
            throw new ArgumentOutOfRangeException(nameof(startSlot), $"Slots {startSlot} to {endSlot} are not a range.");
        }

        var endBlock = (int)(((long)endSlot + BlockSlots - 1) >> BlockShift);
        var endWord = (long)endBlock << 2;
        if (alive.Length < endWord)
        {
            throw new ArgumentOutOfRangeException(nameof(endSlot), $"Slots {startSlot} to {endSlot} are outside the alive words.");
        }

        ThrowIfShort(required, endWord);
        ThrowIfShort(excluded, endWord);
        return endBlock;
    }

    /// <summary>One block's alive, required and not-excluded bits, clipped to the range when the block reaches past either of its edges.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> CombineBlock(ulong[] alive, ReadOnlySpan<ulong[]> required, ReadOnlySpan<ulong[]> excluded, int block, int startSlot, int endSlot)
    {
        var word = block << 2;
        var bits = LoadBlock(alive, word);
        foreach (var words in required)
        {
            bits &= LoadBlock(words, word);
        }

        foreach (var words in excluded)
        {
            bits = Vector256.AndNot(bits, LoadBlock(words, word));
        }

        var blockStart = block << BlockShift;
        if (blockStart < startSlot || blockStart + BlockSlots > endSlot)
        {
            bits &= RangeMask(blockStart, startSlot, endSlot);
        }

        return bits;
    }

    /// <summary>
    /// The bits of the block starting at <paramref name="blockStart"/> that lie in the slot range. Each word keeps all-ones shifted left by its lane's clamped start,
    /// less all-ones shifted left by its clamped end; a shift by 64 clears a word, so no bound needs a branch. Ranges are cut at any slot (runtime weight hints
    /// spec C7), so most ranges clip their last block.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> RangeMask(int blockStart, int startSlot, int endSlot)
    {
        var laneStarts = Vector128.Create(blockStart) + Vector128.Create(0, 64, 128, 192);
        var low = Vector128.Clamp(Vector128.Create(startSlot) - laneStarts, Vector128<int>.Zero, Vector128.Create(64));
        var high = Vector128.Clamp(Vector128.Create(endSlot) - laneStarts, Vector128<int>.Zero, Vector128.Create(64));
        var fromLow = Avx2.ShiftLeftLogicalVariable(Vector256<ulong>.AllBitsSet, Avx2.ConvertToVector256Int64(low).AsUInt64());
        var fromHigh = Avx2.ShiftLeftLogicalVariable(Vector256<ulong>.AllBitsSet, Avx2.ConvertToVector256Int64(high).AsUInt64());
        return Vector256.AndNot(fromLow, fromHigh);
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

    /// <summary>The typed-handle batch a single-archetype vectorized callback receives (batched queries spec D14).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static QueryBatch<TWorld, TArchetype> CreateBatch<TWorld, TArchetype>(QueryBatch batch, uint[] generations)
        where TWorld : struct, IWorld
        where TArchetype : struct, IArchetype => new(batch, generations);

    /// <summary>The world-handle batch a cross-archetype vectorized callback receives (batched queries spec D14).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static QueryBatch<TWorld> CreateBatch<TWorld>(QueryBatch batch, uint[] generations, int archetypeId) where TWorld : struct, IWorld => new(batch, generations, archetypeId);

    /// <summary>Schedules a single-archetype query over its <paramref name="indexCount"/> slots or vector pieces (runtime weight hints spec C7).</summary>
    public static JobHandle Schedule<TWorld, TJob>(TJob job, int indexCount, JobWeightHint weight) where TWorld : struct, IWorld where TJob : struct, IRangeJob =>
        Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, 0, indexCount, weight);

    /// <summary>
    /// Schedules an argument-free query over every archetype in the world that has all of <paramref name="components"/> and none of <paramref name="without"/>,
    /// as one job. Matching archetypes are resolved once per world type and query, then cached.
    /// </summary>
    public static JobHandle ScheduleMatching<TWorld, TJob>(TJob job, string query, Type[] components, Type[] without, int slotsPerIndex, JobWeightHint weight)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob => ScheduleMatching<TWorld, TJob>(job, query, components, without, [], [], slotsPerIndex, weight);

    /// <summary>
    /// Schedules an argument-free query with tag filters. An archetype that lacks an <paramref name="ifTags"/> tag cannot match and is skipped; one that lacks
    /// an <paramref name="ifNotTags"/> tag matches with every entity untagged. A filter tag no archetype in the schema has throws (entity tags spec C11).
    /// </summary>
    public static JobHandle ScheduleMatching<TWorld, TJob>(TJob job, string query, Type[] components, Type[] without, Type[] ifTags, Type[] ifNotTags, int slotsPerIndex, JobWeightHint weight)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob
    {
        WorldState<TWorld>.ThrowIfInactive();
        return ScheduleArchetypes<TWorld, TJob>(job, QueryArchetypes<TJob>.Match(query, components, without, ifTags, ifNotTags), slotsPerIndex, weight);
    }

    /// <summary>Schedules a query over exactly the named archetypes, as one job. A named archetype outside the schema throws.</summary>
    public static JobHandle ScheduleNamed<TWorld, TJob>(TJob job, string query, Type[] archetypes, int slotsPerIndex, JobWeightHint weight)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob
    {
        WorldState<TWorld>.ThrowIfInactive();
        return ScheduleArchetypes<TWorld, TJob>(job, QueryArchetypes<TJob>.Name(query, archetypes), slotsPerIndex, weight);
    }

    /// <summary>Schedules one job over the concatenated index ranges of the archetypes with live entities, each index <paramref name="slotsPerIndex"/> slots.</summary>
    private static JobHandle ScheduleArchetypes<TWorld, TJob>(TJob job, int[] archetypeIds, int slotsPerIndex, JobWeightHint weight)
        where TWorld : struct, IWorld
        where TJob : struct, IArchetypeRangeJob
    {
        var ranges = QueryRanges<TWorld, TJob>.Get(archetypeIds, slotsPerIndex);
        if (ranges.Total == 0)
        {
            return default;
        }

        return Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, new ArchetypeRangesJob<TWorld, TJob>(job, ranges), 0, ranges.Total, weight);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> LoadBlock(ulong[] words, int word) => Vector256.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(words), (nuint)word);

    private static void ThrowIfShort(ReadOnlySpan<ulong[]> arrays, long endWord)
    {
        foreach (var words in arrays)
        {
            if (words.Length < endWord)
            {
                throw new ArgumentOutOfRangeException(nameof(arrays), "A filter's words do not cover the range.");
            }
        }
    }
}

/// <summary>Runs one job over the concatenated index ranges of several archetypes, dispatching once per archetype and range, never per entity.</summary>
[JobNameFromTypeArgument(1)]
internal readonly struct ArchetypeRangesJob<TWorld, TJob>(TJob job, ArchetypeRanges<TWorld> ranges) : IRangeJob where TWorld : struct, IWorld where TJob : struct, IArchetypeRangeJob
{
    public void ExecuteRange(int start, int end)
    {
        var storages = ranges.Storages;
        var starts = ranges.Starts;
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

/// <summary>
/// The archetypes a cross-archetype query runs over in its world: those it matches that have live entities, each with where its indices start in the job's
/// range. A query reuses its ranges while they still describe the world, so scheduling it allocates nothing until a matched archetype gains its first entity,
/// loses its last, uses a slot past its last index (or vector piece), or the world is recreated. Built ranges never change, so a job still running keeps its
/// own.
/// </summary>
internal sealed class ArchetypeRanges<TWorld> where TWorld : struct, IWorld
{
    private readonly int _slotsPerIndex;

    private ArchetypeRanges(ArchetypeStorage<TWorld>[] storages, int[] starts, int slotsPerIndex)
    {
        Storages = storages;
        Starts = starts;
        _slotsPerIndex = slotsPerIndex;
    }

    internal ArchetypeStorage<TWorld>[] Storages { get; }

    /// <summary>Where each archetype's indices start in the job's range, followed by the total.</summary>
    internal int[] Starts { get; }

    internal int Total => Starts[^1];

    internal static ArchetypeRanges<TWorld> Build(int[] archetypeIds, int slotsPerIndex)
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
            total = checked(total + storage.GetIndexCount(slotsPerIndex));
        }

        starts.Add(total);
        return new([.. storages], [.. starts], slotsPerIndex);
    }

    /// <summary>Whether these ranges are what <see cref="Build"/> would return now: the same storages with live entities, each with as many indices.</summary>
    internal bool Describes(int[] archetypeIds, int slotsPerIndex)
    {
        if (slotsPerIndex != _slotsPerIndex)
        {
            return false;
        }

        var index = 0;
        foreach (var archetypeId in archetypeIds)
        {
            var storage = WorldState<TWorld>.GetStorage(archetypeId);
            if (storage.ActiveCount == 0)
            {
                continue;
            }

            if (index == Storages.Length || !ReferenceEquals(Storages[index], storage) || Starts[index + 1] - Starts[index] != storage.GetIndexCount(slotsPerIndex))
            {
                return false;
            }

            index++;
        }

        return index == Storages.Length;
    }
}

/// <summary>A cross-archetype query's last ranges in one world type. Threads scheduling it at once may each build ranges; the last one written is kept.</summary>
internal static class QueryRanges<TWorld, TJob> where TWorld : struct, IWorld
{
    private static ArchetypeRanges<TWorld>? _ranges;

    internal static ArchetypeRanges<TWorld> Get(int[] archetypeIds, int slotsPerIndex)
    {
        var ranges = Volatile.Read(ref _ranges);
        if (ranges is null || !ranges.Describes(archetypeIds, slotsPerIndex))
        {
            ranges = ArchetypeRanges<TWorld>.Build(archetypeIds, slotsPerIndex);
            Volatile.Write(ref _ranges, ranges);
        }

        return ranges;
    }
}

/// <summary>A cross-archetype query's archetype ids, resolved once per world type and query, and again only when the program's schema changes.</summary>
internal static class QueryArchetypes<TJob>
{
    private static SchemaCache<int[]>? _cache;

    // The cached ids return before the resolvers' lambdas, which capture the arguments, so a cached call allocates no closure.
    internal static int[] Match(string query, Type[] components, Type[] without, Type[] ifTags, Type[] ifNotTags) =>
        Cached() ?? ResolveMatch(query, components, without, ifTags, ifNotTags);

    internal static int[] Name(string query, Type[] archetypes) => Cached() ?? ResolveName(query, archetypes);

    private static int[]? Cached()
    {
        var cache = Volatile.Read(ref _cache);
        return cache is not null && ReferenceEquals(cache.Schema, ProgramState.Schema) ? cache.Value : null;
    }

    private static int[] ResolveMatch(string query, Type[] components, Type[] without, Type[] ifTags, Type[] ifNotTags) => Resolve(schema =>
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

    private static int[] ResolveName(string query, Type[] archetypes) => Resolve(schema => [.. archetypes.Select(archetype => schema.GetId(archetype) is var id and >= 0
        ? id
        : throw new InvalidOperationException($"Query {query} names archetype {archetype}, which is not in the StarEcs schema. List its assembly in EcsSettings.Assemblies."))]);

    private static int[] Resolve(Func<RuntimeSchema, int[]> resolve) => SchemaCache<int[]>.Get(ref _cache, ProgramState.Schema, resolve);
}
