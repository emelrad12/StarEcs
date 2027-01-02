using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Physics;

/// <summary>
/// How far one primitive can still come toward another, which lets a measurement stop as soon as it knows they cannot touch: <see cref="Motion"/> is how far
/// the second moves while the first rests, <see cref="Latest"/> the part of that motion still ahead, and <see cref="Touching"/> the distance between their
/// cores at which their surfaces count as touching.
/// </summary>
internal readonly record struct Approach(Vector3 Motion, float Latest, float Touching)
{
    /// <summary>No limit: the distance is wanted however far apart they are.</summary>
    public static Approach Any => new(Vector3.Zero, 0, float.PositiveInfinity);

    /// <summary>The same as seen from the second primitive.</summary>
    public Approach Flipped => this with { Motion = -Motion };

    /// <summary>Whether two primitives at least <paramref name="apart"/> from each other along unit <paramref name="normal"/>, from the first toward the second, stay apart.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool StaysApart(double apart, Vector3 normal) => apart - Math.Max(0, -(double)Vector3.Dot(Motion, normal)) * Latest > Touching;
}

/// <summary>
/// Distances between a convex hull and any other primitive. A point is measured against a hull's faces and edges, exactly. Any other pair is measured by the
/// Gilbert-Johnson-Keerthi search for their nearest points, in doubles. Where they overlap, or two solids are about to touch, their nearest points say little
/// about the way they meet; there the separating axes do, the normals of the faces of both and the directions square to an edge of each: the axis along which
/// they are farthest apart, or overlap the least, gives the distance and a normal that is a face's own when a face takes part. The search is the slow part, so
/// two solids are tried along the normals of their faces first, which settles most pairs without it.
/// </summary>
internal static class HullMath
{
    /// <summary>The most steps the search for the nearest points takes. It ends by itself after a handful; the limit only guards against rounding.</summary>
    private const int MaxSearchSteps = 64;

    /// <summary>How little, as a fraction of the squared distance, the best next corner must shorten it for the search to end.</summary>
    private const double SearchSlack = 1e-10;

    /// <summary>The squared sine of the angle at a triangle's corner below which the triangle is a line: its plane is then rounding noise.</summary>
    private const double FlatTriangle = 1e-20;

    /// <summary>
    /// The separation of the cores of <paramref name="a"/> and <paramref name="b"/>, at least one of which is a hull: their radii are left out. Two solids
    /// nearer than <paramref name="tolerance"/> are measured along their separating axes. False when <paramref name="approach"/> rules out that they touch.
    /// </summary>
    internal static bool TryMeasure(in WorldPrimitive a, in WorldPrimitive b, float tolerance, in Approach approach, out Separation core)
    {
        if (a.Kind == PrimitiveKind.Sphere) return PointHull(a.Centre, b, approach, out core);
        if (a.Kind == PrimitiveKind.Capsule) return SegmentHull(a, b, approach, out core);
        if (b.Kind is not (PrimitiveKind.Sphere or PrimitiveKind.Capsule)) return HullHull(a, b, tolerance, approach, out core);

        bool near = b.Kind == PrimitiveKind.Sphere ? PointHull(b.Centre, a, approach.Flipped, out core) : SegmentHull(b, a, approach.Flipped, out core);
        core = core.Flipped();
        return near;
    }

    /// <summary>
    /// The nearest point of a hull to <paramref name="point"/>. A point outside is nearest to the face it lies highest above if it lies over that face, and
    /// otherwise to an edge. For a point inside, the distance is minus its depth below the nearest face and the normal points from that face inward, so
    /// moving the point against the normal takes it out.
    /// </summary>
    internal static bool PointHull(Vector3 point, in WorldPrimitive placed, in Approach approach, out Separation separation)
    {
        HullData hull = placed.Hull!;
        Vector3 local = placed.ToLocal(point - placed.Centre);
        int face = hull.FaceBelow(local, out float height);
        (Vector3 normal, _) = hull.Face(face);
        Vector3 outward = placed.FromLocal(normal);
        if (height > 0)
        {
            if (approach.StaysApart(height, -outward))
            {
                separation = default;
                return false;
            }

            if (!IsOver(hull, face, normal, local))
            {
                Vector3 gap = NearestOnEdges(hull, local) - local;
                float distance = gap.Length();
                // Off the edge by no more than rounding, the direction to it is noise, and the face's own normal stands.
                if (distance > PrimitiveMath.MeetSlack * MathF.Max(1, placed.BoundRadius))
                {
                    separation = new Separation { Distance = distance, Normal = placed.FromLocal(gap / distance), PointA = point, PointB = placed.Centre + placed.FromLocal(local + gap) };
                    return true;
                }
            }
        }

        separation = new Separation { Distance = height, Normal = -outward, PointA = point, PointB = point - outward * height };
        return true;
    }

    /// <summary>Whether a point above a face, in the hull's frame, lies over it, seen square to it.</summary>
    private static bool IsOver(HullData hull, int face, Vector3 normal, Vector3 point)
    {
        ReadOnlySpan<byte> loop = hull.FaceCorners(face);
        Vector3 corner = hull.Corner(loop[^1]);
        foreach (byte index in loop)
        {
            Vector3 next = hull.Corner(index);
            if (Vector3.Dot(Vector3.Cross(normal, next - corner), point - corner) < 0) return false;
            corner = next;
        }

        return true;
    }

