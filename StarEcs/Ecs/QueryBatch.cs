using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs;

/// <summary>
/// One piece of a batch, as a vectorized query's callback receives it (batched queries spec C5): <see cref="Length"/> consecutive entities from
/// <see cref="FirstSlot"/>, which every component span of the call covers, and the bits of those that matched the query.
/// </summary>
/// <remarks>
/// The spans cover every entity of the piece, matched or not. <b>A callback writes only elements whose <see cref="Mask"/> bit is set</b> (C7, D8): dead
/// slots must stay <c>default</c>, and live entities a tag filter skipped must not change. Writing a whole vector is fine where every lane matched, as when
/// <see cref="IsFull"/> is true; otherwise blend, for example with <c>Vector256.ConditionalSelect(batch.LaneMask&lt;float&gt;(index), updated, original)</c>.
/// Reading any element is fine. Nothing checks the rule.
/// </remarks>
public readonly ref struct QueryBatch
{
    private readonly ReadOnlySpan<ulong> _mask;

    internal QueryBatch(ReadOnlySpan<ulong> mask, int firstSlot, int length, bool isFull)
    {
        _mask = mask;
        FirstSlot = firstSlot;
        Length = length;
        IsFull = isFull;
    }

    /// <summary>
    /// The piece's match bits: bit <c>i</c> of word <c>i / 64</c> is set when entity <c>i</c> of the piece matched. A piece of fewer than 64 entities is one
    /// word, of which the low <see cref="Length"/> bits are used. The mask lives on the walk's stack and is valid only during the call.
    /// </summary>
    public ReadOnlySpan<ulong> Mask => _mask;

    /// <summary>The slot of the piece's first entity, where every component span of the call starts.</summary>
    public int FirstSlot { get; }

    /// <summary>The entities in the piece, and the elements in every component span of the call: always the query's <c>VectorSize</c> (C6, D7).</summary>
    public int Length { get; }

    /// <summary>Whether every entity of the piece matched, so whole vectors may be written without blending.</summary>
    public bool IsFull { get; }

    /// <summary>Whether entity <paramref name="index"/> of the piece matched the query: its bit in <see cref="Mask"/>, for per-entity work inside a piece.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSelected(int index)
    {
        if ((uint)index >= (uint)Length)
        {
            ThrowIndexOutsidePiece(index, Length);
        }

        return (_mask[index >> 6] & (1UL << index)) != 0;
    }

    /// <summary>
    /// All-ones in lane <c>j</c> when entity <paramref name="index"/> + <c>j</c> of the piece matched, and zero otherwise, for every lane type
    /// <c>Vector256&lt;T&gt;</c> supports: 1-, 2-, 4- and 8-byte lanes (batched queries spec D9, as amended by columnar components spec D8).
    /// <paramref name="index"/> must be a multiple of <c>Vector256&lt;T&gt;.Count</c> inside the piece.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<T> LaneMask<T>(int index) where T : unmanaged
    {
        var lanes = Vector256<T>.Count;
        if ((uint)index >= (uint)Length || (index & (lanes - 1)) != 0)
        {
            ThrowBadLaneIndex(index, lanes, Length);
        }

        return LaneMasks.Create<T>(_mask, index);
    }

    // Throws live outside IsSelected and LaneMask, so they stay small enough to inline into the callback's loops.
    [DoesNotReturn]
    private static void ThrowIndexOutsidePiece(int index, int length) =>
        throw new ArgumentOutOfRangeException(nameof(index), index, $"The piece has {length} entities.");

    [DoesNotReturn]
    private static void ThrowBadLaneIndex(int index, int lanes, int length) =>
        throw new ArgumentOutOfRangeException(nameof(index), index, $"A lane mask starts at a multiple of {lanes} inside the piece of {length}.");
}

/// <summary>A piece of a batch for a vectorized query over several archetypes, with world handles for its entities (batched queries spec D10, D14).</summary>
/// <remarks>The masked-lane rule of <see cref="QueryBatch"/> applies.</remarks>
public readonly ref struct QueryBatch<TWorld> where TWorld : struct, IWorld
{
    private readonly QueryBatch _batch;
    private readonly uint[] _generations;
    private readonly int _archetypeId;

    internal QueryBatch(QueryBatch batch, uint[] generations, int archetypeId)
    {
        _batch = batch;
        _generations = generations;
        _archetypeId = archetypeId;
    }

    /// <inheritdoc cref="QueryBatch.Mask"/>
    public ReadOnlySpan<ulong> Mask => _batch.Mask;

    /// <inheritdoc cref="QueryBatch.FirstSlot"/>
    public int FirstSlot => _batch.FirstSlot;

    /// <inheritdoc cref="QueryBatch.Length"/>
    public int Length => _batch.Length;

    /// <inheritdoc cref="QueryBatch.IsFull"/>
    public bool IsFull => _batch.IsFull;

    /// <inheritdoc cref="QueryBatch.LaneMask{T}"/>
    public Vector256<T> LaneMask<T>(int index) where T : unmanaged => _batch.LaneMask<T>(index);

    /// <inheritdoc cref="QueryBatch.IsSelected"/>
    public bool IsSelected(int index) => _batch.IsSelected(index);

    /// <summary>The world handle of entity <paramref name="index"/> of the piece, read from its slot's current generation. Meant for matched entities.</summary>
    public Entity<TWorld> GetEntity(int index) => new(_archetypeId, QueryBatchEntities.GetSlot(_batch, index), QueryBatchEntities.GetGeneration(_batch, _generations, index));
}

