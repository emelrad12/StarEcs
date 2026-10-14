using System.Numerics;

namespace StarEcs.Physics.Tests.Geometry;

internal static class TestOutlines
{
    internal static Vector2[] Box(float halfWidth, float halfHeight) =>
        [new(-halfWidth, -halfHeight), new(halfWidth, -halfHeight), new(halfWidth, halfHeight), new(-halfWidth, halfHeight)];

    internal static Vector2[] LShape() => [new(0, 0), new(4, 0), new(4, 1), new(1, 1), new(1, 3), new(0, 3)];

    internal static Vector2[] Comb(int teeth)
    {
        List<Vector2> outline = [new(0, 0), new(2 * teeth - 1, 0)];
        for (var tooth = teeth - 1; tooth >= 0; tooth--)
        {
            outline.Add(new(2 * tooth + 1, 3));
            outline.Add(new(2 * tooth, 3));
            if (tooth > 0)
            {
                outline.Add(new(2 * tooth, 1));
                outline.Add(new(2 * tooth - 1, 1));
            }
        }

        return [.. outline];
    }

    internal static Vector2[] RegularPolygon(int count, float radius)
    {
        var outline = new Vector2[count];
        for (var index = 0; index < count; index++)
        {
            var angle = 2 * MathF.PI * index / count;
            outline[index] = new(radius * MathF.Cos(angle), radius * MathF.Sin(angle));
        }

        return outline;
    }

    // A ship-like hull: pointed bow, notched engine block, and side indentations.
    internal static Vector2[] Hull() =>
    [
        new(60, 0), new(30, 12), new(10, 14), new(4, 24), new(-12, 24), new(-16, 16), new(-30, 16), new(-30, 6), new(-38, 6), new(-38, -6),
        new(-30, -6), new(-30, -16), new(-16, -16), new(-12, -24), new(4, -24), new(10, -14), new(30, -12),
    ];

    internal static Vector2[] Star(int points, float outerRadius, float innerRadius)
    {
        var outline = new Vector2[2 * points];
        for (var index = 0; index < outline.Length; index++)
        {
            var angle = MathF.PI * index / points;
            var radius = index % 2 == 0 ? outerRadius : innerRadius;
            outline[index] = new(radius * MathF.Cos(angle), radius * MathF.Sin(angle));
        }

        return outline;
    }

    internal static float SignedArea(ReadOnlySpan<Vector2> outline)
    {
        var area = 0f;
        for (var index = 0; index < outline.Length; index++)
        {
            var current = outline[index];
            var next = outline[(index + 1) % outline.Length];
            area += current.X * next.Y - next.X * current.Y;
        }

        return area / 2;
    }

    internal static bool IsStrictlyConvexCounterClockwise(ReadOnlySpan<Vector2> polygon)
    {
        for (var index = 0; index < polygon.Length; index++)
        {
            var previous = polygon[(index + polygon.Length - 1) % polygon.Length];
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Length];
            var edge1 = current - previous;
            var edge2 = next - current;
            if (edge1.X * edge2.Y - edge1.Y * edge2.X <= 1e-6f * edge1.Length() * edge2.Length())
            {
                return false;
            }
        }

        return true;
    }
}
