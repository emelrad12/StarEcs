using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Physics;

/// <summary>Called for each item a box query reaches.</summary>
internal interface IBoxVisitor
{
    void Visit(int item);
}

/// <summary>Called for each item a ray query reaches. It returns how far along the ray is still of interest, so a hit shortens the search.</summary>
internal interface IRayVisitor
{
    double Visit(int item, double latest);
}

/// <summary>
/// A bounding volume hierarchy over axis-aligned boxes in doubles, four children to a node. The boxes are sorted along a space-filling
/// curve, and the tree is implicit in that order: the items are level 0, and node <c>n</c> of each level above holds nodes <c>4n</c> to <c>4n + 3</c> of the
/// level below. It is built from nothing each time and keeps its arrays, so building allocates only at a new peak. What only building needs is in
/// <paramref name="scratch"/>, which trees that are not built at the same time can share.
/// </summary>
internal sealed class BoxTree(BoxTreeScratch scratch)
{
    private const int MaxLevels = 16;

    // Every level's boxes, each level padded to a multiple of four with boxes nothing reaches. One array per bound lets a query load a bound of four children at once.
    private double[] _minX = [], _minY = [], _minZ = [], _maxX = [], _maxY = [], _maxZ = [];
    private readonly int[] _levelStart = new int[MaxLevels];
    private readonly int[] _levelCount = new int[MaxLevels];
    private int _levels;

    private int[] _itemAt = [];
    private int[] _positionOf = [];

    /// <summary>A tree with scratch space of its own.</summary>
    internal BoxTree() : this(new BoxTreeScratch())
    {
    }

    /// <summary>The number of items in the tree.</summary>
    internal int Count { get; private set; }

    /// <summary>The box around every item of a tree that has some.</summary>
    internal (Vector3 Low, Vector3 High) Bounds
    {
        get
        {
            int root = _levelStart[_levels - 1];
            return (new((float)_minX[root], (float)_minY[root], (float)_minZ[root]), new((float)_maxX[root], (float)_maxY[root], (float)_maxZ[root]));
        }
    }

    /// <summary>
    /// Builds the tree over <paramref name="boxes"/>, whose indices are the items. Every bound must be finite.
    /// </summary>
    internal void Build(ReadOnlySpan<Bounds> boxes)
    {
        int count = boxes.Length;
        Count = count;
        _levels = 0;
        if (count == 0) return;

        Reserve(count);
        SortAlongCurve(boxes);

        int start = 0, levelCount = count;
        _levelStart[0] = 0;
        _levelCount[0] = count;
        for (int position = 0; position < count; position++)
        {
            int item = _itemAt[position];
            _positionOf[item] = position;
            ref readonly Bounds box = ref boxes[item];
            (_minX[position], _minY[position], _minZ[position]) = box.Min;
            (_maxX[position], _maxY[position], _maxZ[position]) = box.Max;
        }

        Pad(start + levelCount, start + Padded(levelCount));
        _levels = 1;
        while (levelCount > 1 || _levels == 1)
        {
            int childStart = start, childCount = levelCount;
            start += Padded(levelCount);
            levelCount = (levelCount + 3) / 4;
            _levelStart[_levels] = start;
            _levelCount[_levels] = levelCount;
            for (int node = 0; node < levelCount; node++) Enclose(start + node, childStart + node * 4, Math.Min(4, childCount - node * 4));
            Pad(start + levelCount, start + Padded(levelCount));
            _levels++;
        }
    }

    /// <summary>Grows the box of <paramref name="item"/>, and of every node above it, to hold <paramref name="box"/> too.</summary>
    internal void Extend(int item, in Bounds box)
    {
        int index = _positionOf[item];
        for (int level = 0; level < _levels; level++)
        {
            int at = _levelStart[level] + index;
            _minX[at] = Math.Min(_minX[at], box.Min.X);
            _minY[at] = Math.Min(_minY[at], box.Min.Y);
            _minZ[at] = Math.Min(_minZ[at], box.Min.Z);
            _maxX[at] = Math.Max(_maxX[at], box.Max.X);
            _maxY[at] = Math.Max(_maxY[at], box.Max.Y);
            _maxZ[at] = Math.Max(_maxZ[at], box.Max.Z);
            index >>= 2;
        }
    }

