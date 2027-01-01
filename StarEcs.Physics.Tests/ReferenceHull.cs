using System.Numerics;
using static StarEcs.Physics.Tests.DoubleGeometry;

namespace StarEcs.Physics.Tests;

/// <summary>
/// A convex hull in doubles that shares no code with the library: every plane through three of the points that has all the others on one side. It is far too slow
/// for anything but a reference.
/// </summary>
internal sealed class ReferenceHull
{
    private readonly List<(Vector3D Normal, double Offset)> _planes = [];
    private readonly List<(Vector3D A, Vector3D B, Vector3D C)> _triangles = [];

    public ReferenceHull(IReadOnlyList<Vector3D> points)
    {
        double size = points.Max(point => Math.Sqrt(Dot(Minus(point, points[0]), Minus(point, points[0]))));
        double slack = 1e-9 * size;
        for (int first = 0; first < points.Count; first++)
        for (int second = first + 1; second < points.Count; second++)
        for (int third = second + 1; third < points.Count; third++)
        {
            Vector3D normal = Cross(Minus(points[second], points[first]), Minus(points[third], points[first]));
            double length = Math.Sqrt(Dot(normal, normal));
            if (length <= 1e-9 * size * size) continue;
            normal = Scaled(normal, 1 / length);
            double offset = Dot(normal, points[first]);
            bool below = true, above = true;
            foreach (Vector3D point in points)
            {
                double height = Dot(normal, point) - offset;
                below &= height <= slack;
                above &= height >= -slack;
                if (!below && !above) break;
            }

            if (!below && !above) continue;
            _planes.Add(below ? (normal, offset) : (Scaled(normal, -1), -offset));
            _triangles.Add((points[first], points[second], points[third]));
        }
    }

    /// <summary>
    /// The solid whose distance from the origin is the distance between two hulls, negative where they overlap: every point of <paramref name="b"/> less every
    /// point of <paramref name="a"/>.
    /// </summary>
    public static ReferenceHull Between(IReadOnlyList<Vector3D> a, IReadOnlyList<Vector3D> b) => new([.. b.SelectMany(_ => a, Minus)]);

    /// <summary>The distance from <paramref name="point"/> to the surface: negative inside, by the depth below the nearest plane.</summary>
    public double Distance(Vector3D point)
    {
        double highest = _planes.Max(plane => Dot(plane.Normal, point) - plane.Offset);
        return highest <= 0 ? highest : Math.Sqrt(_triangles.Min(triangle => SquaredDistance(point, triangle.A, triangle.B, triangle.C)));
    }

    private static double SquaredDistance(Vector3D point, Vector3D a, Vector3D b, Vector3D c)
    {
        Vector3D normal = Cross(Minus(b, a), Minus(c, a));
        bool over = Dot(Cross(Minus(b, a), Minus(point, a)), normal) >= 0 && Dot(Cross(Minus(c, b), Minus(point, b)), normal) >= 0
            && Dot(Cross(Minus(a, c), Minus(point, c)), normal) >= 0;
        if (over) return Math.Pow(Dot(Minus(point, a), normal), 2) / Dot(normal, normal);
        return Math.Min(SquaredDistance(point, a, b), Math.Min(SquaredDistance(point, b, c), SquaredDistance(point, c, a)));
    }

    private static double SquaredDistance(Vector3D point, Vector3D from, Vector3D to)
    {
        Vector3D along = Minus(to, from);
        Vector3D gap = Minus(point, At(from, along, Math.Clamp(Dot(Minus(point, from), along) / Dot(along, along), 0, 1)));
        return Dot(gap, gap);
    }

    private static Vector3D Scaled(Vector3D vector, double by) => new(vector.X * by, vector.Y * by, vector.Z * by);
}
