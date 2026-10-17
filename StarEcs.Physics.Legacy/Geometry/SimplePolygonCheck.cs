using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// Tests every pair of outline edges. This is quadratic in the outline's vertex count, which shape creation accepts because outlines are capped
/// and shapes are created only at load time.
/// </summary>
internal static class SimplePolygonCheck
{
    internal static bool IsSimple(ReadOnlySpan<Vector2> outline)
    {
        var count = outline.Length;
        for (var first = 0; first < count; first++)
        {
            Vector2 firstStart = outline[first];
            Vector2 firstEnd = outline[(first + 1) % count];
            for (var second = first + 1; second < count; second++)
            {
                Vector2 secondStart = outline[second];
                Vector2 secondEnd = outline[(second + 1) % count];
                if (second == first + 1)
                {
                    if (FoldsBack(firstStart, firstEnd, secondEnd))
                    {
                        return false;
                    }
                }
                else if (first == 0 && second == count - 1)
                {
                    if (FoldsBack(secondStart, firstStart, firstEnd))
                    {
                        return false;
                    }
                }
                else if (SegmentsTouch(firstStart, firstEnd, secondStart, secondEnd))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Adjacent edges overlap only when they are collinear and turn back on each other.
    private static bool FoldsBack(Vector2 previous, Vector2 shared, Vector2 next)
    {
        var incoming = shared - previous;
        var outgoing = next - shared;
        return PolygonMath.Cross(incoming, outgoing) == 0 && Vector2.Dot(incoming, outgoing) < 0;
    }

    private static bool SegmentsTouch(Vector2 firstStart, Vector2 firstEnd, Vector2 secondStart, Vector2 secondEnd)
    {
        var startSide = Orientation(secondStart, secondEnd, firstStart);
        var endSide = Orientation(secondStart, secondEnd, firstEnd);
        var otherStartSide = Orientation(firstStart, firstEnd, secondStart);
        var otherEndSide = Orientation(firstStart, firstEnd, secondEnd);
        if (startSide * endSide < 0 && otherStartSide * otherEndSide < 0)
        {
            return true;
        }

        return (startSide == 0 && WithinBounds(secondStart, secondEnd, firstStart)) || (endSide == 0 && WithinBounds(secondStart, secondEnd, firstEnd)) ||
               (otherStartSide == 0 && WithinBounds(firstStart, firstEnd, secondStart)) || (otherEndSide == 0 && WithinBounds(firstStart, firstEnd, secondEnd));
    }

    private static int Orientation(Vector2 start, Vector2 end, Vector2 point) => MathF.Sign(PolygonMath.Cross(end - start, point - start));

    private static bool WithinBounds(Vector2 start, Vector2 end, Vector2 point) => new Aabb(Vector2.Min(start, end), Vector2.Max(start, end)).Contains(point);
}