    /// <summary>Visits every item whose box overlaps <paramref name="box"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void QueryBox<TVisitor>(scoped in Bounds box, ref TVisitor visitor) where TVisitor : struct, IBoxVisitor, allows ref struct
    {
        if (_levels == 0) return;
        Vector256<double> queryMinX = Vector256.Create(box.Min.X), queryMinY = Vector256.Create(box.Min.Y), queryMinZ = Vector256.Create(box.Min.Z);
        Vector256<double> queryMaxX = Vector256.Create(box.Max.X), queryMaxY = Vector256.Create(box.Max.Y), queryMaxZ = Vector256.Create(box.Max.Z);
        ref double nodeMinX = ref MemoryMarshal.GetArrayDataReference(_minX), nodeMinY = ref MemoryMarshal.GetArrayDataReference(_minY), nodeMinZ = ref MemoryMarshal.GetArrayDataReference(_minZ);
        ref double nodeMaxX = ref MemoryMarshal.GetArrayDataReference(_maxX), nodeMaxY = ref MemoryMarshal.GetArrayDataReference(_maxY), nodeMaxZ = ref MemoryMarshal.GetArrayDataReference(_maxZ);

        Span<int> stack = stackalloc int[MaxLevels * 4];
        int depth = 0;
        stack[depth++] = Pack(_levels - 1, 0);
        while (depth > 0)
        {
            int packed = stack[--depth];
            int level = packed >>> 27, node = packed & ((1 << 27) - 1);
            int childLevel = level - 1, firstChild = node * 4;
            nint at = _levelStart[childLevel] + firstChild;
            Vector256<double> overlaps =
                Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref nodeMinX, (nuint)at), queryMaxX) & Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref nodeMaxX, (nuint)at), queryMinX)
                & Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref nodeMinY, (nuint)at), queryMaxY) & Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref nodeMaxY, (nuint)at), queryMinY)
                & Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref nodeMinZ, (nuint)at), queryMaxZ) & Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref nodeMaxZ, (nuint)at), queryMinZ);
            uint mask = overlaps.ExtractMostSignificantBits();
            while (mask != 0)
            {
                int child = firstChild + (int)Bmi1.TrailingZeroCount(mask);
                mask = Bmi1.ResetLowestSetBit(mask);
                if (childLevel == 0) visitor.Visit(_itemAt[child]);
                else stack[depth++] = Pack(childLevel, child);
            }
        }
    }

    /// <summary>
    /// Visits every item whose box, grown by <paramref name="radius"/>, the segment from the origin to <c>origin + direction</c> passes through no later than
    /// the fraction the visitor last returned. <paramref name="latest"/> is the fraction to start from, usually 1. Of the nodes below a node, the one the segment
    /// enters first comes first, so a visitor that keeps the first hit soon has it, and most of what lies behind is left out. The up to four items of the lowest
    /// nodes come in any order.
    /// </summary>
    internal void QueryRay<TVisitor>(double originX, double originY, double originZ, double directionX, double directionY, double directionZ, double radius, double latest,
        ref TVisitor visitor) where TVisitor : struct, IRayVisitor, allows ref struct
    {
        // A zero component must be +0, whose inverse is +infinity, for the face handling of the slab test: -UnitX is (-1, -0, -0), and the inverse of -0
        // would turn both bounds of a slab the origin lies on into the same infinity.
        (directionX, directionY, directionZ) = (PositiveZero(directionX), PositiveZero(directionY), PositiveZero(directionZ));
        if (directionX == 0 || directionY == 0 || directionZ == 0)
            QueryRay<TVisitor, AxisParallel>(originX, originY, originZ, directionX, directionY, directionZ, radius, latest, ref visitor);
        else
            QueryRay<TVisitor, Oblique>(originX, originY, originZ, directionX, directionY, directionZ, radius, latest, ref visitor);
    }

    /// <summary>
    /// The slab test, four children at a time. A direction component of zero has an infinite inverse, so a box's slab on that axis is all or nothing; when
    /// the origin lies exactly on the slab's face, zero times infinity gives not-a-number, which <typeparamref name="TDirection"/> then counts as inside. A
    /// direction without zero components never needs that, and its form leaves the check out.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SkipLocalsInit]
    private void QueryRay<TVisitor, TDirection>(double originX, double originY, double originZ, double directionX, double directionY, double directionZ, double radius,
        double latest, ref TVisitor visitor) where TVisitor : struct, IRayVisitor, allows ref struct where TDirection : struct, IRayDirection
    {
        if (_levels == 0) return;
        Vector256<double> grow = Vector256.Create(radius);
        Vector256<double> ox = Vector256.Create(originX), oy = Vector256.Create(originY), oz = Vector256.Create(originZ);
        Vector256<double> ix = Vector256.Create(1 / directionX), iy = Vector256.Create(1 / directionY), iz = Vector256.Create(1 / directionZ);
        ref double nodeMinX = ref MemoryMarshal.GetArrayDataReference(_minX), nodeMinY = ref MemoryMarshal.GetArrayDataReference(_minY), nodeMinZ = ref MemoryMarshal.GetArrayDataReference(_minZ);
        ref double nodeMaxX = ref MemoryMarshal.GetArrayDataReference(_maxX), nodeMaxY = ref MemoryMarshal.GetArrayDataReference(_maxY), nodeMaxZ = ref MemoryMarshal.GetArrayDataReference(_maxZ);

        // The nodes still to be looked at, each with when the segment enters it, the next one last.
        Span<(double Enter, int Packed)> stack = stackalloc (double, int)[MaxLevels * 4];
        Span<double> enters = stackalloc double[4];
        int depth = 0;
        (double Enter, int Packed) next = (0, Pack(_levels - 1, 0));
        while (true)
        {
            int level = next.Packed >>> 27, node = next.Packed & ((1 << 27) - 1);
            int childLevel = level - 1, firstChild = node * 4;
            nint at = _levelStart[childLevel] + firstChild;

            Vector256<double> nearX = (Vector256.LoadUnsafe(ref nodeMinX, (nuint)at) - grow - ox) * ix, farX = (Vector256.LoadUnsafe(ref nodeMaxX, (nuint)at) + grow - ox) * ix;
            Vector256<double> nearY = (Vector256.LoadUnsafe(ref nodeMinY, (nuint)at) - grow - oy) * iy, farY = (Vector256.LoadUnsafe(ref nodeMaxY, (nuint)at) + grow - oy) * iy;
            Vector256<double> nearZ = (Vector256.LoadUnsafe(ref nodeMinZ, (nuint)at) - grow - oz) * iz, farZ = (Vector256.LoadUnsafe(ref nodeMaxZ, (nuint)at) + grow - oz) * iz;
            if (TDirection.MayBeOnAFace)
            {
                nearX = OnFaceIsInside(nearX, double.NegativeInfinity);
                farX = OnFaceIsInside(farX, double.PositiveInfinity);
                nearY = OnFaceIsInside(nearY, double.NegativeInfinity);
                farY = OnFaceIsInside(farY, double.PositiveInfinity);
                nearZ = OnFaceIsInside(nearZ, double.NegativeInfinity);
                farZ = OnFaceIsInside(farZ, double.PositiveInfinity);
            }

            Vector256<double> enter = Vector256.Max(Vector256.Max(Vector256.Min(nearX, farX), Vector256.Min(nearY, farY)), Vector256.Min(nearZ, farZ));
            Vector256<double> leave = Vector256.Min(Vector256.Min(Vector256.Max(nearX, farX), Vector256.Max(nearY, farY)), Vector256.Max(nearZ, farZ));
            Vector256<double> reached = Vector256.LessThanOrEqual(enter, leave) & Vector256.GreaterThanOrEqual(leave, Vector256<double>.Zero)
                & Vector256.LessThanOrEqual(enter, Vector256.Create(latest));
            uint mask = reached.ExtractMostSignificantBits();
            // Children that the segment starts in are entered together, at the start.
            Vector256.Max(enter, Vector256<double>.Zero).CopyTo(enters);
            if (childLevel == 0)
            {
                for (; mask != 0; mask = Bmi1.ResetLowestSetBit(mask))
                {
                    int lane = (int)Bmi1.TrailingZeroCount(mask);
                    if (enters[lane] <= latest) latest = visitor.Visit(_itemAt[firstChild + lane], latest);
                }
            }
            else if (mask != 0)
            {
                // The one entered first is next, and the others wait, farthest at the bottom.
                int lane = (int)Bmi1.TrailingZeroCount(mask), bottom = depth;
                next = (enters[lane], Pack(childLevel, firstChild + lane));
                for (mask = Bmi1.ResetLowestSetBit(mask); mask != 0; mask = Bmi1.ResetLowestSetBit(mask))
                {
                    lane = (int)Bmi1.TrailingZeroCount(mask);
                    (double Enter, int Packed) waits = (enters[lane], Pack(childLevel, firstChild + lane));
                    if (waits.Enter < next.Enter) (next, waits) = (waits, next);
                    int slot = depth++;
                    for (; slot > bottom && stack[slot - 1].Enter < waits.Enter; slot--) stack[slot] = stack[slot - 1];
                    stack[slot] = waits;
                }

                continue;
            }

            do
            {
                if (depth == 0) return;
                next = stack[--depth];
            }
            while (next.Enter > latest);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double PositiveZero(double value) => double.IsFinite(1 / value) ? value : 0.0;

    /// <summary>Replaces the not-a-number lanes of a slab bound, where the origin lies on a face square to a zero direction, with an unbounded one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> OnFaceIsInside(Vector256<double> bound, double unbounded) =>
        Vector256.ConditionalSelect(Vector256.Equals(bound, bound), bound, Vector256.Create(unbounded));

    /// <summary>Whether a ray's direction may have a zero component, so that a slab bound may be not-a-number.</summary>
    private interface IRayDirection
    {
        static abstract bool MayBeOnAFace { get; }
    }

    private struct Oblique : IRayDirection
    {
        public static bool MayBeOnAFace => false;
    }

    private struct AxisParallel : IRayDirection
    {
        public static bool MayBeOnAFace => true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Pack(int level, int node) => (level << 27) | node;

    private static int Padded(int count) => (count + 3) & ~3;

    private void Reserve(int count)
    {
        // Level sizes shrink by four each time, so all levels fit in under twice the items, plus padding per level.
        int boxes = Padded(count) * 2 + MaxLevels * 4;
        if (_minX.Length < boxes)
        {
            int capacity = Math.Max(boxes, _minX.Length * 2);
            _minX = new double[capacity];
            _minY = new double[capacity];
            _minZ = new double[capacity];
            _maxX = new double[capacity];
            _maxY = new double[capacity];
            _maxZ = new double[capacity];
        }

        if (_itemAt.Length < count)
        {
            int capacity = Math.Max(count, _itemAt.Length * 2);
            _itemAt = new int[capacity];
            _positionOf = new int[capacity];
        }

        scratch.Reserve(count);
    }

    /// <summary>Fills positions with boxes nothing reaches: a box query fails on their minimum and a ray query on entering them.</summary>
    private void Pad(int from, int to)
    {
        for (int at = from; at < to; at++)
        {
            (_minX[at], _minY[at], _minZ[at]) = (double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
            (_maxX[at], _maxY[at], _maxZ[at]) = (double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        }
    }

    private void Enclose(int at, int firstChild, int children)
    {
        double minX = _minX[firstChild], minY = _minY[firstChild], minZ = _minZ[firstChild];
        double maxX = _maxX[firstChild], maxY = _maxY[firstChild], maxZ = _maxZ[firstChild];
        for (int child = firstChild + 1; child < firstChild + children; child++)
        {
            minX = Math.Min(minX, _minX[child]);
            minY = Math.Min(minY, _minY[child]);
            minZ = Math.Min(minZ, _minZ[child]);
            maxX = Math.Max(maxX, _maxX[child]);
            maxY = Math.Max(maxY, _maxY[child]);
            maxZ = Math.Max(maxZ, _maxZ[child]);
        }

        (_minX[at], _minY[at], _minZ[at]) = (minX, minY, minZ);
        (_maxX[at], _maxY[at], _maxZ[at]) = (maxX, maxY, maxZ);
    }

    /// <summary>
    /// Orders the items by the Morton code of their box centres, 32 bits to an axis across the span of all centres, so items near each other in space are near
    /// each other in the order whatever the scale of the scene. The 96-bit code is two 48-bit keys, sorted by a stable radix sort that skips a digit all
    /// items share.
    /// </summary>
    private void SortAlongCurve(ReadOnlySpan<Bounds> boxes)
    {
        int count = boxes.Length;
        double lowX = double.PositiveInfinity, lowY = double.PositiveInfinity, lowZ = double.PositiveInfinity;
        double highX = double.NegativeInfinity, highY = double.NegativeInfinity, highZ = double.NegativeInfinity;
        foreach (ref readonly Bounds box in boxes)
        {
            (double x, double y, double z) = box.Min + box.Max;
            lowX = Math.Min(lowX, x);
            lowY = Math.Min(lowY, y);
            lowZ = Math.Min(lowZ, z);
            highX = Math.Max(highX, x);
            highY = Math.Max(highY, y);
            highZ = Math.Max(highZ, z);
        }

        ulong[] keyHigh = scratch.KeyHigh, keyLow = scratch.KeyLow;
        double scaleX = Scale(lowX, highX), scaleY = Scale(lowY, highY), scaleZ = Scale(lowZ, highZ);
        for (int item = 0; item < count; item++)
        {
            Double3 centre = boxes[item].Min + boxes[item].Max;
            uint x = (uint)((centre.X - lowX) * scaleX), y = (uint)((centre.Y - lowY) * scaleY), z = (uint)((centre.Z - lowZ) * scaleZ);
            keyHigh[item] = Interleave(x >> 16, y >> 16, z >> 16);
            keyLow[item] = Interleave(x & 0xFFFF, y & 0xFFFF, z & 0xFFFF);
            _itemAt[item] = item;
        }

        int[] from = _itemAt, to = scratch.Items;
        for (int pass = 0; pass < 6; pass++)
        {
            ulong[] keys = pass < 3 ? keyLow : keyHigh;
            int shift = pass % 3 * 16;
            if (SortByDigit(count, keys, shift, from, to)) (from, to) = (to, from);
        }

        if (!ReferenceEquals(from, _itemAt)) from.AsSpan(0, count).CopyTo(_itemAt);
    }

    private static double Scale(double low, double high) => high > low ? uint.MaxValue / (high - low) : 0;

    /// <summary>Spreads the low 16 bits of each of three numbers three bits apart and combines them into one 48-bit Morton code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Interleave(uint x, uint y, uint z) =>
        Bmi2.X64.ParallelBitDeposit(x, 0x0000_2492_4924_9249UL) | Bmi2.X64.ParallelBitDeposit(y, 0x0000_4924_9249_2492UL) | Bmi2.X64.ParallelBitDeposit(z, 0x0000_9249_2492_4924UL);

    /// <summary>One stable counting pass on 16 bits of each item's key. Returns false, having moved nothing, when every item has the same digit.</summary>
    private bool SortByDigit(int count, ulong[] keys, int shift, int[] from, int[] to)
    {
        Span<int> histogram = scratch.Histogram;
        histogram.Clear();
        for (int index = 0; index < count; index++) histogram[(int)(keys[from[index]] >> shift) & 0xFFFF]++;
        if (histogram[(int)(keys[from[0]] >> shift) & 0xFFFF] == count) return false;

        int total = 0;
        for (int digit = 0; digit < histogram.Length; digit++)
        {
            int size = histogram[digit];
            histogram[digit] = total;
            total += size;
        }

        for (int index = 0; index < count; index++)
        {
            int item = from[index];
            to[histogram[(int)(keys[item] >> shift) & 0xFFFF]++] = item;
        }

        return true;
    }
}

/// <summary>What building a <see cref="BoxTree"/> needs and searching it does not: the items' sort keys, room to reorder them and the counts of a sorting pass.</summary>
internal sealed class BoxTreeScratch
{
    internal readonly int[] Histogram = new int[1 << 16];

    internal int[] Items { get; private set; } = [];

    internal ulong[] KeyHigh { get; private set; } = [];

    internal ulong[] KeyLow { get; private set; } = [];

    internal void Reserve(int count)
    {
        if (Items.Length >= count) return;
        int capacity = Math.Max(count, Items.Length * 2);
        (Items, KeyHigh, KeyLow) = (new int[capacity], new ulong[capacity], new ulong[capacity]);
    }
}
