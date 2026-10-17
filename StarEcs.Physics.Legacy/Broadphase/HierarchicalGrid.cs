using System.Numerics;

namespace StarEcs.Physics.Legacy;

internal readonly record struct ProxyPair(int First, int Second);

/// <summary>Decides whether two overlapping proxies form a candidate pair; implemented by structs so pair finding stays statically dispatched.</summary>
internal interface IProxyPairRule
{
    bool Accepts(int first, int second);
}

/// <summary>
/// Unbounded hashed grid with power-of-two levels of cell size, rebuilt from scratch every time. Each proxy lives on the finest level whose cells
/// are at least as large as the proxy, so it occupies at most 2×2 cells. A proxy finds pairs on its own level and on every coarser level, and an
/// owner-cell rule (the cell holding the minimum corner of the two boxes' intersection) reports each pair exactly once without shared state.
/// <para>
/// Building runs in phases over ranges so callers can parallelize them: <see cref="BeginBuild"/>, <see cref="ClassifyRange"/>,
/// <see cref="AllocateEntries"/>, <see cref="WriteEntriesRange"/>, <see cref="AllocateBuckets"/>, then <see cref="ScatterRange"/>.
/// Queries are read-only and may run concurrently once building has finished.
/// </para>
/// </summary>
internal sealed class HierarchicalGrid(float baseCellSize)
{
    private const int MaxLevel = 30;

    private Aabb[] _bounds = [];
    private int[] _levels = [];
    private CellRange[] _ranges = [];
    private int[] _entryOffsets = [];
    private GridEntry[] _entries = [];
    private GridEntry[] _sortedEntries = [];
    private int[] _bucketStarts = [];
    private int[] _bucketCursors = [];
    private int _bucketMask;
    private int _entryCount;
    private readonly int[] _levelStarts = new int[MaxLevel + 2];
    private int[] _proxiesByLevel = [];
    private int _coarsestLevel;

    internal int ProxyCount { get; private set; }

    internal int EntryCount => _entryCount;

    internal float CellSize(int level) => baseCellSize * (1 << level);

    internal int GetLevel(int proxy) => _levels[proxy];

    internal Aabb GetBounds(int proxy) => _bounds[proxy];

    internal void Build(ReadOnlySpan<Aabb> bounds)
    {
        BeginBuild(bounds);
        ClassifyRange(0, ProxyCount);
        AllocateEntries();
        WriteEntriesRange(0, ProxyCount);
        AllocateBuckets();
        ScatterRange(0, _entryCount);
    }

    internal void BeginBuild(ReadOnlySpan<Aabb> bounds)
    {
        ProxyCount = bounds.Length;
        EnsureCapacity(ref _bounds, ProxyCount);
        EnsureCapacity(ref _levels, ProxyCount);
        EnsureCapacity(ref _ranges, ProxyCount);
        EnsureCapacity(ref _entryOffsets, ProxyCount + 1);
        EnsureCapacity(ref _proxiesByLevel, ProxyCount);
        bounds.CopyTo(_bounds);
    }

    internal void ClassifyRange(int start, int end)
    {
        for (var proxy = start; proxy < end; proxy++)
        {
            Aabb bounds = _bounds[proxy];
            var extent = MathF.Max(bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y);
            var level = 0;
            while (level < MaxLevel && extent > CellSize(level))
            {
                level++;
            }

            _levels[proxy] = level;
            _ranges[proxy] = GetCellRange(bounds, level);
        }
    }

