using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>One point of a <see cref="Manifold"/>: halfway between the two surfaces, with the gap between them there, negative where they overlap.</summary>
internal struct ManifoldPoint
{
    public Vector3 Position;
    public float Gap;
}

/// <summary>Room for the points of one manifold.</summary>
[InlineArray(Manifold.MaxPoints)]
internal struct ManifoldPoints
{
    private ManifoldPoint _first;
}

/// <summary>
/// Where two primitives touch or nearly touch: one direction and up to four points. A flat face needs its corners, not one point in its middle: only
/// several points keep a box that lies on another from tipping over.
/// </summary>
internal struct Manifold
{
    internal const int MaxPoints = 4;

    /// <summary>
    /// Room for a box's face clipped to another: its own four corners and one more for each side of the other, and as many again, because corners that lie on
    /// a side may be rounded to either side of it.
    /// </summary>
    private const int MaxCorners = 16;

    /// <summary>As above, for the face of a convex hull clipped to another's.</summary>
    private const int MaxHullCorners = 2 * HullData.MaxPoints;

    /// <summary>How square to each other, as a cosine, the direction at a capsule's end must be to that at its nearest point for the end to touch the same surface.</summary>
    private const float SameSurface = 0.99f;

    /// <summary>How near to an end of a capsule, as a share of the smaller primitive's size, its nearest point is that end again.</summary>
    private const float SamePoint = 0.05f;

    /// <summary>The unit direction from the first primitive toward the second.</summary>
    public Vector3 Normal;

    public ManifoldPoints Points;
    public int Count;

    /// <summary>
    /// The points at which <paramref name="a"/> and <paramref name="b"/>, as they stand, are no farther apart than <paramref name="reach"/>. False when there
    /// is none.
    /// </summary>
    internal static bool Find(in WorldPrimitive a, in WorldPrimitive b, float reach, out Manifold manifold)
    {
        if (a.Kind != PrimitiveKind.Box || b.Kind != PrimitiveKind.Box) return Find(a, b, PrimitiveMath.Measure(a, b), reach, out manifold);
        manifold = default;
        FindBoxes(a, b, reach, ref manifold);
        return manifold.Count > 0;
    }

    /// <summary>
    /// Whether two primitives are within <paramref name="reach"/> of each other as they stand, or meet as <paramref name="b"/> goes on by
    /// <paramref name="motion"/> while <paramref name="a"/> rests, and where they then touch. <paramref name="hit"/> has no contact point, because the manifold
    /// has better ones. <paramref name="tolerance"/> is how far apart they may be there and still count as touching.
    /// </summary>
    internal static bool Meet(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float reach, out Manifold manifold, out SweepHit hit, out float tolerance)
    {
        bool areBoxes = a.Kind == PrimitiveKind.Box && b.Kind == PrimitiveKind.Box;
        tolerance = PrimitiveMath.Tolerance(a, b);
        Separation separation = default;
        bool hits = areBoxes ? PrimitiveMath.Sweep(a, b, motion, 1, reach, out hit, out bool near)
            : PrimitiveMath.Approaches(a, b, motion, 1, MathF.Max(reach, tolerance), tolerance, out hit, out separation, out near);
        if (!hits && !near)
        {
            manifold = default;
            return false;
        }

        WorldPrimitive then = b;
        then.Centre += motion * hit.Time;
        tolerance = PrimitiveMath.Tolerance(a, then);
        reach = MathF.Max(reach, tolerance);
        // The sweep of two boxes finds when they meet and not how they stand then. Any other has measured that as its last step.
        return areBoxes ? Find(a, then, reach, out manifold) : Find(a, then, separation, reach, out manifold);
    }

    /// <summary>The points at which a pair that is not two boxes touches, when its separation is known already.</summary>
    private static bool Find(in WorldPrimitive a, in WorldPrimitive b, in Separation nearest, float reach, out Manifold manifold)
    {
        manifold = default;
        if (nearest.Distance > reach) return false;
        manifold.Normal = nearest.Normal;
        if (a.Hull is not null && b.Hull is not null) FindSolids(a, b, nearest, reach, ref manifold);
        else FindRound(a, b, nearest, reach, ref manifold);
        return manifold.Count > 0;
    }

    private void Add(Vector3 position, float gap) => Points[Count++] = new ManifoldPoint { Position = position, Gap = gap };

