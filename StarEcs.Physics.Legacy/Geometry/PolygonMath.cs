using System.Numerics;

namespace StarEcs.Physics.Legacy;

internal static class PolygonMath
{
    internal static float Cross(Vector2 first, Vector2 second) => first.X * second.Y - first.Y * second.X;

    internal static float SignedArea(ReadOnlySpan<Vector2> outline)
    {
        var doubleArea = 0f;
        for (var index = 0; index < outline.Length; index++)
        {
            doubleArea += Cross(outline[index], outline[(index + 1) % outline.Length]);
        }

        return doubleArea / 2;
    }

    internal static Aabb Bounds(ReadOnlySpan<Vector2> points)
    {
        Vector2 min = points[0];
        Vector2 max = points[0];
        foreach (var point in points[1..])
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        return new(min, max);
    }

    /// <summary>Distance below which outline geometry is treated as coincident or collinear, relative to the outline's size.</summary>
    internal static float Tolerance(Aabb bounds)
    {
        var size = bounds.Max - bounds.Min;
        return 1e-5f * MathF.Max(size.X, size.Y);
    }

    /// <summary>Signed distance of <paramref name="point"/> to the left of the line from <paramref name="start"/> to <paramref name="end"/>.</summary>
    internal static float DistanceLeftOfLine(Vector2 start, Vector2 end, Vector2 point) => Cross(end - start, point - start) / Vector2.Distance(start, end);
}
