using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>A primitive placed in the frame a contact test works in: its centre relative to that frame's origin, and its axes turned by its body's rotation.</summary>
internal struct WorldPrimitive
{
    public PrimitiveKind Kind;
    public Vector3 Centre;
    public Vector3 AxisX, AxisY, AxisZ;
    public Vector3 HalfExtents;
    public float HalfLength;
    public float Radius;
    public float BoundRadius;

    /// <summary>The corners, faces and edges of a hull or a box, around <see cref="Centre"/> along the axes; null for the round kinds.</summary>
    public HullData? Hull;

    /// <summary>Places <paramref name="primitive"/> of a body whose origin is at <paramref name="bodyOrigin"/> in the frame and which is turned by <paramref name="rotation"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldPrimitive Place(in PrimitiveData primitive, Vector3 bodyOrigin, Quaternion rotation) => new()
    {
        Kind = primitive.Kind,
        Centre = bodyOrigin + Vector3.Transform(primitive.Centre, rotation),
        AxisX = Vector3.Transform(primitive.AxisX, rotation),
        AxisY = Vector3.Transform(primitive.AxisY, rotation),
        AxisZ = Vector3.Transform(primitive.AxisZ, rotation),
        HalfExtents = primitive.HalfExtents,
        HalfLength = primitive.HalfLength,
        Radius = primitive.Radius,
        BoundRadius = primitive.BoundRadius,
        Hull = primitive.Hull,
    };

    /// <summary>A sphere of <paramref name="radius"/> at <paramref name="centre"/>; with radius zero, a point.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldPrimitive Ball(Vector3 centre, float radius) => new() { Kind = PrimitiveKind.Sphere, Centre = centre, Radius = radius, BoundRadius = radius };

    /// <summary>The half of a capsule's segment that points along its axis.</summary>
    public readonly Vector3 HalfSegment => AxisY * HalfLength;

    /// <summary>Half the size of a box along the given axes that holds the primitive.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 Extents(Vector3 axisX, Vector3 axisY, Vector3 axisZ) => new Vector3(Reach(axisX), Reach(axisY), Reach(axisZ)) + new Vector3(Radius);

    /// <summary>How far the primitive reaches from its centre along unit <paramref name="axis"/>, without its radius. A kind has no size along the axes it does not use.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly float Reach(Vector3 axis) =>
        MathF.Abs(Vector3.Dot(AxisX, axis)) * HalfExtents.X + MathF.Abs(Vector3.Dot(AxisY, axis)) * (HalfExtents.Y + HalfLength) + MathF.Abs(Vector3.Dot(AxisZ, axis)) * HalfExtents.Z;

    /// <summary>A vector's components along this primitive's axes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 ToLocal(Vector3 vector) => new(Vector3.Dot(vector, AxisX), Vector3.Dot(vector, AxisY), Vector3.Dot(vector, AxisZ));

    /// <summary>The frame vector with the given components along this primitive's axes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 FromLocal(Vector3 local) => AxisX * local.X + AxisY * local.Y + AxisZ * local.Z;
}

/// <summary>
/// How two primitives stand to each other: the gap between their surfaces (negative when they overlap, by the overlap's depth), the unit direction from the
/// first toward the second, and the point of each surface nearest the other.
/// </summary>
internal struct Separation
{
    public float Distance;
    public Vector3 Normal;
    public Vector3 PointA, PointB;

    public readonly Separation Flipped() => new() { Distance = Distance, Normal = -Normal, PointA = PointB, PointB = PointA };
}

/// <summary>Where and when two shapes touch during a swept test, in the frame in which the first shape rests.</summary>
internal struct SweepHit
{
    /// <summary>The fraction of the tick at which they touch; zero when they already overlap or touch at its start.</summary>
    public float Time;

    /// <summary>The unit direction from the first shape toward the second at the contact.</summary>
    public Vector3 Normal;

    /// <summary>The contact point.</summary>
    public Vector3 Point;

    /// <summary>How far they overlap at the start of the tick; zero for a hit in motion.</summary>
    public float Depth;
}

/// <summary>
/// Which of two hits a search keeps: the earlier one; at the same time the deeper one; and at the same time and depth the one with the lower entry index.
/// The last rule makes the choice independent of the order in which the index visits its items, so a search over the same entries always keeps the same hit.
/// </summary>
internal static class HitOrder
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsBetter(in SweepHit candidate, int candidateEntry, in SweepHit best, int bestEntry) =>
        IsBetter(candidate.Time, candidate.Depth, candidateEntry, best.Time, best.Depth, bestEntry);

    /// <summary>As the hits of a cast are ordered, whose times are fractions of a leg in doubles.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsBetter(double candidateTime, float candidateDepth, int candidateEntry, double bestTime, float bestDepth, int bestEntry) =>
        candidateTime < bestTime || (candidateTime == bestTime && (candidateDepth > bestDepth || (candidateDepth == bestDepth && candidateEntry < bestEntry)));
}

/// <summary>
/// Distances between primitives and swept tests of one primitive against another. A sphere is a point with a radius, a capsule a segment
/// with a radius and a box has none, so every distance is the distance between two of point, segment and box, less the radii. Those distances are exact,
/// except between two boxes, which are tested along their separating axes. <see cref="HullMath"/> measures the pairs with a convex hull in them.
/// </summary>
internal static class PrimitiveMath
{
    /// <summary>The most steps a swept test advances before it reports a hit where it stands.</summary>
    internal const int MaxAdvanceSteps = 32;

