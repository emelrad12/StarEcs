using System.Numerics;

namespace StarEcs.Physics;

/// <summary>
/// The search of a ray without a radius through the body index, for a ray of <see cref="PhysicsSpace"/>. It keeps the first hit, as <see cref="HitOrder"/>
/// orders them, and meets each body where it now stands. Only the ray's mask and group decide which bodies it sees.
/// </summary>
/// <param name="start">Where the ray starts, in world metres.</param>
/// <param name="path">From there to its end.</param>
/// <param name="direction">The unit direction of <paramref name="path"/>.</param>
/// <param name="length">The length of <paramref name="path"/>, in metres.</param>
internal struct PointCast(PhysicsSpace space, Double3 start, Double3 path, Vector3 direction, float length, uint mask, uint group) : IRayVisitor
{
    public bool Found;
    public int Entry;

    /// <summary>When the hit is, as a fraction of the path.</summary>
    public double Time;

    /// <summary>The unit direction from the ray into the surface, and the contact point from where the ray is at the hit, both in the world's axes.</summary>
    public Vector3 Normal, Point;

    private float _depth;

    public double Visit(int item, double latest)
    {
        ref readonly BodyEntry body = ref space.Bodies[item];
        if (!CollisionFilter.Sees(mask, group, body.Filter.Layers, body.Filter.Group)) return latest;
        ShapeTable table = space.Table;
        ref readonly ShapeData shape = ref table.Shapes[body.Shape];
        Double3 relative = start - (new Double3(body.StartX, body.StartY, body.StartZ) + body.Path);
        if (!Reach.Clip(relative, path, Reach.Of(shape.BoundRadius, 0), out double from, out double to) || from > latest) return latest;

        // Only the part within the body's reach is tested, in floats from where it begins, so the precision is that of the body's own size.
        Quaternion back = Quaternion.Conjugate(body.EndRotation);
        float stretch = (float)((to - from) * length);
        var hull = new HullCast(Vector3.Transform((relative + path * from).ToVector3(), back), Vector3.Transform(direction, back), stretch);
        if (!hull.Find(table.PrimitivesOf(shape), table.Hulls[body.Shape], shape.BoundRadius, Reach.Latest(from, to, latest) * stretch)) return latest;

        double time = stretch > 0 ? from + hull.Along / (double)stretch * (to - from) : from;
        if (time > latest || (Found && !HitOrder.IsBetter(time, hull.Depth, item, Time, _depth, Entry)) || body.IsGone) return latest;
        (Found, Entry, Time, _depth) = (true, item, time, hull.Depth);
        (Normal, Point) = (Vector3.Transform(hull.Normal, body.EndRotation), Vector3.Transform(hull.Point, body.EndRotation));
        return time;
    }
}
