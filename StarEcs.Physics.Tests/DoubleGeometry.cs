using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics.Tests;

/// <summary>
/// A reference for ray tests, in doubles and sharing no code with the casts: where a ray first comes within its radius of a body's shape, found by searching
/// the convex distance along the ray. A body stands where the most recent step left it.
/// </summary>
internal static class DoubleGeometry
{
    /// <summary>How near a search along a ray comes to the place it looks for, in metres. Far along a long ray, where doubles are coarser, it goes on until they are the limit.</summary>
    private const double Near = 1e-9;

    /// <summary>
    /// Where a ray from <paramref name="origin"/> along <paramref name="direction"/> first touches the body, in multiples of the direction, with the touching rule
    /// of the casts: it touches when it comes within <paramref name="band"/> of a primitive's surface, and one that starts within the band hits at zero only
    /// when it moves inward. With a <paramref name="level"/>, where it first comes that near the surface instead of the band, as zero for the surface itself.
    /// </summary>
    public static double? Enter(PhysicsSpace space, in BodyEntry body, Vector3D origin, Vector3D direction, double length, double radius, double band, double? level = null)
    {
        double? best = null;
        for (int piece = 0; piece < space.Table.Shapes[body.Shape].Count; piece++)
            if (EnterPiece(space, body, piece, origin, direction, length, radius, band, level) is { } at && (best is null || at < best)) best = at;
        return best;
    }

    /// <summary>As <see cref="Enter"/>, for one primitive of the body's shape.</summary>
    public static double? EnterPiece(PhysicsSpace space, in BodyEntry body, int piece, Vector3D origin, Vector3D direction, double length, double radius, double band, double? level = null)
    {
        PrimitiveData primitive = space.Table.PrimitivesOf(space.Table.Shapes[body.Shape])[piece];
        Solid solid = Placed(body, primitive);
        // Nothing comes nearer to a piece than to the sphere round it, and most pieces are left out by that alone.
        Vector3D gap = Minus(solid.Centre, At(origin, direction, Math.Clamp(Along(solid.Centre, origin, direction), 0, length)));
        double outside = Math.Sqrt(Dot(gap, gap)) - primitive.BoundRadius * 1.000001 - radius;
        return outside > Math.Max(level ?? band, band) + 1e-3 ? null : EnterPrimitive(solid, origin, direction, length, radius, band, level ?? band);
    }

    /// <summary>Whether a ray gets deeper than <paramref name="depth"/> into a primitive of the body's shape.</summary>
    public static bool GoesDeeper(PhysicsSpace space, in BodyEntry body, int piece, Vector3D origin, Vector3D direction, double length, double depth)
    {
        Solid solid = Placed(body, space.Table.PrimitivesOf(space.Table.Shapes[body.Shape])[piece]);
        return solid.Distance(At(origin, direction, Nearest(solid, origin, direction, length))) < -depth;
    }

    /// <summary>The signed distance from <paramref name="point"/> to the body's shape: negative inside.</summary>
    public static double Distance(PhysicsSpace space, in BodyEntry body, Vector3D point)
    {
        double nearest = double.PositiveInfinity;
        ShapeTable table = space.Table;
        foreach (PrimitiveData primitive in table.PrimitivesOf(table.Shapes[body.Shape])) nearest = Math.Min(nearest, Placed(body, primitive).Distance(point));
        return nearest;
    }

    /// <summary>The signed distance from the point <paramref name="along"/> metres along the ray to the nearest primitive, less the ray's radius.</summary>
    public static double DistanceAlong(PhysicsSpace space, in BodyEntry body, Vector3D origin, Vector3D direction, double along, double radius) =>
        Distance(space, body, At(origin, direction, along)) - radius;

    public static Vector3D At(Vector3D origin, Vector3D direction, double along) => new(origin.X + direction.X * along, origin.Y + direction.Y * along, origin.Z + direction.Z * along);

