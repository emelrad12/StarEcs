using System.Numerics;

namespace StarEcs.Physics.Legacy;

public enum ShapeKind
{
    Circle,
    Polygon,
}

/// <summary>
/// Immutable collision shape shared by every collider that references it. Polygon outlines may be concave; creation splits them into convex parts.
/// </summary>
public sealed class Shape2D
{
    public const int MaxOutlineVertices = 256;

    private Shape2D(ShapeKind kind, Aabb localBounds, ConvexPolygon[] parts, Vector2 center, float radius)
    {
        Kind = kind;
        LocalBounds = localBounds;
        Parts = parts;
        Center = center;
        Radius = radius;
    }

    public ShapeKind Kind { get; }

    public Aabb LocalBounds { get; }

    /// <summary>Convex parts of a polygon; empty for a circle.</summary>
    internal ConvexPolygon[] Parts { get; }

    /// <summary>Number of independently collided parts: one for a circle, one per convex part for a polygon.</summary>
    internal int PartCount => Kind == ShapeKind.Circle ? 1 : Parts.Length;

    /// <summary>Half the smaller side of the local bounds; a body moving further than this in one step is treated as fast.</summary>
    internal float MinExtent => MathF.Min(LocalBounds.Max.X - LocalBounds.Min.X, LocalBounds.Max.Y - LocalBounds.Min.Y) / 2;

    internal DistanceProxy GetProxy(int part) => Kind == ShapeKind.Circle ? DistanceProxy.FromCircle(Center, Radius) : DistanceProxy.FromPolygon(Parts[part]);

    /// <summary>Distance from <paramref name="pivot"/> to the farthest point of a part, which bounds the part under any rotation about the pivot.</summary>
    internal float GetPartReach(int part, Vector2 pivot)
    {
        if (Kind == ShapeKind.Circle)
        {
            return Vector2.Distance(Center, pivot) + Radius;
        }

        var reach = 0f;
        foreach (var vertex in Parts[part].Vertices)
        {
            reach = MathF.Max(reach, Vector2.Distance(vertex, pivot));
        }

        return reach;
    }

    internal bool RayCastPart(int part, Pose pose, Vector2 origin, Vector2 translation, out RayCastResult hit) =>
        Kind == ShapeKind.Circle
            ? RayCaster.CastCircle(Center, Radius, pose, origin, translation, out hit)
            : RayCaster.CastPolygon(Parts[part], pose, origin, translation, out hit);

    internal Aabb GetPartBounds(int part, Pose pose)
    {
        if (Kind == ShapeKind.Circle)
        {
            Vector2 center = pose.TransformPoint(Center);
            return new(center - new Vector2(Radius), center + new Vector2(Radius));
        }

        Vector2[] vertices = Parts[part].Vertices;
        Vector2 min = pose.TransformPoint(vertices[0]);
        Vector2 max = min;
        for (var index = 1; index < vertices.Length; index++)
        {
            Vector2 point = pose.TransformPoint(vertices[index]);
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        return new(min, max);
    }

    internal Vector2 Center { get; }

    internal float Radius { get; }

    public static Shape2D Circle(float radius, Vector2 center = default)
    {
        if (!float.IsFinite(radius) || radius <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "A circle radius must be finite and positive.");
        }

        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y))
        {
            throw new ArgumentOutOfRangeException(nameof(center), center, "A circle center must be finite.");
        }

        return new(ShapeKind.Circle, new(center - new Vector2(radius), center + new Vector2(radius)), [], center, radius);
    }

    public static Shape2D Polygon(ReadOnlySpan<Vector2> outline)
    {
        if (outline.Length is < 3 or > MaxOutlineVertices)
        {
            throw new ArgumentException($"A polygon outline needs 3 to {MaxOutlineVertices} vertices.", nameof(outline));
        }

        Vector2[] vertices = outline.ToArray();
        foreach (var vertex in vertices)
        {
            if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y))
            {
                throw new ArgumentException("Polygon outline vertices must be finite.", nameof(outline));
            }
        }

        Aabb bounds = PolygonMath.Bounds(vertices);
        var tolerance = PolygonMath.Tolerance(bounds);
        for (var first = 0; first < vertices.Length; first++)
        {
            for (var second = first + 1; second < vertices.Length; second++)
            {
                if (Vector2.Distance(vertices[first], vertices[second]) <= tolerance)
                {
                    throw new ArgumentException("Polygon outline vertices must be distinct.", nameof(outline));
                }
            }
        }

        var area = PolygonMath.SignedArea(vertices);
        if (MathF.Abs(area) <= tolerance * MathF.Max(bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y))
        {
            throw new ArgumentException("A polygon outline must enclose an area.", nameof(outline));
        }

        if (area < 0)
        {
            Array.Reverse(vertices);
        }

        if (!SimplePolygonCheck.IsSimple(vertices))
        {
            throw new ArgumentException("A polygon outline must not intersect itself.", nameof(outline));
        }

        return new(ShapeKind.Polygon, bounds, ConvexDecomposition.Decompose(vertices), default, 0);
    }
}