    private const float Epsilon = 1e-9f;

    /// <summary>How far from square to a direction, as a cosine, an edge or a capsule still counts as square to it, so it offers its whole length.</summary>
    internal const float FeatureSlack = 1e-3f;

    /// <summary>
    /// How close, as a fraction of a segment's length, a point or segment comes to it before they count as meeting. Rounding leaves meeting cores a hair
    /// apart, and the direction across that hair is noise.
    /// </summary>
    internal const float MeetSlack = 1e-5f;

    /// <summary>
    /// How close two surfaces must come to count as touching: 1 cm, or 0.1% of the smaller primitive, whichever is larger, and never less
    /// than float precision allows at the primitives' distance from the frame's origin.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Tolerance(in WorldPrimitive a, in WorldPrimitive b)
    {
        float smaller = MathF.Min(a.BoundRadius, b.BoundRadius);
        float reach = MathF.Max(a.Centre.Length() + a.BoundRadius, b.Centre.Length() + b.BoundRadius);
        return MathF.Max(MathF.Max(0.01f, 0.001f * smaller), 4e-7f * reach);
    }

    /// <summary>The separation of <paramref name="a"/> and <paramref name="b"/> as they stand. Two boxes are not supported here; see <see cref="SweepBoxes"/>.</summary>
    internal static Separation Measure(in WorldPrimitive a, in WorldPrimitive b)
    {
        if (a.Kind == PrimitiveKind.Hull || b.Kind == PrimitiveKind.Hull)
        {
            TryMeasureHull(a, b, Tolerance(a, b), Approach.Any, out Separation separation);
            return separation;
        }

        Separation core;
        switch (a.Kind, b.Kind)
        {
            case (PrimitiveKind.Sphere, PrimitiveKind.Sphere):
                core = PointPoint(a.Centre, b.Centre);
                break;
            case (PrimitiveKind.Sphere, PrimitiveKind.Capsule):
                core = PointSegment(a.Centre, b.Centre - b.HalfSegment, b.Centre + b.HalfSegment);
                break;
            case (PrimitiveKind.Capsule, PrimitiveKind.Sphere):
                core = PointSegment(b.Centre, a.Centre - a.HalfSegment, a.Centre + a.HalfSegment).Flipped();
                break;
            case (PrimitiveKind.Sphere, PrimitiveKind.Box):
                core = PointBox(a.Centre, b);
                break;
            case (PrimitiveKind.Box, PrimitiveKind.Sphere):
                core = PointBox(b.Centre, a).Flipped();
                break;
            case (PrimitiveKind.Capsule, PrimitiveKind.Capsule):
                core = SegmentSegment(a.Centre - a.HalfSegment, a.Centre + a.HalfSegment, b.Centre - b.HalfSegment, b.Centre + b.HalfSegment);
                break;
            case (PrimitiveKind.Capsule, PrimitiveKind.Box):
                core = SegmentBox(a.Centre - a.HalfSegment, a.Centre + a.HalfSegment, b);
                break;
            case (PrimitiveKind.Box, PrimitiveKind.Capsule):
                core = SegmentBox(b.Centre - b.HalfSegment, b.Centre + b.HalfSegment, a).Flipped();
                break;
            default:
                throw new NotSupportedException("Two boxes are measured by SweepBoxes.");
        }

        AddRadii(a, b, ref core);
        return core;
    }

    /// <summary>
    /// As <see cref="Measure"/>, but false as soon as it is certain that <paramref name="b"/>, moving by <paramref name="motion"/> while <paramref name="a"/>
    /// rests, comes no nearer than <paramref name="reach"/> before <paramref name="latest"/>. Only a pair with a hull is ever given up early.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryMeasure(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, float reach, float tolerance, out Separation separation)
    {
        if (a.Kind == PrimitiveKind.Hull || b.Kind == PrimitiveKind.Hull)
            return TryMeasureHull(a, b, tolerance, new Approach(motion, latest, reach + a.Radius + b.Radius), out separation);
        separation = Measure(a, b);
        return true;
    }

    private static bool TryMeasureHull(in WorldPrimitive a, in WorldPrimitive b, float tolerance, in Approach approach, out Separation separation)
    {
        if (!HullMath.TryMeasure(a, b, tolerance, approach, out separation)) return false;
        AddRadii(a, b, ref separation);
        return true;
    }

    /// <summary>Turns the separation of two cores into that of the surfaces around them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRadii(in WorldPrimitive a, in WorldPrimitive b, ref Separation core)
    {
        core.Distance -= a.Radius + b.Radius;
        core.PointA += core.Normal * a.Radius;
        core.PointB -= core.Normal * b.Radius;
    }

    /// <summary>
    /// Whether <paramref name="b"/>, moving by <paramref name="motion"/> over the tick while <paramref name="a"/> rests, touches it at or before
    /// <paramref name="latest"/>, and where. Primitives that overlap at the start by more than the tolerance always hit, at time zero with their depth. Ones
    /// that merely touch at the start hit only if they are closing, so a pair that has just bounced apart is not hit again.
    /// </summary>
    internal static bool Sweep(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, out SweepHit hit) => Sweep(a, b, motion, latest, 0, out hit, out _);