    /// <summary>The point of the hull's edges nearest <paramref name="point"/>, in the hull's frame.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector3 NearestOnEdges(HullData hull, Vector3 point)
    {
        ref float edges = ref hull.Edges;
        nuint stride = (nuint)hull.EdgeStride;
        Vector256<float> pointX = Vector256.Create(point.X), pointY = Vector256.Create(point.Y), pointZ = Vector256.Create(point.Z);
        Vector256<float> nearest = Vector256.Create(float.NegativeInfinity), nearestAlong = default;
        Vector256<int> nearestAt = default;
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> x = pointX - Vector256.LoadUnsafe(ref edges, at), y = pointY - Vector256.LoadUnsafe(ref edges, stride + at), z = pointZ - Vector256.LoadUnsafe(ref edges, 2 * stride + at);
            Vector256<float> alongX = Vector256.LoadUnsafe(ref edges, 3 * stride + at), alongY = Vector256.LoadUnsafe(ref edges, 4 * stride + at);
            Vector256<float> alongZ = Vector256.LoadUnsafe(ref edges, 5 * stride + at);
            Vector256<float> along = Fma.MultiplyAdd(x, alongX, Fma.MultiplyAdd(y, alongY, z * alongZ));
            along = Avx.Min(Avx.Max(along, Vector256<float>.Zero), Vector256.LoadUnsafe(ref edges, 6 * stride + at));
            x = Fma.MultiplyAddNegated(along, alongX, x);
            y = Fma.MultiplyAddNegated(along, alongY, y);
            z = Fma.MultiplyAddNegated(along, alongZ, z);
            Vector256<float> closeness = -Fma.MultiplyAdd(x, x, Fma.MultiplyAdd(y, y, z * z));
            Vector256<float> closer = Avx.CompareGreaterThan(closeness, nearest);
            nearest = Avx.Max(closeness, nearest);
            nearestAlong = Avx.BlendVariable(nearestAlong, along, closer);
            nearestAt = Avx2.BlendVariable(nearestAt, Vector256.Create((int)at), closer.AsInt32());
        }

