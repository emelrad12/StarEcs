using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>A strictly convex, counter-clockwise polygon of at most <see cref="MaxVertices"/> vertices in shape-local space.</summary>
internal sealed class ConvexPolygon
{
    internal const int MaxVertices = 8;

    internal ConvexPolygon(Vector2[] vertices)
    {
        Vertices = vertices;
        Normals = new Vector2[vertices.Length];
        var area = 0f;
        var weightedCenter = Vector2.Zero;
        for (var index = 0; index < vertices.Length; index++)
        {
            var current = vertices[index];
            var next = vertices[(index + 1) % vertices.Length];
            var edge = next - current;
            Normals[index] = Vector2.Normalize(new(edge.Y, -edge.X));

            // Triangle fan from the origin; the signed areas cancel outside the polygon.
            var triangleArea = PolygonMath.Cross(current, next) / 2;
            area += triangleArea;
            weightedCenter += triangleArea * (current + next) / 3;
        }

        Centroid = weightedCenter / area;
    }

    internal Vector2[] Vertices { get; }

    internal Vector2[] Normals { get; }

    internal Vector2 Centroid { get; }
}