    /// <summary>As the sweep above, and says whether the two are within the touching tolerance, or <paramref name="reach"/> if that is more, at the start.</summary>
    internal static bool Sweep(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, float reach, out SweepHit hit, out bool near)
    {
        float tolerance = Tolerance(a, b);
        reach = MathF.Max(reach, tolerance);
        if (a.Kind == PrimitiveKind.Box && b.Kind == PrimitiveKind.Box) return SweepBoxes(a, b, motion, latest, tolerance, reach, out hit, out near);

        if (!Approaches(a, b, motion, latest, reach, tolerance, out hit, out _, out near)) return false;
        WorldPrimitive then = b;
        then.Centre += motion * hit.Time;
        hit.Point = ContactPoint(a, then, hit.Normal);
        return true;
    }

    /// <summary>
    /// The sweep of a pair that is not two boxes, whose hit still lacks the contact point. <paramref name="separation"/> is how the two stand when they touch, or
    /// at the start if they do not touch but are near.
    /// </summary>
    internal static bool Approaches(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, float reach, float tolerance, out SweepHit hit, out Separation separation,
        out bool near)
    {
        // The first look goes as far as nearness does; after it only touching counts.
        (hit, near) = (default, false);
        if (!TryMeasure(a, b, motion, latest, reach, tolerance, out separation)) return false;

        near = separation.Distance <= reach;
        float closing = -Vector3.Dot(motion, separation.Normal);
        if (separation.Distance <= tolerance)
        {
            if (separation.Distance >= -tolerance && closing <= 0) return false;
            hit = new SweepHit { Time = 0, Normal = separation.Normal, Depth = MathF.Max(-separation.Distance, 0) };
            return true;
        }

        // Conservative advancement: two convex shapes cannot meet before the gap is closed along the direction between their nearest points.
        WorldPrimitive moved = b;
        Separation ahead = separation;
        float time = 0;
        for (int step = 0; step < MaxAdvanceSteps && closing > 0; step++)
        {
            time += ahead.Distance / closing;
            if (!(time <= latest)) return false;
            moved.Centre = b.Centre + motion * time;
            if (!TryMeasure(a, moved, motion, latest - time, tolerance, tolerance, out ahead)) return false;
            if (ahead.Distance <= tolerance) break;
            closing = -Vector3.Dot(motion, ahead.Normal);
        }

        if (ahead.Distance > tolerance && closing <= 0) return false;

        // Out of steps while still closing: report the hit here, never a miss, so nothing tunnels.
        separation = ahead;
        hit = new SweepHit { Time = time, Normal = ahead.Normal };
        return true;
    }

    /// <summary>The distance from <paramref name="point"/> to the surface of <paramref name="primitive"/>, zero inside it.</summary>
    internal static float DistanceToPoint(Vector3 point, in WorldPrimitive primitive)
    {
        if (primitive.Kind == PrimitiveKind.Hull)
        {
            HullMath.PointHull(point, primitive, Approach.Any, out Separation separation);
            return MathF.Max(separation.Distance, 0);
        }

        Separation core = primitive.Kind switch
        {
            PrimitiveKind.Sphere => PointPoint(point, primitive.Centre),
            PrimitiveKind.Capsule => PointSegment(point, primitive.Centre - primitive.HalfSegment, primitive.Centre + primitive.HalfSegment),
            _ => PointBox(point, primitive),
        };
        return MathF.Max(core.Distance - primitive.Radius, 0);
    }

    internal static Separation PointPoint(Vector3 a, Vector3 b)
    {
        Vector3 delta = b - a;
        if (InFloatRange(delta))
        {
            float length = delta.Length();
            return new Separation { Distance = length, Normal = length > Epsilon ? delta / length : Vector3.UnitX, PointA = a, PointB = b };
        }

        double lengthD = LengthD(delta);
        return new Separation { Distance = (float)lengthD, Normal = lengthD > Epsilon ? Divide(delta, lengthD) : Vector3.UnitX, PointA = a, PointB = b };
    }

    internal static Separation PointSegment(Vector3 point, Vector3 from, Vector3 to)
    {
        Vector3 along = to - from;
        double lengthSquared = LengthSquaredD(along);
        double t = lengthSquared > Epsilon ? Math.Clamp(DotD(point - from, along) / lengthSquared, 0, 1) : 0;
        Separation result = PointPoint(point, from + along * (float)t);
        // A point on the segment has no direction to it; the way out is square to the segment, never along it.
        if (lengthSquared > Epsilon && result.Distance <= MeetSlack * Math.Max(1, Math.Sqrt(lengthSquared))) result.Normal = SquareTo(along);
        return result;
    }

    /// <summary>A unit vector square to <paramref name="direction"/>, the same for the same direction: across it from its smallest component's axis.</summary>
    internal static Vector3 SquareTo(Vector3 direction)
    {
        Vector3 size = Vector3.Abs(direction);
        Vector3 axis = size.X <= size.Y && size.X <= size.Z ? Vector3.UnitX : size.Y <= size.Z ? Vector3.UnitY : Vector3.UnitZ;
        Vector3 cross = Vector3.Cross(direction, axis);
        return Divide(cross, LengthD(cross));
    }