        int lane = HullData.LaneOfGreatest(nearest, out _);
        HullEdge edge = hull.Edge(nearestAt.GetElement(lane) + lane);
        return edge.Start + edge.Direction * nearestAlong.GetElement(lane);
    }

    private static bool SegmentHull(in WorldPrimitive capsule, in WorldPrimitive hull, in Approach approach, out Separation separation)
    {
        float met = PrimitiveMath.MeetSlack * MathF.Max(1, MathF.Max(capsule.HalfLength, hull.BoundRadius));
        if (!Nearest(capsule, hull, approach, out separation)) return false;
        if (separation.Distance <= met) separation = SegmentInHull(capsule, hull);
        return true;
    }

    private static bool HullHull(in WorldPrimitive a, in WorldPrimitive b, float tolerance, in Approach approach, out Separation separation)
    {
        Frame aInB = Frame.Of(a, b), bInA = Frame.Of(b, a);
        HullData hullA = a.Hull!, hullB = b.Hull!;
        float distance = OverFaces(hullA, hullB, bInA, out int face), overB = OverFaces(hullB, hullA, aInB, out int faceB);
        bool isFaceOfB = overB > distance;
        if (isFaceOfB) (distance, face) = (overB, faceB);
        Vector3 normal = isFaceOfB ? -b.FromLocal(hullB.Face(face).Normal) : a.FromLocal(hullA.Face(face).Normal);
        separation = default;
        if (approach.StaysApart(distance, normal)) return false;
        if (distance > 0 && (isFaceOfB ? IsNearestToFace(b, a, face, -normal, distance, out separation) : IsNearestToFace(a, b, face, normal, distance, out separation)))
        {
            if (isFaceOfB) separation = separation.Flipped();
            return true;
        }

        // Solids that no axis separates overlap, and the axes say by how much. How far apart others are only the search knows.
        bool mayOverlap = distance <= 0;
        if (mayOverlap) AddEdges(a, b, aInB, bInA, ref distance, ref normal);
        if (distance > 0)
        {
            if (!Nearest(a, b, approach, out separation)) return false;
            if (separation.Distance > tolerance) return true;
            if (!mayOverlap) AddEdges(a, b, aInB, bInA, ref distance, ref normal);
        }

        Vector3 pointA = a.Centre + a.FromLocal(hullA.Corner(hullA.Farthest(a.ToLocal(normal))));
        separation = new Separation { Distance = distance, Normal = normal, PointA = pointA, PointB = pointA + normal * distance };
        return true;
    }

    /// <summary>A corner of the solid that holds every point of B less every point of A, with the point of A it came from, relative to A's centre.</summary>
    private struct Difference
    {
        public Double3 Between, OnA;
        public int Corners;
    }

    /// <summary>
    /// The nearest points of two cores, as the point nearest the origin of the solid of their differences. Each step goes to that solid's corner farthest toward
    /// the origin and keeps the few corners around the nearest point so far. The distance is zero where they overlap. False as soon as
    /// <paramref name="approach"/> rules out that they touch, which for most pairs is after a step or two.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Nearest(in WorldPrimitive a, in WorldPrimitive b, in Approach approach, out Separation separation)
    {
        Double3 centres = Double3.Of(b.Centre) - Double3.Of(a.Centre);
        double meeting = 1e-9 * (a.BoundRadius + (double)b.BoundRadius);
        Span<Difference> kept = stackalloc Difference[4];
        Span<double> weights = stackalloc double[4];
        int count = 0;
        Double3 nearest = Double3.Dot(centres, centres) > 0 ? centres : new Double3(1, 0, 0);
        double distance = Math.Sqrt(Double3.Dot(nearest, nearest));
        separation = default;
        for (int step = 0; step < MaxSearchSteps; step++)
        {
            Vector3 direction = (nearest * (1 / distance)).ToVector3();
            int cornerA = Farthest(a, direction), cornerB = Farthest(b, -direction);
            Double3 onA = Corner(a, cornerA), between = centres + Corner(b, cornerB) - onA;
            double apart = Double3.Dot(between, nearest) / distance;
            if (approach.StaysApart(apart, direction)) return false;

            var next = new Difference { Between = between, OnA = onA, Corners = cornerA << 16 | cornerB };
            if (count > 0 && (distance - apart <= SearchSlack * distance || Holds(kept[..count], next.Corners))) break;
            kept[count++] = next;
            Double3 closer = Reduce(kept, weights, ref count);
            double reached = Math.Sqrt(Double3.Dot(closer, closer));
            if (count == 4 || reached <= meeting) return true;
            bool stuck = step > 0 && reached >= distance;
            (nearest, distance) = (closer, reached);
            if (stuck) break;
        }

        Double3 pointA = Double3.Of(a.Centre);
        for (int index = 0; index < count; index++) pointA += kept[index].OnA * weights[index];
        separation = new Separation
        {
            Distance = (float)distance, Normal = (nearest * (1 / distance)).ToVector3(), PointA = pointA.ToVector3(), PointB = (pointA + nearest).ToVector3(),
        };
        return true;
    }

    private static bool Holds(ReadOnlySpan<Difference> kept, int corners)
    {
        foreach (ref readonly Difference difference in kept)
            if (difference.Corners == corners)
                return true;
        return false;
    }

    /// <summary>Which corner of a hull or box, or end of a capsule's segment, reaches farthest along a direction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Farthest(in WorldPrimitive primitive, Vector3 direction) =>
        primitive.Hull is { } hull ? hull.Farthest(primitive.ToLocal(direction)) : Vector3.Dot(primitive.AxisY, direction) < 0 ? 0 : 1;

    /// <summary>Where a corner is, relative to its primitive's centre, in the frame both primitives are placed in.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Double3 Corner(in WorldPrimitive primitive, int corner)
    {
        if (primitive.Hull is not { } hull) return Double3.Of(primitive.AxisY) * (corner == 0 ? -primitive.HalfLength : primitive.HalfLength);
        Vector3 local = hull.Corner(corner);
        return Double3.Of(primitive.AxisX) * local.X + Double3.Of(primitive.AxisY) * local.Y + Double3.Of(primitive.AxisZ) * local.Z;
    }

    /// <summary>
    /// The point nearest the origin of the solid that up to four corners span. It keeps the corners that hold that point, with their weights in it; all four
    /// stay only when the origin is inside.
    /// </summary>
    private static Double3 Reduce(Span<Difference> kept, Span<double> weights, ref int count)
    {
        switch (count)
        {
            case 1:
                weights[0] = 1;
                return kept[0].Between;
            case 2:
                return ReduceSegment(kept, weights, ref count);
            case 3:
                return ReduceTriangle(kept, weights, ref count);
        }

        // The origin is nearest to one of the faces it is outside of. A tetrahedron squashed flat has no inside, so all its faces count.
        Span<Difference> face = stackalloc Difference[3], best = stackalloc Difference[3];
        Span<double> faceWeights = stackalloc double[3], bestWeights = stackalloc double[3];
        int bestCount = 0;
        double least = double.PositiveInfinity;
        Double3 nearest = default;
        for (int left = 0; left < 4; left++)
        {
            (face[0], face[1], face[2]) = (kept[left == 0 ? 1 : 0], kept[left <= 1 ? 2 : 1], kept[left <= 2 ? 3 : 2]);
            Double3 origin = face[0].Between, first = face[1].Between - origin, second = face[2].Between - origin, across = kept[left].Between - origin;
            Double3 square = Double3.Cross(first, second);
            double toCorner = Double3.Dot(across, square), toOrigin = -Double3.Dot(origin, square);
            bool isFlat = toCorner * toCorner <= 1e-24 * Double3.Dot(square, square) * Double3.Dot(across, across);
            if (!isFlat && toCorner * toOrigin > 0) continue;
            int faceCount = 3;
            Double3 candidate = ReduceTriangle(face, faceWeights, ref faceCount);
            double squared = Double3.Dot(candidate, candidate);
            if (squared >= least) continue;
            (least, nearest, bestCount) = (squared, candidate, faceCount);
            face.CopyTo(best);
            faceWeights.CopyTo(bestWeights);
        }

        if (bestCount == 0) return default;
        count = bestCount;
        best[..count].CopyTo(kept);
        bestWeights[..count].CopyTo(weights);
        return nearest;
    }

    private static Double3 ReduceSegment(Span<Difference> kept, Span<double> weights, ref int count)
    {
        Double3 from = kept[0].Between, along = kept[1].Between - from;
        double lengthSquared = Double3.Dot(along, along), at = lengthSquared > 0 ? -Double3.Dot(from, along) / lengthSquared : 0;
        if (at <= 0) return KeepOne(kept, weights, ref count, 0);
        if (at >= 1) return KeepOne(kept, weights, ref count, 1);
        (weights[0], weights[1]) = (1 - at, at);
        return from + along * at;
    }

    private static Double3 KeepOne(Span<Difference> kept, Span<double> weights, ref int count, int corner)
    {
        (kept[0], weights[0], count) = (kept[corner], 1, 1);
        return kept[0].Between;
    }

    private static Double3 KeepTwo(Span<Difference> kept, Span<double> weights, ref int count, int first, int second)
    {
        (kept[0], kept[1], count) = (kept[first], kept[second], 2);
        return ReduceSegment(kept, weights, ref count);
    }

    private static Double3 ReduceTriangle(Span<Difference> kept, Span<double> weights, ref int count)
    {
        Double3 a = kept[0].Between, b = kept[1].Between, c = kept[2].Between;
        Double3 ab = b - a, ac = c - a, square = Double3.Cross(ab, ac);
        double squared = Double3.Dot(square, square);
        if (squared <= FlatTriangle * Double3.Dot(ab, ab) * Double3.Dot(ac, ac)) return ReduceLine(kept, weights, ref count);
        double abToA = -Double3.Dot(ab, a), acToA = -Double3.Dot(ac, a);
        if (abToA <= 0 && acToA <= 0) return KeepOne(kept, weights, ref count, 0);
        double abToB = -Double3.Dot(ab, b), acToB = -Double3.Dot(ac, b);
        if (abToB >= 0 && acToB <= abToB) return KeepOne(kept, weights, ref count, 1);
        double abToC = -Double3.Dot(ab, c), acToC = -Double3.Dot(ac, c);
        if (acToC >= 0 && abToC <= acToC) return KeepOne(kept, weights, ref count, 2);

        double overC = Double3.Dot(square, Double3.Cross(a, ab)), overB = Double3.Dot(square, Double3.Cross(ac, a)), overA = Double3.Dot(square, Double3.Cross(b, c - b));
        if (overC <= 0 && abToA >= 0 && abToB <= 0) return KeepTwo(kept, weights, ref count, 0, 1);
        if (overB <= 0 && acToA >= 0 && acToC <= 0) return KeepTwo(kept, weights, ref count, 0, 2);
        if (overA <= 0 && acToB - abToB >= 0 && abToC - acToC >= 0) return KeepTwo(kept, weights, ref count, 1, 2);

        double area = overA + overB + overC;
        (weights[0], weights[1], weights[2]) = (overA / area, overB / area, overC / area);
        return square * (Double3.Dot(square, a) / squared);
    }

    /// <summary>Three corners in one line, which have no plane: the nearest point lies on one of the sides between them.</summary>
    private static Double3 ReduceLine(Span<Difference> kept, Span<double> weights, ref int count)
    {
        double least = double.PositiveInfinity;
        int left = 0;
        for (int side = 0; side < 3; side++)
        {
            Double3 from = kept[side == 0 ? 1 : 0].Between, along = kept[side == 2 ? 1 : 2].Between - from;
            double lengthSquared = Double3.Dot(along, along), at = lengthSquared > 0 ? Math.Clamp(-Double3.Dot(from, along) / lengthSquared, 0, 1) : 0;
            Double3 nearest = from + along * at;
            double squared = Double3.Dot(nearest, nearest);
            if (squared < least) (least, left) = (squared, side);
        }

        return KeepTwo(kept, weights, ref count, left == 0 ? 1 : 0, left == 2 ? 1 : 2);
    }

    /// <summary>
    /// The overlap of a segment that reaches into a hull. The shortest move that frees it is along one of the separating axes, the hull's face normals and the
    /// segment's direction crossed with an edge. The point on the segment is the end of its part inside the hull that reaches farthest along the normal, or that
    /// part's middle when the normal is square to it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Separation SegmentInHull(in WorldPrimitive capsule, in WorldPrimitive placed)
    {
        HullData hull = placed.Hull!;
        Vector3 middle = placed.ToLocal(capsule.Centre - placed.Centre), direction = placed.ToLocal(capsule.AxisY), half = direction * capsule.HalfLength;
        float distance = float.NegativeInfinity;
        Vector3 outward = Vector3.UnitX;
        float enter = -1, leave = 1;
        for (int index = 0; index < hull.FaceCount; index++)
        {
            (Vector3 normal, float offset) = hull.Face(index);
            float along = Vector3.Dot(normal, half), above = Vector3.Dot(normal, middle) - offset;
            if (above - MathF.Abs(along) > distance) (distance, outward) = (above - MathF.Abs(along), normal);
            if (along > 0) leave = MathF.Min(leave, -above / along);
            else if (along < 0) enter = MathF.Max(enter, -above / along);
        }

        for (int index = 0; index < hull.EdgeCount; index++)
        {
            HullEdge edge = hull.Edge(index);
            // An edge can hold a separating axis only where the segment's direction runs between its two faces.
            if (!(Vector3.Dot(edge.FirstNormal, direction) * Vector3.Dot(edge.SecondNormal, direction) < 0)) continue;
            Vector3 axis = Vector3.Cross(edge.Direction, direction);
            float length = axis.Length();
            if (length < ParallelEdges) continue;
            axis /= Vector3.Dot(axis, edge.FirstNormal + edge.SecondNormal) < 0 ? -length : length;
            float above = Vector3.Dot(axis, middle - edge.Start);
            // The hull's own reach is what counts: beside a sliver of a face, whose normal is noise, it can lie beyond the edge.
            if (above > distance && Vector3.Dot(axis, middle) - Vector3.Dot(axis, hull.Corner(hull.Farthest(axis))) is var beyond && beyond > distance)
                (distance, outward) = (beyond, axis);
        }

        distance = MathF.Min(distance, 0);
        if (leave < enter) enter = leave = Math.Clamp((enter + leave) * 0.5f, -1, 1);
        float reach = -Vector3.Dot(half, outward) * (leave - enter);
        float at = MathF.Abs(reach) <= 1e-4f * MathF.Max(capsule.HalfLength, 1) ? (enter + leave) * 0.5f : reach > 0 ? leave : enter;
        Vector3 normalInward = -placed.FromLocal(outward), onSegment = capsule.Centre + capsule.HalfSegment * at;
        return new Separation { Distance = distance, Normal = normalInward, PointA = onSegment, PointB = onSegment + normalInward * distance };
    }

    /// <summary>How near parallel, as the sine of their angle, two edges are when the direction square to both is noise.</summary>
    private const float ParallelEdges = 1e-4f;

    /// <summary>
    /// Whether the corner of <paramref name="other"/> that is nearest to a face of <paramref name="solid"/>, <paramref name="distance"/> above it, lies over that
    /// face. Then no other points of the two are nearer to each other, because all of the other solid is at least that far above the face.
    /// </summary>
    private static bool IsNearestToFace(in WorldPrimitive solid, in WorldPrimitive other, int face, Vector3 normal, float distance, out Separation separation)
    {
        HullData hull = solid.Hull!;
        Vector3 corner = other.Centre + other.FromLocal(other.Hull!.Corner(other.Hull.Farthest(-other.ToLocal(normal))));
        separation = new Separation { Distance = distance, Normal = normal, PointA = corner - normal * distance, PointB = corner };
        return IsOver(hull, face, hull.Face(face).Normal, solid.ToLocal(corner - solid.Centre));
    }

    /// <summary>
    /// Takes the axis between two edges that separates two solids best in place of a face's, but only when it is clearly better, so solids resting face to
    /// face do not flip to an edge's direction.
    /// </summary>
    private static void AddEdges(in WorldPrimitive a, in WorldPrimitive b, in Frame aInB, in Frame bInA, ref float distance, ref Vector3 normal)
    {
        float better = distance - 0.05f * MathF.Min(distance, 0) + 1e-4f + 1e-6f * (a.BoundRadius + b.BoundRadius);

        // The solid with more edges is tested eight of its edges at a time against each of the other's.
        HullData hullA = a.Hull!, hullB = b.Hull!;
        bool isLongerA = hullA.EdgeCount > hullB.EdgeCount;
        float most = isLongerA ? OverEdges(hullA, hullB, bInA, aInB.Centre, better, out Vector3 axis) : OverEdges(hullB, hullA, aInB, bInA.Centre, better, out axis);
        if (most > better) (distance, normal) = (most, isLongerA ? a.FromLocal(axis) : -b.FromLocal(axis));
    }

    /// <summary>Where one primitive's axes and centre are in another's frame.</summary>
    private readonly record struct Frame(Vector3 X, Vector3 Y, Vector3 Z, Vector3 Centre)
    {
        public static Frame Of(in WorldPrimitive inner, in WorldPrimitive outer) =>
            new(outer.ToLocal(inner.AxisX), outer.ToLocal(inner.AxisY), outer.ToLocal(inner.AxisZ), outer.ToLocal(inner.Centre - outer.Centre));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Turned(Vector3 vector) => X * vector.X + Y * vector.Y + Z * vector.Z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 TurnedBack(Vector3 vector) => new(Vector3.Dot(X, vector), Vector3.Dot(Y, vector), Vector3.Dot(Z, vector));
    }

    /// <summary>How far <paramref name="other"/> lies above the face of <paramref name="hull"/> that it lies highest above; negative when it reaches below every face.</summary>
    [SkipLocalsInit]
    private static float OverFaces(HullData hull, HullData other, in Frame otherInHull, out int highest)
    {
        Span<float> placed = stackalloc float[3 * HullData.MaxPoints];
        ref float corners = ref MemoryMarshal.GetReference(placed);
        nuint stride = (nuint)other.CornerStride, count = (nuint)other.CornerCount;
        Place(other, otherInHull, ref corners, stride);

        ref float faces = ref hull.Faces;
        nuint faceStride = (nuint)hull.FaceStride;
        Vector256<float> most = Vector256.Create(float.NegativeInfinity);
        Vector256<int> mostAt = default;
        for (nuint at = 0; at < faceStride; at += 8)
        {
            Vector256<float> x = Vector256.LoadUnsafe(ref faces, at), y = Vector256.LoadUnsafe(ref faces, faceStride + at), z = Vector256.LoadUnsafe(ref faces, 2 * faceStride + at);
            Vector256<float> lowest = Vector256.Create(float.PositiveInfinity);
            for (nuint corner = 0; corner < count; corner++)
            {
                Vector256<float> along = Vector256.Create(Unsafe.Add(ref corners, 2 * stride + corner)) * z;
                along = Fma.MultiplyAdd(Vector256.Create(Unsafe.Add(ref corners, stride + corner)), y, along);
                lowest = Avx.Min(lowest, Fma.MultiplyAdd(Vector256.Create(Unsafe.Add(ref corners, corner)), x, along));
            }

            Vector256<float> above = lowest - Vector256.LoadUnsafe(ref faces, 3 * faceStride + at);
            mostAt = Avx2.BlendVariable(mostAt, Vector256.Create((int)at), Avx.CompareGreaterThan(above, most).AsInt32());
            most = Avx.Max(above, most);
        }

        int lane = HullData.LaneOfGreatest(most, out float greatest);
        highest = mostAt.GetElement(lane) + lane;
        return greatest;
    }

    /// <summary>Writes where the corners of <paramref name="hull"/> are in another's frame, coordinate after coordinate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Place(HullData hull, in Frame frame, ref float placed, nuint stride)
    {
        ref float corners = ref hull.Corners;
        PlaceCoordinate(ref corners, stride, frame.X.X, frame.Y.X, frame.Z.X, frame.Centre.X, ref placed);
        PlaceCoordinate(ref corners, stride, frame.X.Y, frame.Y.Y, frame.Z.Y, frame.Centre.Y, ref Unsafe.Add(ref placed, stride));
        PlaceCoordinate(ref corners, stride, frame.X.Z, frame.Y.Z, frame.Z.Z, frame.Centre.Z, ref Unsafe.Add(ref placed, 2 * stride));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PlaceCoordinate(ref float corners, nuint stride, float fromX, float fromY, float fromZ, float centre, ref float placed)
    {
        Vector256<float> x = Vector256.Create(fromX), y = Vector256.Create(fromY), z = Vector256.Create(fromZ), offset = Vector256.Create(centre);
        for (nuint at = 0; at < stride; at += 8) (HullData.Along(ref corners, stride, at, x, y, z) + offset).StoreUnsafe(ref placed, at);
    }

    /// <summary>
    /// How far <paramref name="other"/> lies beyond <paramref name="hull"/> along the best axis square to an edge of each, and that axis, outward from the hull;
    /// <paramref name="least"/> when none gives more than that. Two edges can only where the solids would touch edge to edge: where the arc between the normals
    /// of the first edge's faces crosses the arc between the opposites of the second's. <paramref name="hullCentre"/> is the hull's centre in the other's frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SkipLocalsInit]
    private static float OverEdges(HullData hull, HullData other, in Frame otherInHull, Vector3 hullCentre, float least, out Vector3 axis)
    {
        float most = least;
        axis = default;
        Span<byte> hullFacing = stackalloc byte[HullData.MaxEdges], otherFacing = stackalloc byte[HullData.MaxEdges];
        int otherCount = FindFacing(other, hullCentre, hull.InnerRadius + least, otherFacing);
        if (otherCount == 0) return most;
        int hullCount = FindFacing(hull, otherInHull.Centre, other.InnerRadius + least, hullFacing);
        if (hullCount == 0) return most;

        Span<float> directions = stackalloc float[9 * HullData.MaxEdges];
        ref float edges = ref MemoryMarshal.GetReference(directions);
        nuint stride = (nuint)((hullCount + 7) & ~7);
        for (int lane = 0; lane < (int)stride; lane++) hull.CopyEdge(hullFacing[lane < hullCount ? lane : 0], ref Unsafe.Add(ref edges, lane), stride);

        foreach (byte index in otherFacing[..otherCount])
        {
            HullEdge edge = other.Edge(index);
            Vector3 direction = otherInHull.Turned(edge.Direction), first = otherInHull.Turned(edge.FirstNormal), second = otherInHull.Turned(edge.SecondNormal);
            Vector256<float> directionX = Vector256.Create(direction.X), directionY = Vector256.Create(direction.Y), directionZ = Vector256.Create(direction.Z);
            Vector256<float> firstX = Vector256.Create(first.X), firstY = Vector256.Create(first.Y), firstZ = Vector256.Create(first.Z);
            Vector256<float> secondX = Vector256.Create(second.X), secondY = Vector256.Create(second.Y), secondZ = Vector256.Create(second.Z);
            for (nuint at = 0; at < stride; at += 8)
            {
                Vector256<float> hullFirst = HullData.Along(ref Unsafe.Add(ref edges, 3 * stride), stride, at, directionX, directionY, directionZ);
                Vector256<float> hullSecond = HullData.Along(ref Unsafe.Add(ref edges, 6 * stride), stride, at, directionX, directionY, directionZ);
                Vector256<float> otherFirst = HullData.Along(ref edges, stride, at, firstX, firstY, firstZ);
                Vector256<float> otherSecond = HullData.Along(ref edges, stride, at, secondX, secondY, secondZ);
                Vector256<float> crosses = Avx.CompareLessThan(hullFirst * hullSecond, Vector256<float>.Zero)
                    & Avx.CompareLessThan(otherFirst * otherSecond, Vector256<float>.Zero) & Avx.CompareLessThan(hullFirst * otherSecond, Vector256<float>.Zero);
                for (uint lanes = crosses.ExtractMostSignificantBits(); lanes != 0; lanes = Bmi1.ResetLowestSetBit(lanes))
                {
                    int found = (int)at + (int)Bmi1.TrailingZeroCount(lanes);
                    HullEdge hullEdge = hull.Edge(hullFacing[found < hullCount ? found : 0]);
                    Vector3 square = Vector3.Cross(hullEdge.Direction, direction);
                    float length = square.Length();
                    if (length < ParallelEdges) continue;
                    square /= Vector3.Dot(square, hullEdge.FirstNormal + hullEdge.SecondNormal) < 0 ? -length : length;
                    float beyond = Vector3.Dot(square, otherInHull.Centre + otherInHull.Turned(edge.Start) - hullEdge.Start);
                    if (beyond <= most) continue;

                    // Beside a face a few centimetres wide, whose normal is off by rounding, two edges can seem to separate the solids where they do not. What
                    // counts is how far the solids themselves reach along the axis.
                    Vector3 back = -otherInHull.TurnedBack(square);
                    beyond = Vector3.Dot(square, otherInHull.Centre) - Vector3.Dot(back, other.Corner(other.Farthest(back))) - Vector3.Dot(square, hull.Corner(hull.Farthest(square)));
                    if (beyond > most) (most, axis) = (beyond, square);
                }
            }
        }

        return most;
    }

    /// <summary>
    /// Lists the edges of a hull along whose axes a solid around <paramref name="centre"/> can lie more than some distance beyond the hull, and returns how
    /// many they are. <paramref name="least"/> is that distance and the solid's inner radius together. An edge's axis lies between the normals of its two faces,
    /// so what the centre is below both of, or not far enough above, rules out the edge: the solid reaches back from its centre by at least its inner radius.
    /// </summary>
    private static int FindFacing(HullData hull, Vector3 centre, float least, Span<byte> facing)
    {
        ref float edges = ref hull.Edges;
        nuint stride = (nuint)hull.EdgeStride;
        Vector256<float> centreX = Vector256.Create(centre.X), centreY = Vector256.Create(centre.Y), centreZ = Vector256.Create(centre.Z), enough = Vector256.Create(least);
        int count = 0;
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> x = centreX - Vector256.LoadUnsafe(ref edges, at), y = centreY - Vector256.LoadUnsafe(ref edges, stride + at), z = centreZ - Vector256.LoadUnsafe(ref edges, 2 * stride + at);
            Vector256<float> height = Avx.Max(HullData.Along(ref Unsafe.Add(ref edges, 7 * stride), stride, at, x, y, z), HullData.Along(ref Unsafe.Add(ref edges, 10 * stride), stride, at, x, y, z));
            height = Avx.Max(height, height * Vector256.LoadUnsafe(ref edges, 13 * stride + at));
            for (uint lanes = Avx.CompareGreaterThan(height, enough).ExtractMostSignificantBits(); lanes != 0; lanes = Bmi1.ResetLowestSetBit(lanes))
            {
                int edge = (int)at + (int)Bmi1.TrailingZeroCount(lanes);
                if (edge < hull.EdgeCount) facing[count++] = (byte)edge;
            }
        }

        return count;
    }

    /// <summary>
    /// The points of a hull's surface that reach farthest along <paramref name="direction"/>: the corners of a face lying square to it, in order around the face,
    /// the ends of such an edge, or one corner. Several faces so nearly level that each lies square to it are one patch, and give the corners around all of them:
    /// any one of them may be the one that is not touched. Returns how many of <paramref name="points"/> it wrote.
    /// </summary>
    internal static int Feature(in WorldPrimitive placed, Vector3 direction, Span<Vector3> points)
    {
        HullData hull = placed.Hull!;
        Vector3 local = placed.ToLocal(direction);
        int level = CountSquare(hull, local, out int last);
        if (level > 1) return Outline(placed, local, points);
        if (level == 1)
        {
            ReadOnlySpan<byte> loop = hull.FaceCorners(last);
            for (int corner = 0; corner < loop.Length; corner++) points[corner] = placed.Centre + placed.FromLocal(hull.Corner(loop[corner]));
            return loop.Length;
        }

        Vector3 farthest = hull.Corner(hull.Farthest(local));
        points[0] = placed.Centre + placed.FromLocal(farthest);
        float top = Vector3.Dot(farthest, local), highest = float.NegativeInfinity;
        int count = 1;
        ref float edges = ref hull.Edges;
        nuint stride = (nuint)hull.EdgeStride;
        Vector256<float> x = Vector256.Create(local.X), y = Vector256.Create(local.Y), z = Vector256.Create(local.Z), slack = Vector256.Create(PrimitiveMath.FeatureSlack);
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> along = Vector256.Abs(HullData.Along(ref Unsafe.Add(ref edges, 3 * stride), stride, at, x, y, z));
            for (uint lanes = Avx.CompareLessThanOrEqual(along, slack).ExtractMostSignificantBits(); lanes != 0; lanes = Bmi1.ResetLowestSetBit(lanes))
            {
                HullEdge edge = hull.Edge((int)at + (int)Bmi1.TrailingZeroCount(lanes));
                Vector3 end = edge.Start + edge.Direction * edge.Length;
                float middle = Vector3.Dot(edge.Start + end, local) * 0.5f;
                if (middle < top - PrimitiveMath.FeatureSlack * edge.Length || middle <= highest) continue;
                (points[0], points[1], highest, count) = (placed.Centre + placed.FromLocal(edge.Start), placed.Centre + placed.FromLocal(end), middle, 2);
            }
        }

        return count;
    }

    /// <summary>How far a hull reaches from its centre along <paramref name="direction"/>.</summary>
    internal static float Reach(in WorldPrimitive placed, Vector3 direction)
    {
        Vector3 local = placed.ToLocal(direction);
        return Vector3.Dot(placed.Hull!.Corner(placed.Hull.Farthest(local)), local);
    }

    /// <summary>
    /// The corners around the face of a hull that looks most along <paramref name="direction"/>, or around several nearly level ones that lie square to it.
    /// Returns how many of <paramref name="points"/> it wrote.
    /// </summary>
    internal static int FacingFace(in WorldPrimitive placed, Vector3 direction, Span<Vector3> points)
    {
        HullData hull = placed.Hull!;
        Vector3 local = placed.ToLocal(direction);
        if (CountSquare(hull, local, out _) > 1) return Outline(placed, local, points);
        ReadOnlySpan<byte> loop = hull.FaceCorners(hull.FaceAlong(local));
        for (int corner = 0; corner < loop.Length; corner++) points[corner] = placed.Centre + placed.FromLocal(hull.Corner(loop[corner]));
        return loop.Length;
    }

    /// <summary>How many faces lie square to unit <paramref name="local"/>, a direction in the hull's frame, on that side of the hull, and the last of them.</summary>
    private static int CountSquare(HullData hull, Vector3 local, out int last)
    {
        ref float faces = ref hull.Faces;
        nuint stride = (nuint)hull.FaceStride;
        Vector256<float> alongX = Vector256.Create(local.X), alongY = Vector256.Create(local.Y), alongZ = Vector256.Create(local.Z);
        Vector256<float> slack = Vector256.Create(PrimitiveMath.FeatureSlack * PrimitiveMath.FeatureSlack);
        int count = 0;
        last = 0;
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> x = Vector256.LoadUnsafe(ref faces, at), y = Vector256.LoadUnsafe(ref faces, stride + at), z = Vector256.LoadUnsafe(ref faces, 2 * stride + at);
            Vector256<float> crossX = Fma.MultiplySubtract(y, alongZ, z * alongY), crossY = Fma.MultiplySubtract(z, alongX, x * alongZ), crossZ = Fma.MultiplySubtract(x, alongY, y * alongX);
            Vector256<float> squared = Fma.MultiplyAdd(crossX, crossX, Fma.MultiplyAdd(crossY, crossY, crossZ * crossZ));
            Vector256<float> along = Fma.MultiplyAdd(x, alongX, Fma.MultiplyAdd(y, alongY, z * alongZ));
            uint square = (Avx.CompareLessThanOrEqual(squared, slack) & Avx.CompareGreaterThan(along, Vector256<float>.Zero)).ExtractMostSignificantBits();
            if (square == 0) continue;
            count += BitOperations.PopCount(square);
            last = (int)at + BitOperations.Log2(square);
        }

        return count;
    }

    /// <summary>Whether a face lies square to unit <paramref name="local"/>, a direction in the hull's frame, and on that side of the hull.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSquare(HullData hull, int face, Vector3 local)
    {
        Vector3 normal = hull.Face(face).Normal;
        return Vector3.Dot(normal, local) > 0 && Vector3.Cross(normal, local).Length() <= PrimitiveMath.FeatureSlack;
    }

    /// <summary>
    /// The corners around all the faces of a hull that lie square to unit <paramref name="local"/>, a direction in the hull's frame, in order as seen along it.
    /// Corners inside that outline, where the faces meet, are left out.
    /// </summary>
    [SkipLocalsInit]
    private static int Outline(in WorldPrimitive placed, Vector3 local, Span<Vector3> points)
    {
        HullData hull = placed.Hull!;
        Vector3 across = Vector3.Normalize(Vector3.Cross(local, MathF.Abs(local.X) < 0.7f ? Vector3.UnitX : Vector3.UnitY)), up = Vector3.Cross(local, across);
        Span<(float Across, float Up, int Corner)> sorted = stackalloc (float, float, int)[HullData.MaxPoints];
        ulong taken = 0;
        int count = 0;
        for (int face = 0; face < hull.FaceCount; face++)
        {
            if (!IsSquare(hull, face, local)) continue;
            foreach (byte corner in hull.FaceCorners(face))
            {
                if ((taken & 1UL << corner) != 0) continue;
                taken |= 1UL << corner;
                Vector3 at = hull.Corner(corner);
                (float Across, float Up, int Corner) seen = (Vector3.Dot(at, across), Vector3.Dot(at, up), corner);
                int place = count++;
                for (; place > 0 && (sorted[place - 1].Across, sorted[place - 1].Up).CompareTo((seen.Across, seen.Up)) > 0; place--) sorted[place] = sorted[place - 1];
                sorted[place] = seen;
            }
        }

        // Once from side to side along the lower half of the outline and once back along the upper, leaving out every corner that does not turn the outline left.
        Span<int> outline = stackalloc int[2 * HullData.MaxPoints];
        int length = 0;
        for (int step = 0, start = 0; step < 2 * count - 1; step++)
        {
            int next = step < count ? step : 2 * count - 2 - step;
            if (step == count) start = length - 1;
            while (length - start >= 2 && !TurnsLeft(sorted[outline[length - 2]], sorted[outline[length - 1]], sorted[next])) length--;
            outline[length++] = next;
        }

        // The walk ends on the corner it began with.
        length--;
        for (int index = 0; index < length; index++) points[index] = placed.Centre + placed.FromLocal(hull.Corner(sorted[outline[index]].Corner));
        return length;
    }

    private static bool TurnsLeft((float Across, float Up, int) from, (float Across, float Up, int) at, (float Across, float Up, int) to) =>
        ((double)at.Across - from.Across) * ((double)to.Up - from.Up) - ((double)at.Up - from.Up) * ((double)to.Across - from.Across) > 0;
}