/// <summary>A piece of a batch for a vectorized query over one archetype, with typed handles for its entities (batched queries spec D10, D14).</summary>
/// <remarks>The masked-lane rule of <see cref="QueryBatch"/> applies.</remarks>
public readonly ref struct QueryBatch<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    private readonly QueryBatch _batch;
    private readonly uint[] _generations;

    internal QueryBatch(QueryBatch batch, uint[] generations)
    {
        _batch = batch;
        _generations = generations;
    }

    /// <inheritdoc cref="QueryBatch.Mask"/>
    public ReadOnlySpan<ulong> Mask => _batch.Mask;

    /// <inheritdoc cref="QueryBatch.FirstSlot"/>
    public int FirstSlot => _batch.FirstSlot;

    /// <inheritdoc cref="QueryBatch.Length"/>
    public int Length => _batch.Length;

    /// <inheritdoc cref="QueryBatch.IsFull"/>
    public bool IsFull => _batch.IsFull;

    /// <inheritdoc cref="QueryBatch.LaneMask{T}"/>
    public Vector256<T> LaneMask<T>(int index) where T : unmanaged => _batch.LaneMask<T>(index);

    /// <inheritdoc cref="QueryBatch.IsSelected"/>
    public bool IsSelected(int index) => _batch.IsSelected(index);

    /// <summary>The typed handle of entity <paramref name="index"/> of the piece, read from its slot's current generation. Meant for matched entities.</summary>
    public Entity<TWorld, TArchetype> GetEntity(int index) => new(QueryBatchEntities.GetSlot(_batch, index), QueryBatchEntities.GetGeneration(_batch, _generations, index));
}

/// <summary>The slot and generation behind <c>GetEntity</c>, shared by the handle-carrying batches.</summary>
internal static class QueryBatchEntities
{
    internal static int GetSlot(QueryBatch batch, int index)
    {
        if ((uint)index >= (uint)batch.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, $"The piece has {batch.Length} entities.");
        }

        return batch.FirstSlot + index;
    }

    internal static uint GetGeneration(QueryBatch batch, uint[] generations, int index) => Volatile.Read(ref generations[batch.FirstSlot + index]);
}

/// <summary>A vectorized query's per-piece work: the walk calls <see cref="Visit"/> for each piece with a match, specialized per visitor struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IBatchVisitor
{
    /// <summary>
    /// The query's vector size, the entities in each piece. A constant of the visitor type rather than an argument, so the JIT compiles the walk and the
    /// callback for that size: the piece loops unroll and the spans' bounds checks fold away.
    /// </summary>
    static abstract int VectorSize { get; }

    void Visit(QueryBatch batch);
}

/// <summary>
/// Lane masks from match bits, for <see cref="QueryBatch.LaneMask{T}"/> and a columnar component's masked store: all-ones in lane <c>j</c> when bit
/// <c>index + j</c> of <c>mask</c> is set. Callers check that <c>index</c> is a multiple of the lane count inside the piece.
/// </summary>
internal static class LaneMasks
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<T> Create<T>(ReadOnlySpan<ulong> mask, int index) => Create<T>(mask[index >> 6] >> (index & 63));

    /// <summary>The lanes of a vector whose first lane's entity is bit 0 of <paramref name="bits"/>: all ones where the bit is set.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<T> Create<T>(ulong bits)
    {
        if (Unsafe.SizeOf<T>() == sizeof(byte))
        {
            // Byte j of the lanes tests bit j: each lane takes the byte of the 32 bits that holds its bit, then its bit within that byte.
            var byteOfLane = Vector256.Create((byte)0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3);
            var bitOfLane = Vector256.Create((byte)1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128);
            var spread = Avx2.Shuffle(Vector256.Create((uint)bits).AsByte(), byteOfLane);
            return Unsafe.BitCast<Vector256<byte>, Vector256<T>>(Vector256.Equals(spread & bitOfLane, bitOfLane));
        }

        if (Unsafe.SizeOf<T>() == sizeof(ushort))
        {
            var laneBits = Vector256.Create((ushort)1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768);
            return Unsafe.BitCast<Vector256<ushort>, Vector256<T>>(Vector256.Equals(Vector256.Create((ushort)bits) & laneBits, laneBits));
        }

        if (Unsafe.SizeOf<T>() == sizeof(uint))
        {
            var laneBits = Vector256.Create(1u, 2u, 4u, 8u, 16u, 32u, 64u, 128u);
            return Unsafe.BitCast<Vector256<uint>, Vector256<T>>(Vector256.Equals(Vector256.Create((uint)bits) & laneBits, laneBits));
        }

        if (Unsafe.SizeOf<T>() == sizeof(ulong))
        {
            var laneBits = Vector256.Create(1ul, 2ul, 4ul, 8ul);
            return Unsafe.BitCast<Vector256<ulong>, Vector256<T>>(Vector256.Equals(Vector256.Create(bits) & laneBits, laneBits));
        }

        // Every type Vector256 supports has 1-, 2-, 4- or 8-byte lanes, and callers read Vector256<T>.Count first, which throws NotSupportedException for any other.
        throw new UnreachableException();
    }
}
