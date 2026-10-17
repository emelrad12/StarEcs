namespace StarEcs.Physics.Legacy;

internal readonly record struct ConstraintBodies(int A, int B);

/// <summary>
/// Assigns constraints to colors so no two constraints of one color share a dynamic body, letting each color be solved in parallel. Static bodies
/// never move, so they do not block a color. Constraints that fit no color go to an overflow set that is solved on one thread.
/// </summary>
internal sealed class GraphColoring
{
    internal const int MaxColors = 12;

    private readonly ulong[][] _bodySets = new ulong[MaxColors][];
    private readonly int[] _rangeStarts = new int[MaxColors + 2];
    private int[] _colors = [];

    internal int[] Order { get; private set; } = [];

    internal (int Start, int Count) OverflowRange => GetColorRange(MaxColors);

    internal ReadOnlySpan<int> Overflow => GetSpan(MaxColors);

    internal (int Start, int Count) GetColorRange(int color) => (_rangeStarts[color], _rangeStarts[color + 1] - _rangeStarts[color]);

    internal ReadOnlySpan<int> GetColor(int color) => GetSpan(color);

    internal void Assign(ReadOnlySpan<ConstraintBodies> constraints, ReadOnlySpan<bool> isStatic)
    {
        var words = (isStatic.Length + 63) / 64;
        for (var color = 0; color < MaxColors; color++)
        {
            if (_bodySets[color] is null || _bodySets[color].Length < words)
            {
                _bodySets[color] = new ulong[Math.Max(words, 2 * (_bodySets[color]?.Length ?? 0))];
            }
            else
            {
                Array.Clear(_bodySets[color], 0, words);
            }
        }

        if (_colors.Length < constraints.Length)
        {
            _colors = new int[Math.Max(constraints.Length, 2 * _colors.Length)];
            Order = new int[_colors.Length];
        }

        Array.Clear(_rangeStarts);
        for (var index = 0; index < constraints.Length; index++)
        {
            var (a, b) = constraints[index];
            var color = 0;
            for (; color < MaxColors; color++)
            {
                ulong[] set = _bodySets[color];
                if ((!isStatic[a] && Contains(set, a)) || (!isStatic[b] && Contains(set, b)))
                {
                    continue;
                }

                if (!isStatic[a])
                {
                    set[a >> 6] |= 1UL << a;
                }

                if (!isStatic[b])
                {
                    set[b >> 6] |= 1UL << b;
                }

                break;
            }

            _colors[index] = color;
            _rangeStarts[color + 1]++;
        }

        for (var color = 0; color <= MaxColors; color++)
        {
            _rangeStarts[color + 1] += _rangeStarts[color];
        }

        Span<int> cursors = stackalloc int[MaxColors + 1];
        _rangeStarts.AsSpan(0, MaxColors + 1).CopyTo(cursors);
        for (var index = 0; index < constraints.Length; index++)
        {
            Order[cursors[_colors[index]]++] = index;
        }
    }

    private ReadOnlySpan<int> GetSpan(int color) => Order.AsSpan(_rangeStarts[color], _rangeStarts[color + 1] - _rangeStarts[color]);

    private static bool Contains(ulong[] set, int body) => (set[body >> 6] & (1UL << body)) != 0;
}