    /// <summary>The nearest points of segments <paramref name="a0"/>–<paramref name="a1"/> and <paramref name="b0"/>–<paramref name="b1"/>.</summary>
    internal static Separation SegmentSegment(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
    {
        Vector3 d1 = a1 - a0, d2 = b1 - b0, r = a0 - b0;
        double a = LengthSquaredD(d1), e = LengthSquaredD(d2), f = DotD(d2, r);
        double s, t;
        if (a <= Epsilon && e <= Epsilon)
        {
            s = t = 0;
        }
        else if (a <= Epsilon)
        {
            s = 0;
            t = Math.Clamp(f / e, 0, 1);
        }
        else
        {
            double c = DotD(d1, r);
            if (e <= Epsilon)
            {
                t = 0;
                s = Math.Clamp(-c / a, 0, 1);
            }
            else
            {
                double b = DotD(d1, d2);
                double denominator = a * e - b * b;
                s = denominator > Epsilon * a * e ? Math.Clamp((b * f - c * e) / denominator, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0)
                {
                    t = 0;
                    s = Math.Clamp(-c / a, 0, 1);
                }
                else if (t > 1)
                {
                    t = 1;
                    s = Math.Clamp((b - c) / a, 0, 1);
                }
            }
        }

        Vector3 onA = a0 + d1 * (float)s, onB = b0 + d2 * (float)t;
        Separation result = PointPoint(onA, onB);
        if (result.Distance <= MeetSlack * Math.Max(1, Math.Sqrt(Math.Max(a, e))))
        {
            // Crossing segments have no direction between them: use the one square to both. Segments along one line have none either, and the cross
            // product of nearly parallel ones is rounding; the way out of them is square to their line, never along it.
            (double cx, double cy, double cz) = CrossD(d1, d2);
            double length = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (length > FeatureSlack * Math.Sqrt(a * e)) result.Normal = new Vector3((float)(cx / length), (float)(cy / length), (float)(cz / length));
            else if (a > Epsilon || e > Epsilon) result.Normal = SquareTo(a >= e ? d1 : d2);
        }

        return result;
    }

    /// <summary>
    /// The nearest point of <paramref name="box"/> to <paramref name="point"/>. For a point inside, the distance is minus its depth below the nearest face and
    /// the normal points from that face inward, so moving the point against the normal takes it out.
    /// </summary>
    internal static Separation PointBox(Vector3 point, in WorldPrimitive box)
    {
        Vector3 local = box.ToLocal(point - box.Centre);
        Vector3 clamped = Vector3.Clamp(local, -box.HalfExtents, box.HalfExtents);
        if (clamped != local) return OutsideBox(point, local, clamped, box);

        Vector3 room = box.HalfExtents - Vector3.Abs(local);
        Vector3 axis;
        float depth, sign;
        if (room.X <= room.Y && room.X <= room.Z)
        {
            (axis, depth, sign) = (box.AxisX, room.X, local.X < 0 ? -1 : 1);
        }
        else if (room.Y <= room.Z)
        {
            (axis, depth, sign) = (box.AxisY, room.Y, local.Y < 0 ? -1 : 1);
        }
        else
        {
            (axis, depth, sign) = (box.AxisZ, room.Z, local.Z < 0 ? -1 : 1);
        }

        return new Separation { Distance = -depth, Normal = axis * -sign, PointA = point, PointB = point + axis * (sign * depth) };
    }

    /// <summary>
    /// The separation of a point outside a box from it, measured in the box's frame. There the gap is exactly zero along every axis on which the point lies
    /// within the box, so near a face the normal is the face's own axis; a difference of world positions would leave rounding noise in those components,
    /// and a point that has just come to rest on the face would get a normal in a random direction.
    /// </summary>
    private static Separation OutsideBox(Vector3 point, Vector3 local, Vector3 clamped, in WorldPrimitive box)
    {
        Vector3 gap = clamped - local;
        if (InFloatRange(gap))
        {
            float distance = gap.Length();
            return new Separation { Distance = distance, Normal = box.FromLocal(gap / distance), PointA = point, PointB = box.Centre + box.FromLocal(clamped) };
        }

        double distanceD = LengthD(gap);
        Vector3 localNormal = distanceD > 0 ? Divide(gap, distanceD) : Vector3.UnitX;
        return new Separation { Distance = (float)distanceD, Normal = box.FromLocal(localNormal), PointA = point, PointB = box.Centre + box.FromLocal(clamped) };
    }

    /// <summary>
    /// The nearest points of segment <paramref name="from"/>–<paramref name="to"/> and <paramref name="box"/>. The squared distance from a point of the
    /// segment to the box is convex along the segment and quadratic between the places where the segment crosses a face plane, so its minimum is found
    /// exactly from the slope at those places.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Separation SegmentBox(Vector3 from, Vector3 to, in WorldPrimitive box)
    {
        Vector3 start = box.ToLocal(from - box.Centre);
        Vector3 along = box.ToLocal(to - from);
        Vector3 half = box.HalfExtents;

        Span<float> times = stackalloc float[8];
        int count = 0;
        times[count++] = 0;
        AddCrossings(times, ref count, start.X, along.X, half.X);
        AddCrossings(times, ref count, start.Y, along.Y, half.Y);
        AddCrossings(times, ref count, start.Z, along.Z, half.Z);
        times[count++] = 1;
        times[..count].Sort();

        float t = 1;
        float previousTime = 0, previousSlope = Slope(start, along, half, 0);
        if (previousSlope >= 0)
        {
            t = 0;
        }
        else
        {
            for (int index = 1; index < count; index++)
            {
                float time = times[index];
                float slope = Slope(start, along, half, time);
                if (slope >= 0)
                {
                    t = slope > previousSlope ? previousTime + (time - previousTime) * (-previousSlope / (slope - previousSlope)) : previousTime;
                    break;
                }

                (previousTime, previousSlope) = (time, slope);
            }
        }

        Vector3 local = start + along * t;
        Vector3 clamped = Vector3.Clamp(local, -half, half);
        Vector3 onSegment = from + (to - from) * t;
        if ((local - clamped).LengthSquared() > Epsilon) return OutsideBox(onSegment, local, clamped, box);

        return SegmentInBox(from, to, box, t);
    }

    /// <summary>
    /// The overlap of a segment that reaches into <paramref name="box"/>. The shortest move that frees it is along one of the separating axes of a segment and
    /// a box, the box's three axes and the segment's direction crossed with each, so the axis of least overlap gives the depth and the normal. The point on
    /// the segment is the end of its part inside the box that reaches farthest along the normal, or that part's middle when the normal is square to it.
    /// </summary>
    private static Separation SegmentInBox(Vector3 from, Vector3 to, in WorldPrimitive box, float nearest)
    {
        Vector3 halfSegment = (to - from) * 0.5f;
        Vector3 between = box.Centre - (from + halfSegment);
        float length = halfSegment.Length();
        Vector3 direction = length > Epsilon ? halfSegment / length : Vector3.Zero;

        float depth = float.PositiveInfinity;
        Vector3 normal = box.AxisX;
        for (int index = 0; index < 6; index++)
        {
            Vector3 axis = index switch
            {
                0 => box.AxisX,
                1 => box.AxisY,
                2 => box.AxisZ,
                3 => Vector3.Cross(direction, box.AxisX),
                4 => Vector3.Cross(direction, box.AxisY),
                _ => Vector3.Cross(direction, box.AxisZ),
            };

            if (index >= 3)
            {
                float axisLength = axis.Length();
                if (axisLength < 1e-4f) continue;
                axis /= axisLength;
            }

            float offset = Vector3.Dot(between, axis);
            float overlap = MathF.Abs(Vector3.Dot(halfSegment, axis)) + ProjectedRadius(box, axis) - MathF.Abs(offset);
            if (overlap < depth) (depth, normal) = (overlap, offset < 0 ? -axis : axis);
        }

        Vector3 start = box.ToLocal(from - box.Centre), along = box.ToLocal(to - from);
        float enter = 0, leave = 1;
        ClipToSlab(start.X, along.X, box.HalfExtents.X, ref enter, ref leave);
        ClipToSlab(start.Y, along.Y, box.HalfExtents.Y, ref enter, ref leave);
        ClipToSlab(start.Z, along.Z, box.HalfExtents.Z, ref enter, ref leave);
        if (leave < enter) enter = leave = nearest;
        float reach = Vector3.Dot(to - from, normal) * (leave - enter);
        float at = MathF.Abs(reach) <= 1e-4f * MathF.Max(length, 1) ? (enter + leave) * 0.5f : reach > 0 ? leave : enter;

        Vector3 onSegment = from + (to - from) * at;
        depth = MathF.Max(depth, 0);
        return new Separation { Distance = -depth, Normal = normal, PointA = onSegment, PointB = onSegment - normal * depth };
    }

    private static void AddCrossings(Span<float> times, ref int count, float start, float along, float half)
    {
        if (MathF.Abs(along) <= Epsilon) return;
        float first = (-half - start) / along, second = (half - start) / along;
        if (first > 0 && first < 1) times[count++] = first;
        if (second > 0 && second < 1) times[count++] = second;
    }

    /// <summary>Half the slope, at <paramref name="time"/> along the segment, of the squared distance from the segment to the box.</summary>
    private static float Slope(Vector3 start, Vector3 along, Vector3 half, float time)
    {
        Vector3 local = start + along * time;
        return Vector3.Dot(local - Vector3.Clamp(local, -half, half), along);
    }

    private static void ClipToSlab(float start, float along, float half, ref float enter, ref float leave)
    {
        if (MathF.Abs(along) <= Epsilon)
        {
            if (MathF.Abs(start) > half) leave = -1;
            return;
        }

        float first = (-half - start) / along, second = (half - start) / along;
        enter = MathF.Max(enter, MathF.Min(first, second));
        leave = MathF.Min(leave, MathF.Max(first, second));
    }

    /// <summary>
    /// The swept test of two boxes. Their projections on each of the fifteen separating axes move at a constant rate, so the moment the last axis stops
    /// separating them is the exact time of impact, and that axis is the contact normal.
    /// </summary>
    internal static bool SweepBoxes(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, float tolerance, out SweepHit hit) =>
        SweepBoxes(a, b, motion, latest, tolerance, tolerance, out hit, out _);

    /// <summary>As the sweep above, and says whether no separating axis keeps the two farther apart than <paramref name="reach"/> at the start.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool SweepBoxes(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, float tolerance, float reach, out SweepHit hit, out bool near)
    {
        hit = default;
        near = true;
        bool apart = false;
        Vector3 between = b.Centre - a.Centre;
        Span<Vector3> axesA = [a.AxisX, a.AxisY, a.AxisZ];
        Span<Vector3> axesB = [b.AxisX, b.AxisY, b.AxisZ];

        float enter = float.NegativeInfinity, leave = float.PositiveInfinity;
        Vector3 enterAxis = default;
        float shallowest = float.PositiveInfinity, shallowestEdge = float.PositiveInfinity;
        Vector3 shallowestAxis = default, shallowestEdgeAxis = default;

        for (int index = 0; index < 15; index++)
        {
            Vector3 axis;
            if (index < 3) axis = axesA[index];
            else if (index < 6) axis = axesB[index - 3];
            else
            {
                axis = Vector3.Cross(axesA[(index - 6) / 3], axesB[(index - 6) % 3]);
                float length = axis.Length();
                if (length < 1e-4f) continue;
                axis /= length;
            }

            float extent = ProjectedRadius(a, axis) + ProjectedRadius(b, axis);
            float offset = Vector3.Dot(between, axis);
            float speed = Vector3.Dot(motion, axis);
            float depth = extent - MathF.Abs(offset);
            Vector3 toward = offset < 0 ? -axis : axis;
            near &= depth >= -reach;
            if (apart)
            {
                if (near) continue;
                return false;
            }

            if (index < 6)
            {
                if (depth < shallowest) (shallowest, shallowestAxis) = (depth, toward);
            }
            else if (depth < shallowestEdge)
            {
                (shallowestEdge, shallowestEdgeAxis) = (depth, toward);
            }

            if (MathF.Abs(speed) <= Epsilon)
            {
                apart = depth < 0;
            }
            else
            {
                float first = (-extent - offset) / speed, second = (extent - offset) / speed;
                if (first > second) (first, second) = (second, first);
                if (first > enter) (enter, enterAxis) = (first, toward);
                leave = MathF.Min(leave, second);
                apart = enter > leave;
            }

            if (apart && !near) return false;
        }

        if (apart) return false;

        if (shallowest >= 0 && shallowestEdge >= 0)
        {
            // Overlapping, or touching, at the start. An edge axis wins only when it is clearly shallower than every face axis, so resting faces do not flip
            // to an edge direction.
            if (shallowestEdge < shallowest * 0.95f - 1e-4f) (shallowest, shallowestAxis) = (shallowestEdge, shallowestEdgeAxis);
            if (shallowest <= tolerance && -Vector3.Dot(motion, shallowestAxis) <= 0) return false;
            hit = new SweepHit { Time = 0, Normal = shallowestAxis, Depth = shallowest, Point = ContactPoint(a, b, shallowestAxis) };
            return true;
        }

        if (!(enter <= latest) || leave < 0 || enter < 0) return false;
        WorldPrimitive moved = b;
        moved.Centre = b.Centre + motion * enter;
        hit = new SweepHit { Time = enter, Normal = enterAxis, Point = ContactPoint(a, moved, enterAxis) };
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float ProjectedRadius(in WorldPrimitive box, Vector3 axis) =>
        MathF.Abs(Vector3.Dot(box.AxisX, axis)) * box.HalfExtents.X + MathF.Abs(Vector3.Dot(box.AxisY, axis)) * box.HalfExtents.Y + MathF.Abs(Vector3.Dot(box.AxisZ, axis)) * box.HalfExtents.Z;

    /// <summary>
    /// The point of a contact between <paramref name="a"/> and <paramref name="b"/> along <paramref name="normal"/>, from <paramref name="a"/> toward
    /// <paramref name="b"/>: in the middle of the place where their nearest features meet, halfway between their surfaces. Each primitive offers the part of
    /// its surface that reaches farthest toward the other, a point, a segment or a box face, and the smaller is clipped to the larger. So a face or a capsule
    /// lying flat on another body gives the middle of the patch they share, and the response turns neither body when the hit is square.
    /// </summary>
    internal static Vector3 ContactPoint(in WorldPrimitive a, in WorldPrimitive b, Vector3 normal) =>
        a.Kind == PrimitiveKind.Hull || b.Kind == PrimitiveKind.Hull ? HullContactPoint(a, b, normal) : SimpleContactPoint(a, b, normal);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector3 SimpleContactPoint(in WorldPrimitive a, in WorldPrimitive b, Vector3 normal) =>
        ContactPoint(a, b, normal, stackalloc Vector3[4], stackalloc Vector3[4]);

    /// <summary>With room for the faces of a hull, which only a pair with one pays for.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector3 HullContactPoint(in WorldPrimitive a, in WorldPrimitive b, Vector3 normal) =>
        ContactPoint(a, b, normal, stackalloc Vector3[HullData.MaxPoints], stackalloc Vector3[HullData.MaxPoints]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 ContactPoint(in WorldPrimitive a, in WorldPrimitive b, Vector3 normal, Span<Vector3> featureA, Span<Vector3> featureB)
    {
        int countA = Feature(a, normal, featureA), countB = Feature(b, -normal, featureB);
        Vector3 point = Meeting(featureA[..countA], featureB[..countB]);
        float middle = (Vector3.Dot(featureA[0], normal) + Vector3.Dot(featureB[0], normal)) * 0.5f;
        return point + normal * (middle - Vector3.Dot(point, normal));
    }

    /// <summary>
    /// The points of <paramref name="primitive"/>'s surface that reach farthest along <paramref name="direction"/>: one point, the two ends of a capsule lying
    /// square to it, or the corners of a box's or hull's edge or face, a face's in order around it.
    /// </summary>
    private static int Feature(in WorldPrimitive primitive, Vector3 direction, Span<Vector3> points)
    {
        if (primitive.Kind == PrimitiveKind.Hull) return HullMath.Feature(primitive, direction, points);
        if (primitive.Kind == PrimitiveKind.Box) return SupportCorners(primitive, direction, points);

        Vector3 lifted = primitive.Centre + direction * primitive.Radius;
        float along = Vector3.Dot(primitive.AxisY, direction);
        if (primitive.Kind == PrimitiveKind.Sphere || primitive.HalfLength <= Epsilon)
        {
            points[0] = lifted;
            return 1;
        }

        if (MathF.Abs(along) <= FeatureSlack)
        {
            points[0] = lifted - primitive.HalfSegment;
            points[1] = lifted + primitive.HalfSegment;
            return 2;
        }

        points[0] = along < 0 ? lifted - primitive.HalfSegment : lifted + primitive.HalfSegment;
        return 1;
    }

    /// <summary>
    /// Where two features meet, seen along the normal; the caller sets the distance along it. A point meets the other feature at itself, two points halfway
    /// between them, crossing edges where they cross, parallel ones in the middle of their overlap, and a segment or face clipped to a face in the middle of
    /// what remains.
    /// </summary>
    private static Vector3 Meeting(ReadOnlySpan<Vector3> a, ReadOnlySpan<Vector3> b)
    {
        if (a.Length == 1 && b.Length == 1) return (a[0] + b[0]) * 0.5f;
        if (a.Length == 1) return a[0];
        if (b.Length == 1) return b[0];
        if (a.Length == 2 && b.Length == 2) return EdgesMeeting(a[0], a[1], b[0], b[1]);
        if (a.Length == 2) return ClipSegment(a[0], a[1], b, out Vector3 onB) ? onB : Average(a);
        if (b.Length == 2) return ClipSegment(b[0], b[1], a, out Vector3 onA) ? onA : Average(b);
        return ClipFace(a, b, out Vector3 inBoth) ? inBoth : (Average(a) + Average(b)) * 0.5f;
    }

    /// <summary>Two edges lying in parallel planes: where they cross, or, when they are parallel themselves, the middle of the part both cover.</summary>
    private static Vector3 EdgesMeeting(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
    {
        Vector3 alongA = a1 - a0, alongB = b1 - b0;
        double lengthA = LengthD(alongA), lengthB = LengthD(alongB);
        (double cx, double cy, double cz) = CrossD(alongA, alongB);
        if (lengthA > Epsilon && Math.Sqrt(cx * cx + cy * cy + cz * cz) <= FeatureSlack * lengthA * lengthB)
        {
            Vector3 direction = Divide(alongA, lengthA);
            float atB0 = Vector3.Dot(b0 - a0, direction), atB1 = Vector3.Dot(b1 - a0, direction);
            float low = MathF.Max(0, MathF.Min(atB0, atB1)), high = MathF.Min((float)lengthA, MathF.Max(atB0, atB1));
            if (low <= high)
            {
                float middle = (low + high) * 0.5f;
                return (a0 + direction * middle + b0 + direction * (middle - atB0)) * 0.5f;
            }
        }

        Separation nearest = SegmentSegment(a0, a1, b0, b1);
        return (nearest.PointA + nearest.PointB) * 0.5f;
    }

    /// <summary>The middle of the part of segment <paramref name="from"/>–<paramref name="to"/> that lies over <paramref name="face"/>, seen square to it.</summary>
    private static bool ClipSegment(Vector3 from, Vector3 to, ReadOnlySpan<Vector3> face, out Vector3 middle)
    {
        Vector3 centre = Average(face);
        float enter = 0, leave = 1;
        for (int index = 0; index < face.Length; index++)
        {
            Vector3 corner = face[index], inward = Inward(corner, face[(index + 1) % face.Length], centre);
            float atFrom = Vector3.Dot(from - corner, inward), atTo = Vector3.Dot(to - corner, inward);
            if (atFrom < 0 && atTo < 0)
            {
                middle = default;
                return false;
            }

            if (atFrom < 0) enter = MathF.Max(enter, atFrom / (atFrom - atTo));
            else if (atTo < 0) leave = MathF.Min(leave, atFrom / (atFrom - atTo));
        }

        middle = from + (to - from) * ((enter + leave) * 0.5f);
        return enter <= leave;
    }

    /// <summary>The middle of the part of face <paramref name="clipped"/> that lies over face <paramref name="face"/>, seen square to them.</summary>
    private static bool ClipFace(ReadOnlySpan<Vector3> clipped, ReadOnlySpan<Vector3> face, out Vector3 middle)
    {
        // Each edge of the face adds at most one corner to the part that remains; the rest is room for corners that rounding puts on both sides of an edge.
        int room = 2 * (clipped.Length + face.Length);
        Span<Vector3> polygon = stackalloc Vector3[room], next = stackalloc Vector3[room];
        clipped.CopyTo(polygon);
        int count = clipped.Length;
        Vector3 centre = Average(face);
        for (int edge = 0; edge < face.Length && count > 0; edge++)
        {
            Vector3 corner = face[edge], inward = Inward(corner, face[(edge + 1) % face.Length], centre);
            int kept = 0;
            for (int index = 0; index < count; index++)
            {
                Vector3 current = polygon[index], following = polygon[(index + 1) % count];
                float atCurrent = Vector3.Dot(current - corner, inward), atFollowing = Vector3.Dot(following - corner, inward);
                if (atCurrent >= 0) next[kept++] = current;
                // A crossing only where the edge runs strictly from one side to the other: a corner on the clipping line is kept once, not twice.
                if ((atCurrent > 0 && atFollowing < 0) || (atCurrent < 0 && atFollowing > 0))
                    next[kept++] = current + (following - current) * (atCurrent / (atCurrent - atFollowing));
            }

            next[..kept].CopyTo(polygon);
            count = kept;
        }

        middle = count > 0 ? Centroid(polygon[..count]) : default;
        return count > 0;
    }

    /// <summary>
    /// The centre of area of a flat convex polygon, which corners a hair apart cannot pull aside as they would an average of the corners. A polygon with no
    /// area, a line or a point, gives the average of its corners.
    /// </summary>
    private static Vector3 Centroid(ReadOnlySpan<Vector3> polygon)
    {
        Vector3 total = Vector3.Zero;
        for (int index = 1; index + 1 < polygon.Length; index++) total += Vector3.Cross(polygon[index] - polygon[0], polygon[index + 1] - polygon[0]);
        float doubleArea = total.Length();
        if (doubleArea <= Epsilon) return Average(polygon);

        Vector3 up = total / doubleArea, sum = Vector3.Zero;
        float weights = 0;
        for (int index = 1; index + 1 < polygon.Length; index++)
        {
            float weight = Vector3.Dot(Vector3.Cross(polygon[index] - polygon[0], polygon[index + 1] - polygon[0]), up);
            sum += (polygon[0] + polygon[index] + polygon[index + 1]) * (weight / 3);
            weights += weight;
        }

        return sum / weights;
    }

    /// <summary>The direction square to edge <paramref name="from"/>–<paramref name="to"/>, in its face, toward the face's <paramref name="centre"/>.</summary>
    private static Vector3 Inward(Vector3 from, Vector3 to, Vector3 centre)
    {
        Vector3 edge = to - from, toCentre = centre - from;
        float lengthSquared = edge.LengthSquared();
        return lengthSquared > Epsilon ? toCentre - edge * (Vector3.Dot(toCentre, edge) / lengthSquared) : toCentre;
    }

    /// <summary>The corners of <paramref name="box"/> that reach farthest along <paramref name="direction"/>: one, two or four of them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SupportCorners(in WorldPrimitive box, Vector3 direction, Span<Vector3> corners)
    {
        Vector3 local = box.ToLocal(direction);
        float slack = FeatureSlack;
        Span<float> signsX = stackalloc float[2], signsY = stackalloc float[2], signsZ = stackalloc float[2];
        int countX = AxisSigns(local.X, slack, signsX), countY = AxisSigns(local.Y, slack, signsY), countZ = AxisSigns(local.Z, slack, signsZ);
        // A direction square to two axes at once names a face; three would name the whole box, which only a zero direction does.
        if (countX * countY * countZ > 4) (countX, countY, countZ) = (1, 1, 1);

        int count = 0;
        for (int x = 0; x < countX; x++)
            for (int y = 0; y < countY; y++)
                for (int z = 0; z < countZ; z++)
                    corners[count++] = box.Centre + box.FromLocal(new Vector3(signsX[x], signsY[y], signsZ[z]) * box.HalfExtents);

        // The loops give a face's corners as (−,−), (−,+), (+,−), (+,+); going around the face swaps the last two.
        if (count == 4) (corners[2], corners[3]) = (corners[3], corners[2]);
        return count;
    }

    /// <summary>The ends of one box axis that reach farthest along a direction: both when the direction is square to the axis, otherwise the one it points to.</summary>
    private static int AxisSigns(float component, float slack, Span<float> signs)
    {
        if (MathF.Abs(component) <= slack)
        {
            signs[0] = -1;
            signs[1] = 1;
            return 2;
        }

        signs[0] = component < 0 ? -1 : 1;
        return 1;
    }

    private static Vector3 Average(ReadOnlySpan<Vector3> points)
    {
        Vector3 sum = Vector3.Zero;
        foreach (Vector3 point in points) sum += point;
        return sum / points.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InFloatRange(Vector3 v)
    {
        Vector3 abs = Vector3.Abs(v);
        float max = MathF.Max(abs.X, MathF.Max(abs.Y, abs.Z));
        return max >= 1e-15f && max <= 1e15f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double LengthSquaredD(Vector3 v) => (double)v.X * v.X + (double)v.Y * v.Y + (double)v.Z * v.Z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double LengthD(Vector3 v) => Math.Sqrt(LengthSquaredD(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double DotD(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (double X, double Y, double Z) CrossD(Vector3 a, Vector3 b) =>
        ((double)a.Y * b.Z - (double)a.Z * b.Y, (double)a.Z * b.X - (double)a.X * b.Z, (double)a.X * b.Y - (double)a.Y * b.X);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 Divide(Vector3 v, double divisor) => new((float)(v.X / divisor), (float)(v.Y / divisor), (float)(v.Z / divisor));
}
