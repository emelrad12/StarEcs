using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// Splits a simple counter-clockwise outline into convex parts of at most <see cref="ConvexPolygon.MaxVertices"/> vertices: ear-clipping triangulation,
/// then Hertel–Mehlhorn merging across every diagonal whose removal keeps both neighbors convex. Quadratic in the outline's vertex count, which
/// shape creation accepts because outlines are capped and shapes are created only at load time.
/// </summary>
internal static class ConvexDecomposition
{
    internal static ConvexPolygon[] Decompose(ReadOnlySpan<Vector2> counterClockwiseOutline)
    {
        var tolerance = PolygonMath.Tolerance(PolygonMath.Bounds(counterClockwiseOutline));
        Vector2[] outline = RemoveCollinear(counterClockwiseOutline.ToArray(), tolerance);
        if (outline.Length <= ConvexPolygon.MaxVertices && IsConvex(outline, tolerance))
        {
            return [new(outline)];
        }

        List<List<int>> triangles = Triangulate(outline);
        List<List<int>> parts = Merge(outline, triangles, tolerance);
        var result = new ConvexPolygon[parts.Count];
        for (var index = 0; index < parts.Count; index++)
        {
            result[index] = new(RemoveCollinear(parts[index].Select(vertex => outline[vertex]).ToArray(), tolerance));
        }

        return result;
    }

    private static Vector2[] RemoveCollinear(Vector2[] polygon, float tolerance)
    {
        List<Vector2> vertices = [.. polygon];
        var removed = true;
        while (removed && vertices.Count > 3)
        {
            removed = false;
            for (var index = 0; index < vertices.Count && vertices.Count > 3; index++)
            {
                Vector2 previous = vertices[(index + vertices.Count - 1) % vertices.Count];
                Vector2 next = vertices[(index + 1) % vertices.Count];
                if (MathF.Abs(PolygonMath.DistanceLeftOfLine(previous, next, vertices[index])) <= tolerance)
                {
                    vertices.RemoveAt(index--);
                    removed = true;
                }
            }
        }

        return [.. vertices];
    }

    private static bool IsConvex(ReadOnlySpan<Vector2> polygon, float tolerance)
    {
        for (var index = 0; index < polygon.Length; index++)
        {
            Vector2 previous = polygon[(index + polygon.Length - 1) % polygon.Length];
            Vector2 next = polygon[(index + 1) % polygon.Length];
            if (PolygonMath.DistanceLeftOfLine(previous, next, polygon[index]) > -tolerance)
            {
                return false;
            }
        }

        return true;
    }

    private static List<List<int>> Triangulate(Vector2[] outline)
    {
        var count = outline.Length;
        var previous = new int[count];
        var next = new int[count];
        for (var index = 0; index < count; index++)
        {
            previous[index] = (index + count - 1) % count;
            next[index] = (index + 1) % count;
        }

        var isEar = new bool[count];
        for (var index = 0; index < count; index++)
        {
            isEar[index] = IsEar(outline, previous, next, index);
        }

        List<List<int>> triangles = new(count - 2);
        var remaining = count;
        var current = 0;
        var stepsWithoutEar = 0;
        while (remaining > 3)
        {
            if (!isEar[current])
            {
                current = next[current];
                if (++stepsWithoutEar > remaining)
                {
                    throw new ArgumentException("The polygon outline could not be triangulated.");
                }

                continue;
            }

            int before = previous[current];
            int after = next[current];
            triangles.Add([before, current, after]);
            next[before] = after;
            previous[after] = before;
            remaining--;
            isEar[before] = IsEar(outline, previous, next, before);
            isEar[after] = IsEar(outline, previous, next, after);
            current = after;
            stepsWithoutEar = 0;
        }

        triangles.Add([previous[current], current, next[current]]);
        return triangles;
    }