    internal void AllocateEntries()
    {
        Array.Clear(_levelStarts);
        var entries = 0;
        for (var proxy = 0; proxy < ProxyCount; proxy++)
        {
            _entryOffsets[proxy] = entries;
            entries += _ranges[proxy].CellCount;
            _levelStarts[_levels[proxy] + 1]++;
        }

        _entryOffsets[ProxyCount] = entries;
        _entryCount = entries;
        EnsureCapacity(ref _entries, entries);
        EnsureCapacity(ref _sortedEntries, entries);

        // Counting sort of proxies by level, used when a query region covers more cells than its level holds proxies.
        _coarsestLevel = 0;
        for (var level = 0; level <= MaxLevel; level++)
        {
            if (_levelStarts[level + 1] != 0)
            {
                _coarsestLevel = level;
            }

            _levelStarts[level + 1] += _levelStarts[level];
        }

        Span<int> cursors = stackalloc int[MaxLevel + 1];
        _levelStarts.AsSpan(0, MaxLevel + 1).CopyTo(cursors);
        for (var proxy = 0; proxy < ProxyCount; proxy++)
        {
            _proxiesByLevel[cursors[_levels[proxy]]++] = proxy;
        }

        var bucketCount = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, 2 * entries));
        _bucketMask = bucketCount - 1;
        EnsureCapacity(ref _bucketStarts, bucketCount + 1);
        EnsureCapacity(ref _bucketCursors, bucketCount);
        Array.Clear(_bucketStarts, 0, bucketCount + 1);
    }

    internal void WriteEntriesRange(int start, int end)
    {
        for (var proxy = start; proxy < end; proxy++)
        {
            CellRange range = _ranges[proxy];
            var level = _levels[proxy];
            var offset = _entryOffsets[proxy];
            for (var y = range.MinY; y <= range.MaxY; y++)
            {
                for (var x = range.MinX; x <= range.MaxX; x++)
                {
                    var bucket = Bucket(level, x, y);
                    _entries[offset++] = new(proxy, level, x, y, bucket);
                    Interlocked.Increment(ref _bucketStarts[bucket + 1]);
                }
            }
        }
    }

    internal void AllocateBuckets()
    {
        for (var bucket = 0; bucket <= _bucketMask; bucket++)
        {
            _bucketStarts[bucket + 1] += _bucketStarts[bucket];
            _bucketCursors[bucket] = _bucketStarts[bucket];
        }
    }

    internal void ScatterRange(int start, int end)
    {
        for (var entry = start; entry < end; entry++)
        {
            GridEntry value = _entries[entry];
            _sortedEntries[Interlocked.Increment(ref _bucketCursors[value.Bucket]) - 1] = value;
        }
    }

    internal void FindAllPairs<TRule>(ref TRule rule, List<ProxyPair> pairs) where TRule : struct, IProxyPairRule
    {
        for (var proxy = 0; proxy < ProxyCount; proxy++)
        {
            FindPairs(proxy, ref rule, pairs);
        }
    }

    /// <summary>Adds the pairs this proxy is responsible for: same-level partners with a higher index, and every overlapping coarser proxy.</summary>
    internal void FindPairs<TRule>(int proxy, ref TRule rule, List<ProxyPair> pairs) where TRule : struct, IProxyPairRule
    {
        Aabb bounds = _bounds[proxy];
        var proxyLevel = _levels[proxy];
        for (var level = proxyLevel; level <= _coarsestLevel; level++)
        {
            if (_levelStarts[level] == _levelStarts[level + 1])
            {
                continue;
            }

            CellRange range = level == proxyLevel ? _ranges[proxy] : GetCellRange(bounds, level);
            for (var y = range.MinY; y <= range.MaxY; y++)
            {
                for (var x = range.MinX; x <= range.MaxX; x++)
                {
                    var bucket = Bucket(level, x, y);
                    for (var index = _bucketStarts[bucket]; index < _bucketStarts[bucket + 1]; index++)
                    {
                        GridEntry entry = _sortedEntries[index];
                        if (entry.Level != level || entry.X != x || entry.Y != y || (level == proxyLevel && entry.Proxy <= proxy))
                        {
                            continue;
                        }

                        Aabb other = _bounds[entry.Proxy];
                        if (bounds.Overlaps(other) && IsOwnerCell(bounds, other, level, x, y) && rule.Accepts(Math.Min(proxy, entry.Proxy), Math.Max(proxy, entry.Proxy)))
                        {
                            pairs.Add(new(Math.Min(proxy, entry.Proxy), Math.Max(proxy, entry.Proxy)));
                        }
                    }
                }
            }
        }
    }

    /// <summary>Adds every proxy whose bounds overlap the query box, each once.</summary>
    internal void QueryAabb(Aabb query, List<int> results)
    {
        for (var level = 0; level <= _coarsestLevel; level++)
        {
            var levelCount = _levelStarts[level + 1] - _levelStarts[level];
            if (levelCount == 0)
            {
                continue;
            }

            CellRange range = GetCellRange(query, level);
            if ((long)(range.MaxX - range.MinX + 1) * (range.MaxY - range.MinY + 1) > levelCount)
            {
                for (var index = _levelStarts[level]; index < _levelStarts[level + 1]; index++)
                {
                    if (_bounds[_proxiesByLevel[index]].Overlaps(query))
                    {
                        results.Add(_proxiesByLevel[index]);
                    }
                }

                continue;
            }

            for (var y = range.MinY; y <= range.MaxY; y++)
            {
                for (var x = range.MinX; x <= range.MaxX; x++)
                {
                    var bucket = Bucket(level, x, y);
                    for (var index = _bucketStarts[bucket]; index < _bucketStarts[bucket + 1]; index++)
                    {
                        GridEntry entry = _sortedEntries[index];
                        if (entry.Level == level && entry.X == x && entry.Y == y && _bounds[entry.Proxy].Overlaps(query) && IsOwnerCell(query, _bounds[entry.Proxy], level, x, y))
                        {
                            results.Add(entry.Proxy);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Adds every proxy whose bounds the segment touches, each once, walking only the cells along the segment.</summary>
    internal void QuerySegment(Vector2 start, Vector2 end, List<int> results)
    {
        var first = results.Count;
        for (var level = 0; level <= _coarsestLevel; level++)
        {
            var levelCount = _levelStarts[level + 1] - _levelStarts[level];
            if (levelCount == 0)
            {
                continue;
            }

            var cellSize = CellSize(level);
            Vector2 delta = end - start;
            var crossedCells = MathF.Abs(delta.X) / cellSize + MathF.Abs(delta.Y) / cellSize + 2;
            if (crossedCells > levelCount)
            {
                for (var index = _levelStarts[level]; index < _levelStarts[level + 1]; index++)
                {
                    if (SegmentTouches(_bounds[_proxiesByLevel[index]], start, delta))
                    {
                        results.Add(_proxiesByLevel[index]);
                    }
                }

                continue;
            }

            WalkCells(level, start, end, results);
        }

        // A proxy spanning several crossed cells was added once per cell.
        results.Sort(first, results.Count - first, null);
        var write = first;
        for (var read = first; read < results.Count; read++)
        {
            if (read == first || results[read] != results[read - 1])
            {
                results[write++] = results[read];
            }
        }

        results.RemoveRange(write, results.Count - write);
    }

    // Amanatides–Woo traversal of the cells the segment crosses on one level.
    private void WalkCells(int level, Vector2 start, Vector2 end, List<int> results)
    {
        var cellSize = CellSize(level);
        Vector2 delta = end - start;
        var x = CellCoordinate(start.X, cellSize);
        var y = CellCoordinate(start.Y, cellSize);
        var endX = CellCoordinate(end.X, cellSize);
        var endY = CellCoordinate(end.Y, cellSize);
        var stepX = Math.Sign(delta.X);
        var stepY = Math.Sign(delta.Y);
        var nextX = stepX > 0 ? (x + 1) * cellSize : x * cellSize;
        var nextY = stepY > 0 ? (y + 1) * cellSize : y * cellSize;
        var tMaxX = stepX != 0 ? (nextX - start.X) / delta.X : float.PositiveInfinity;
        var tMaxY = stepY != 0 ? (nextY - start.Y) / delta.Y : float.PositiveInfinity;
        var tDeltaX = stepX != 0 ? cellSize / MathF.Abs(delta.X) : float.PositiveInfinity;
        var tDeltaY = stepY != 0 ? cellSize / MathF.Abs(delta.Y) : float.PositiveInfinity;
        var remaining = Math.Abs(endX - x) + Math.Abs(endY - y);
        while (true)
        {
            var bucket = Bucket(level, x, y);
            for (var index = _bucketStarts[bucket]; index < _bucketStarts[bucket + 1]; index++)
            {
                GridEntry entry = _sortedEntries[index];
                if (entry.Level == level && entry.X == x && entry.Y == y && SegmentTouches(_bounds[entry.Proxy], start, delta))
                {
                    results.Add(entry.Proxy);
                }
            }

            if (remaining-- <= 0)
            {
                break;
            }

            if (tMaxX < tMaxY)
            {
                x += stepX;
                tMaxX += tDeltaX;
            }
            else
            {
                y += stepY;
                tMaxY += tDeltaY;
            }
        }
    }

    private static bool SegmentTouches(Aabb bounds, Vector2 start, Vector2 delta)
    {
        var low = 0f;
        var high = 1f;
        return Clip(bounds.Min.X, bounds.Max.X, start.X, delta.X, ref low, ref high) && Clip(bounds.Min.Y, bounds.Max.Y, start.Y, delta.Y, ref low, ref high);
    }

    private static bool Clip(float min, float max, float origin, float delta, ref float low, ref float high)
    {
        if (delta == 0)
        {
            return origin >= min && origin <= max;
        }

        var t1 = (min - origin) / delta;
        var t2 = (max - origin) / delta;
        low = MathF.Max(low, MathF.Min(t1, t2));
        high = MathF.Min(high, MathF.Max(t1, t2));
        return low <= high;
    }

    private bool IsOwnerCell(Aabb first, Aabb second, int level, int x, int y)
    {
        var cellSize = CellSize(level);
        return CellCoordinate(MathF.Max(first.Min.X, second.Min.X), cellSize) == x && CellCoordinate(MathF.Max(first.Min.Y, second.Min.Y), cellSize) == y;
    }

    private CellRange GetCellRange(Aabb bounds, int level)
    {
        var cellSize = CellSize(level);
        return new(CellCoordinate(bounds.Min.X, cellSize), CellCoordinate(bounds.Min.Y, cellSize), CellCoordinate(bounds.Max.X, cellSize),
            CellCoordinate(bounds.Max.Y, cellSize));
    }

    private static int CellCoordinate(float value, float cellSize) => (int)MathF.Floor(value / cellSize);

    private int Bucket(int level, int x, int y) => (int)(((uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)level * 83492791u) & (uint)_bucketMask);

    private static void EnsureCapacity<T>(ref T[] array, int length)
    {
        if (array.Length < length)
        {
            array = new T[Math.Max(length, 2 * array.Length)];
        }
    }

    private readonly record struct CellRange(int MinX, int MinY, int MaxX, int MaxY)
    {
        internal int CellCount => (MaxX - MinX + 1) * (MaxY - MinY + 1);
    }

    private readonly record struct GridEntry(int Proxy, int Level, int X, int Y, int Bucket);
}