    public static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vector3D Minus(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vector3D Of(Vector3 vector) => new(vector.X, vector.Y, vector.Z);

    /// <summary>
    /// How far along the ray from <paramref name="origin"/> the point nearest <paramref name="point"/> is, in multiples of <paramref name="direction"/>. A float
    /// unit vector is a few parts in 1e8 off unit length, which over billions of metres is hundreds of metres, so the ray's own units are the ones to use.
    /// </summary>
    public static double Along(Vector3D point, Vector3D origin, Vector3D direction) => Dot(Minus(point, origin), direction) / Dot(direction, direction);

    /// <summary>The distance from <paramref name="point"/> to the line through <paramref name="origin"/> along <paramref name="direction"/>.</summary>
    public static double FromLine(Vector3D point, Vector3D origin, Vector3D direction)
    {
        Vector3D across = Minus(point, At(origin, direction, Along(point, origin, direction)));
        return Math.Sqrt(Dot(across, across));
    }

    private static double? EnterPrimitive(Solid solid, Vector3D origin, Vector3D direction, double length, double radius, double band, double level)
    {
        double Along(double t) => solid.Distance(At(origin, direction, t)) - radius;

        double start = Along(0);
        if (start < -band) return 0;
        if (start <= band) return Along(Math.Min(length, 1e-4)) < start ? 0 : null;

        // Find its least distance, then where it first falls to the level.
        double least = Nearest(solid, origin, direction, length);
        if (Along(least) > level) return null;
        (double low, double high) = (0.0, least);
        for (int step = 0; step < 300 && high - low > Near; step++)
        {
            double middle = (low + high) / 2;
            if (Along(middle) > level) low = middle;
            else high = middle;
        }

        return (low + high) / 2;
    }

    /// <summary>How far along a line it is nearest to a solid, or deepest in it. The distance to a convex shape is convex along a line.</summary>
    private static double Nearest(Solid solid, Vector3D origin, Vector3D direction, double length)
    {
        (double low, double high) = (0.0, length);
        for (int step = 0; step < 300 && high - low > Near; step++)
        {
            double left = low + (high - low) / 3, right = high - (high - low) / 3;
            if (solid.Distance(At(origin, direction, left)) <= solid.Distance(At(origin, direction, right))) high = right;
            else low = left;
        }

        return (low + high) / 2;
    }

    private static Solid Placed(in BodyEntry body, in PrimitiveData primitive)
    {
        Quaternion rotation = body.EndRotation;
        Vector3D Turn(Vector3 vector) => Rotate(rotation, Of(vector));
        Vector3D centre = Turn(primitive.Centre);
        var position = new Vector3D(body.StartX + body.Path.X + centre.X, body.StartY + body.Path.Y + centre.Y, body.StartZ + body.Path.Z + centre.Z);
        return new Solid(primitive.Kind, position, Turn(primitive.AxisX), Turn(primitive.AxisY), Turn(primitive.AxisZ), primitive.Radius, primitive.HalfLength, Of(primitive.HalfExtents),
            primitive.Kind == PrimitiveKind.Hull ? Hulls.GetValue(primitive.Hull!, Reference) : null);
    }

    /// <summary>The reference solid of each registered hull, around the hull's centre.</summary>
    private static readonly ConditionalWeakTable<HullData, ReferenceHull> Hulls = [];

    private static ReferenceHull Reference(HullData hull) => new([.. Enumerable.Range(0, hull.CornerCount).Select(corner => Of(hull.Corner(corner)))]);

    private static Vector3D Rotate(Quaternion rotation, Vector3D vector)
    {
        var axis = new Vector3D(rotation.X, rotation.Y, rotation.Z);
        double w = rotation.W;
        Vector3D twice = Cross(axis, vector);
        twice = new Vector3D(twice.X * 2, twice.Y * 2, twice.Z * 2);
        Vector3D inner = Cross(axis, twice);
        return new Vector3D(vector.X + w * twice.X + inner.X, vector.Y + w * twice.Y + inner.Y, vector.Z + w * twice.Z + inner.Z);
    }

    public static Vector3D Cross(Vector3D a, Vector3D b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private readonly record struct Solid(PrimitiveKind Kind, Vector3D Centre, Vector3D AxisX, Vector3D AxisY, Vector3D AxisZ, double Radius, double HalfLength, Vector3D HalfExtents,
        ReferenceHull? Hull)
    {
        public double Distance(Vector3D point)
        {
            Vector3D offset = Minus(point, Centre);
            double x = Dot(offset, AxisX), y = Dot(offset, AxisY), z = Dot(offset, AxisZ);
            switch (Kind)
            {
                case PrimitiveKind.Sphere:
                    return Math.Sqrt(x * x + y * y + z * z) - Radius;
                case PrimitiveKind.Capsule:
                    double along = y - Math.Clamp(y, -HalfLength, HalfLength);
                    return Math.Sqrt(x * x + along * along + z * z) - Radius;
                case PrimitiveKind.Hull:
                    return Hull!.Distance(new Vector3D(x, y, z));
                default:
                    double qx = Math.Abs(x) - HalfExtents.X, qy = Math.Abs(y) - HalfExtents.Y, qz = Math.Abs(z) - HalfExtents.Z;
                    double outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2) + Math.Pow(Math.Max(qz, 0), 2));
                    return outside + Math.Min(Math.Max(qx, Math.Max(qy, qz)), 0);
            }
        }
    }
}
