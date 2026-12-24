using System.Numerics;

namespace StarEcs.Physics.Tests;

/// <summary>Points of convex solids, and shapes made of several.</summary>
internal static class TestHulls
{
    /// <summary>The eight corners of a box around the origin.</summary>
    internal static Vector3[] BoxCorners(Vector3 half) =>
    [
        .. from x in new[] { -1, 1 } from y in new[] { -1, 1 } from z in new[] { -1, 1 } select new Vector3(x, y, z) * half,
    ];

    /// <summary>The corners of a box as <see cref="Primitive.Box"/> places it.</summary>
    internal static Vector3[] BoxCorners(Vector3 centre, Quaternion rotation, Vector3 half) => [.. BoxCorners(half).Select(corner => centre + Vector3.Transform(corner, rotation))];

    /// <summary>A hull with the corners of a box.</summary>
    internal static Primitive BoxHull(Vector3 centre, Vector3 half) => Primitive.Hull(BoxCorners(centre, Quaternion.Identity, half));

    /// <summary>A deck 200 m wide along X and 80 m long along Z, whose top rises from Y = 0 at its sides to <paramref name="crown"/> along its middle line.</summary>
    internal static Vector3[] CrownedDeck(float crown) =>
    [
        .. from z in new[] { -40, 40 }
           from corner in new[] { new Vector2(-100, 0), new(0, crown), new(100, 0), new(-100, -2), new(100, -2) }
           select new Vector3(corner.X, corner.Y, z),
    ];

    /// <summary>A prism along Y with a regular face of <paramref name="sides"/> corners at each end.</summary>
    internal static Vector3[] Prism(int sides, float radius, float halfLength) =>
    [
        .. from end in new[] { -1, 1 }
           from side in Enumerable.Range(0, sides)
           let angle = 2 * MathF.PI * side / sides
           select new Vector3(radius * MathF.Cos(angle), end * halfLength, radius * MathF.Sin(angle)),
    ];

    /// <summary>Points spread over an ellipsoid, or inside it, so some of them are not corners.</summary>
    internal static Vector3[] Cloud(Random random, int count, Vector3 size, bool onSurface)
    {
        var points = new Vector3[count];
        for (int index = 0; index < count; index++)
        {
            Vector3 direction = Direction(random);
            points[index] = direction * size * (onSurface ? 1 : (float)Math.Cbrt(random.NextDouble()));
        }

        return points;
    }

    /// <summary>A tube along Z with open ends: a ring of <paramref name="walls"/> hulls around it, in <paramref name="lengths"/> pieces along it.</summary>
    internal static Primitive[] Tube(int walls, int lengths, float inner, float outer, float halfLength)
    {
        var pieces = new List<Primitive>();
        for (int length = 0; length < lengths; length++)
        for (int wall = 0; wall < walls; wall++)
        {
            float from = halfLength * (2f * length / lengths - 1), to = halfLength * (2f * (length + 1) / lengths - 1);
            var points = new List<Vector3>();
            foreach (int side in new[] { wall, wall + 1 })
            foreach (float radius in new[] { inner, outer })
            foreach (float z in new[] { from, to })
            {
                float angle = 2 * MathF.PI * side / walls;
                points.Add(new Vector3(radius * MathF.Cos(angle), radius * MathF.Sin(angle), z));
            }

            pieces.Add(Primitive.Hull(points.ToArray()));
        }

        return [.. pieces];
    }

    internal static Vector3 Direction(Random random)
    {
        while (true)
        {
            var point = new Vector3((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1);
            float length = point.Length();
            if (length is > 0.1f and <= 1) return point / length;
        }
    }

    internal static Quaternion Turn(Random random) => Quaternion.CreateFromAxisAngle(Direction(random), (float)random.NextDouble() * 6);

    /// <summary>Points of a placed solid in doubles, for a reference.</summary>
    internal static Vector3D[] InDoubles(IEnumerable<Vector3> points) => [.. points.Select(DoubleGeometry.Of)];

    /// <summary>Where a placed hull or box has its corners, in doubles.</summary>
    internal static Vector3D[] CornersOf(in WorldPrimitive placed)
    {
        var corners = new Vector3D[placed.Hull!.CornerCount];
        for (int index = 0; index < corners.Length; index++) corners[index] = DoubleGeometry.Of(placed.Centre + placed.FromLocal(placed.Hull.Corner(index)));
        return corners;
    }
}