    // An ear is a convex vertex whose triangle with its neighbors contains no other remaining vertex, not even on its boundary.
    private static bool IsEar(Vector2[] outline, int[] previous, int[] next, int vertex)
    {
        Vector2 a = outline[previous[vertex]];
        Vector2 b = outline[vertex];
        Vector2 c = outline[next[vertex]];
        if (PolygonMath.Cross(b - a, c - b) <= 0)
        {
            return false;
        }

        for (var other = next[next[vertex]]; other != previous[vertex]; other = next[other])
        {
            Vector2 point = outline[other];
            if (PolygonMath.Cross(b - a, point - a) >= 0 && PolygonMath.Cross(c - b, point - b) >= 0 && PolygonMath.Cross(a - c, point - c) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    private static List<List<int>> Merge(Vector2[] outline, List<List<int>> triangles, float tolerance)
    {
        var polygons = triangles;
        var owner = new int[triangles.Count];
        Dictionary<(int, int), List<int>> trianglesByEdge = [];
        for (var triangle = 0; triangle < triangles.Count; triangle++)
        {
            owner[triangle] = triangle;
            for (var corner = 0; corner < 3; corner++)
            {
                var edge = EdgeKey(triangles[triangle][corner], triangles[triangle][(corner + 1) % 3]);
                if (!trianglesByEdge.TryGetValue(edge, out var sharing))
                {
                    trianglesByEdge[edge] = sharing = [];
                }

                sharing.Add(triangle);
            }
        }

        foreach (var (edge, sharing) in trianglesByEdge)
        {
            if (sharing.Count != 2)
            {
                continue;
            }

            // Triangles of a simple polygon form a tree across diagonals, so each diagonal still separates two distinct parts.
            int first = Find(owner, sharing[0]);
            int second = Find(owner, sharing[1]);
            if (TryMerge(outline, polygons[first], polygons[second], edge, tolerance) is { } merged)
            {
                owner[second] = first;
                polygons[first] = merged;
                polygons[second] = [];
            }
        }

        return polygons.Where(polygon => polygon.Count != 0).ToList();
    }

    private static List<int>? TryMerge(Vector2[] outline, List<int> first, List<int> second, (int, int) edge, float tolerance)
    {
        if (first.Count + second.Count - 2 > ConvexPolygon.MaxVertices)
        {
            return null;
        }

        // The shared edge runs start -> end in the first polygon and end -> start in the second.
        var startInFirst = first.IndexOf(edge.Item1);
        var (start, end) = first[(startInFirst + 1) % first.Count] == edge.Item2 ? edge : (edge.Item2, edge.Item1);
        startInFirst = first.IndexOf(start);
        var startInSecond = second.IndexOf(start);

        List<int> merged = new(first.Count + second.Count - 2);
        for (var offset = 1; offset <= first.Count; offset++)
        {
            merged.Add(first[(startInFirst + offset) % first.Count]);
        }

        for (var offset = 1; offset < second.Count - 1; offset++)
        {
            merged.Add(second[(startInSecond + offset) % second.Count]);
        }

        return IsConvexAt(outline, merged, merged.IndexOf(start), tolerance) && IsConvexAt(outline, merged, merged.IndexOf(end), tolerance) ? merged : null;
    }

    private static bool IsConvexAt(Vector2[] outline, List<int> polygon, int index, float tolerance)
    {
        Vector2 previous = outline[polygon[(index + polygon.Count - 1) % polygon.Count]];
        Vector2 next = outline[polygon[(index + 1) % polygon.Count]];
        return PolygonMath.DistanceLeftOfLine(previous, next, outline[polygon[index]]) <= tolerance;
    }

    private static (int, int) EdgeKey(int first, int second) => first < second ? (first, second) : (second, first);

    private static int Find(int[] owner, int triangle)
    {
        while (owner[triangle] != triangle)
        {
            owner[triangle] = owner[owner[triangle]];
            triangle = owner[triangle];
        }

        return triangle;
    }
}