    /// <summary>
    /// A pair with a sphere or a capsule in it touches at its nearest points. A capsule that lies along the other's surface touches at both its ends instead,
    /// so it does not rock.
    /// </summary>
    private static void FindRound(in WorldPrimitive a, in WorldPrimitive b, in Separation nearest, float reach, ref Manifold manifold)
    {
        if (a.Kind == PrimitiveKind.Capsule) AddEnds(a, b, reach, flipped: false, ref manifold);
        else if (b.Kind == PrimitiveKind.Capsule) AddEnds(b, a, reach, flipped: true, ref manifold);
        Vector3 point = (nearest.PointA + nearest.PointB) * 0.5f;
        float apart = SamePoint * MathF.Min(a.BoundRadius, b.BoundRadius);
        if (manifold.Count == 0 || (manifold.Count == 1 && Vector3.DistanceSquared(point, manifold.Points[0].Position) > apart * apart)) manifold.Add(point, nearest.Distance);
    }

    private static void AddEnds(in WorldPrimitive capsule, in WorldPrimitive other, float reach, bool flipped, ref Manifold manifold)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            Separation end = PrimitiveMath.Measure(WorldPrimitive.Ball(capsule.Centre + capsule.HalfSegment * side, capsule.Radius), other);
            Vector3 normal = flipped ? -end.Normal : end.Normal;
            if (end.Distance <= reach && Vector3.Dot(normal, manifold.Normal) >= SameSurface) manifold.Add((end.PointA + end.PointB) * 0.5f, end.Distance);
        }
    }

    /// <summary>
    /// Two boxes touch along the separating axis on which they are farthest apart, or overlap least. If that is square to a face of one, the points are the
    /// corners of the other's facing face, clipped to it; if it is square to an edge of each, the point where those edges pass each other.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FindBoxes(in WorldPrimitive a, in WorldPrimitive b, float reach, ref Manifold manifold)
    {
        Vector3 between = b.Centre - a.Centre;
        Span<Vector3> axesA = [a.AxisX, a.AxisY, a.AxisZ], axesB = [b.AxisX, b.AxisY, b.AxisZ];

        float faceGap = float.NegativeInfinity, edgeGap = float.NegativeInfinity;
        Vector3 faceNormal = default, edgeNormal = default;
        int face = 0;
        for (int index = 0; index < 6; index++)
        {
            Vector3 axis = index < 3 ? axesA[index] : axesB[index - 3];
            float offset = Vector3.Dot(between, axis);
            float gap = MathF.Abs(offset) - PrimitiveMath.ProjectedRadius(a, axis) - PrimitiveMath.ProjectedRadius(b, axis);
            if (gap > reach) return;
            // Of two faces that lie flat on each other either would do. The first is kept unless another is clearly better, so the choice does not flip.
            if (gap > faceGap + 1e-3f) (faceGap, faceNormal, face) = (gap, offset < 0 ? -axis : axis, index);
        }

        for (int index = 0; index < 9; index++)
        {
            Vector3 axis = Vector3.Cross(axesA[index / 3], axesB[index % 3]);
            float length = axis.Length();
            if (length < 1e-3f) continue;
            axis /= length;
            float offset = Vector3.Dot(between, axis);
            float gap = MathF.Abs(offset) - PrimitiveMath.ProjectedRadius(a, axis) - PrimitiveMath.ProjectedRadius(b, axis);
            if (gap > reach) return;
            if (gap > edgeGap) (edgeGap, edgeNormal) = (gap, offset < 0 ? -axis : axis);
        }

        // An edge direction gives one point where a face gives up to four, so it must be clearly better.
        if (edgeGap > faceGap + 0.05f * MathF.Abs(faceGap) + 1e-3f)
        {
            manifold.Normal = edgeNormal;
            manifold.Add(PrimitiveMath.ContactPoint(a, b, edgeNormal), edgeGap);
            return;
        }

        manifold.Normal = faceNormal;
        if (face < 3) ClipFaces(a, face, faceNormal, b, reach, ref manifold);
        else ClipFaces(b, face - 3, -faceNormal, a, reach, ref manifold);
        // Two boxes that meet at their corners may have no part of one face over the other.
        if (manifold.Count == 0) manifold.Add(PrimitiveMath.ContactPoint(a, b, faceNormal), faceGap);
    }

    /// <summary>
    /// Two convex hulls, or one and a box, touch as two boxes do. Faces so nearly level that each lies square to the direction count as one, with the corners
    /// around all of them.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining), SkipLocalsInit]
    private static void FindSolids(in WorldPrimitive a, in WorldPrimitive b, in Separation nearest, float reach, ref Manifold manifold)
    {
        // Apart, the way between their nearest points is the direction. It is square to a face wherever the nearest point lies inside of one.
        Vector3 normal = nearest.Normal;
        Span<Vector3> face = stackalloc Vector3[HullData.MaxPoints], polygon = stackalloc Vector3[2 * MaxHullCorners], next = stackalloc Vector3[2 * MaxHullCorners];
        int sides = HullMath.Feature(a, normal, face);
        bool isOnA = sides > 2;
        if (!isOnA) sides = HullMath.Feature(b, -normal, face);
        if (sides > 2)
        {
            int count = isOnA ? HullMath.FacingFace(b, -normal, polygon) : HullMath.FacingFace(a, normal, polygon);
            Vector3 outward = isOnA ? normal : -normal, middle = Vector3.Zero;
            for (int corner = 0; corner < sides; corner++) middle += face[corner] / sides;
            for (int corner = 0; corner < sides; corner++)
            {
                Vector3 side = Vector3.Cross(face[corner + 1 == sides ? 0 : corner + 1] - face[corner], outward);
                if (Vector3.Dot(side, face[corner] - middle) < 0) side = -side;
                count = Clip(polygon, count, side, Vector3.Dot(side, face[corner]), next);
                Span<Vector3> clipped = next;
                next = polygon;
                polygon = clipped;
            }

            // Nearly level faces do not lie in one plane. What counts is how far the piece reaches.
            float surface = isOnA ? Vector3.Dot(a.Centre, outward) + HullMath.Reach(a, outward) : Vector3.Dot(b.Centre, outward) + HullMath.Reach(b, outward);
            AddWithinReach(polygon[..count], outward, surface, reach, ref manifold);
        }

        if (manifold.Count == 0) manifold.Add(PrimitiveMath.ContactPoint(a, b, normal), nearest.Distance);
    }

    /// <summary>
    /// Clips the face of <paramref name="other"/> that looks most toward <paramref name="box"/> to the sides of the face of <paramref name="box"/> square to
    /// its axis <paramref name="axis"/>, whose outward direction is <paramref name="outward"/>, and keeps up to four of its corners within reach of that face.
    /// </summary>
    private static void ClipFaces(in WorldPrimitive box, int axis, Vector3 outward, in WorldPrimitive other, float reach, ref Manifold manifold)
    {
        Span<Vector3> polygon = stackalloc Vector3[MaxCorners], next = stackalloc Vector3[MaxCorners];
        FacingFace(other, outward, polygon);
        int count = 4;
        (Vector3 sideU, float halfU, Vector3 sideV, float halfV, float height) = axis switch
        {
            0 => (box.AxisY, box.HalfExtents.Y, box.AxisZ, box.HalfExtents.Z, box.HalfExtents.X),
            1 => (box.AxisZ, box.HalfExtents.Z, box.AxisX, box.HalfExtents.X, box.HalfExtents.Y),
            _ => (box.AxisX, box.HalfExtents.X, box.AxisY, box.HalfExtents.Y, box.HalfExtents.Z),
        };

        float u = Vector3.Dot(box.Centre, sideU), v = Vector3.Dot(box.Centre, sideV);
        count = Clip(polygon, count, sideU, u + halfU, next);
        count = Clip(next, count, -sideU, halfU - u, polygon);
        count = Clip(polygon, count, sideV, v + halfV, next);
        count = Clip(next, count, -sideV, halfV - v, polygon);

        AddWithinReach(polygon[..count], outward, Vector3.Dot(box.Centre, outward) + height, reach, ref manifold);
    }

    /// <summary>
    /// Adds up to four corners of a clipped face that are within reach of the plane square to <paramref name="outward"/>, at <paramref name="surface"/> along it.
    /// </summary>
    private static void AddWithinReach(ReadOnlySpan<Vector3> polygon, Vector3 outward, float surface, float reach, ref Manifold manifold)
    {
        Span<ManifoldPoint> points = stackalloc ManifoldPoint[polygon.Length];
        int kept = 0;
        foreach (Vector3 corner in polygon)
        {
            float gap = Vector3.Dot(corner, outward) - surface;
            if (gap <= reach) points[kept++] = new ManifoldPoint { Position = corner - outward * (gap * 0.5f), Gap = gap };
        }

        if (kept > MaxPoints) kept = KeepFour(points[..kept], outward);
        for (int index = 0; index < kept; index++) manifold.Add(points[index].Position, points[index].Gap);
    }

    /// <summary>The corners, in order around it, of the face of <paramref name="box"/> that looks most against <paramref name="direction"/>.</summary>
    private static void FacingFace(in WorldPrimitive box, Vector3 direction, Span<Vector3> corners)
    {
        Vector3 local = box.ToLocal(direction), size = Vector3.Abs(local);
        Vector3 outward, sideU, sideV;
        if (size.X >= size.Y && size.X >= size.Z)
        {
            (outward, sideU, sideV) = (box.AxisX * (local.X > 0 ? -box.HalfExtents.X : box.HalfExtents.X), box.AxisY * box.HalfExtents.Y, box.AxisZ * box.HalfExtents.Z);
        }
        else if (size.Y >= size.Z)
        {
            (outward, sideU, sideV) = (box.AxisY * (local.Y > 0 ? -box.HalfExtents.Y : box.HalfExtents.Y), box.AxisZ * box.HalfExtents.Z, box.AxisX * box.HalfExtents.X);
        }
        else
        {
            (outward, sideU, sideV) = (box.AxisZ * (local.Z > 0 ? -box.HalfExtents.Z : box.HalfExtents.Z), box.AxisX * box.HalfExtents.X, box.AxisY * box.HalfExtents.Y);
        }

        Vector3 middle = box.Centre + outward;
        corners[0] = middle - sideU - sideV;
        corners[1] = middle + sideU - sideV;
        corners[2] = middle + sideU + sideV;
        corners[3] = middle - sideU + sideV;
    }

    /// <summary>Keeps the part of a convex polygon where <c>dot(corner, side)</c> is at most <paramref name="limit"/>.</summary>
    private static int Clip(ReadOnlySpan<Vector3> polygon, int count, Vector3 side, float limit, Span<Vector3> kept)
    {
        int keptCount = 0;
        for (int index = 0; index < count; index++)
        {
            Vector3 current = polygon[index], following = polygon[index + 1 == count ? 0 : index + 1];
            float atCurrent = Vector3.Dot(current, side) - limit, atFollowing = Vector3.Dot(following, side) - limit;
            if (atCurrent <= 0) kept[keptCount++] = current;
            if ((atCurrent < 0 && atFollowing > 0) || (atCurrent > 0 && atFollowing < 0)) kept[keptCount++] = current + (following - current) * (atCurrent / (atCurrent - atFollowing));
        }

        return keptCount;
    }

    /// <summary>
    /// Moves four of the points to the front that carry a body as well as all of them do: the one with the smallest gap, the one farthest from it, and the
    /// ones farthest to either side of the line between those two.
    /// </summary>
    private static int KeepFour(Span<ManifoldPoint> points, Vector3 normal)
    {
        int best = 0;
        for (int index = 1; index < points.Length; index++)
            if (points[index].Gap < points[best].Gap)
                best = index;
        (points[0], points[best]) = (points[best], points[0]);

        best = 1;
        for (int index = 2; index < points.Length; index++)
            if (Vector3.DistanceSquared(points[index].Position, points[0].Position) > Vector3.DistanceSquared(points[best].Position, points[0].Position))
                best = index;
        (points[1], points[best]) = (points[best], points[1]);

        Vector3 across = Vector3.Cross(normal, points[1].Position - points[0].Position);
        int left = 2, right = 2;
        for (int index = 3; index < points.Length; index++)
        {
            float side = Vector3.Dot(points[index].Position - points[0].Position, across);
            if (side > Vector3.Dot(points[left].Position - points[0].Position, across)) left = index;
            if (side < Vector3.Dot(points[right].Position - points[0].Position, across)) right = index;
        }

        (points[2], points[left]) = (points[left], points[2]);
        if (right == 2) right = left;
        (points[3], points[right]) = (points[right], points[3]);
        return MaxPoints;
    }
}
