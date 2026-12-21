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
    };

    /// <summary>A sphere of <paramref name="radius"/> at <paramref name="centre"/>; with radius zero, a point.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldPrimitive Ball(Vector3 centre, float radius) => new() { Kind = PrimitiveKind.Sphere, Centre = centre, Radius = radius, BoundRadius = radius };

    /// <summary>The half of a capsule's segment that points along its axis.</summary>
    public readonly Vector3 HalfSegment => AxisY * HalfLength;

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
        candidate.Time < best.Time || (candidate.Time == best.Time && (candidate.Depth > best.Depth || (candidate.Depth == best.Depth && candidateEntry < bestEntry)));
}

/// <summary>
/// Distances between primitives and swept tests of one primitive against another (physics spec C7). A sphere is a point with a radius, a capsule a segment
/// with a radius and a box has none, so every distance is the distance between two of point, segment and box, less the radii. Those distances are exact,
/// except between two boxes, which are tested along their separating axes.
/// </summary>
internal static class PrimitiveMath
{
    /// <summary>The most steps a swept test advances before it reports a hit where it stands (physics spec O2).</summary>
    internal const int MaxAdvanceSteps = 32;

    private const float Epsilon = 1e-9f;

    /// <summary>
    /// How close two surfaces must come to count as touching (physics spec O2): 1 cm, or 0.1% of the smaller primitive, whichever is larger, and never less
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

        core.Distance -= a.Radius + b.Radius;
        core.PointA += core.Normal * a.Radius;
        core.PointB -= core.Normal * b.Radius;
        return core;
    }

    /// <summary>
    /// Whether <paramref name="b"/>, moving by <paramref name="motion"/> over the tick while <paramref name="a"/> rests, touches it at or before
    /// <paramref name="latest"/>, and where. Primitives that overlap at the start by more than the tolerance always hit, at time zero with their depth. Ones
    /// that merely touch at the start hit only if they are closing, so a pair that has just bounced apart is not hit again.
    /// </summary>
    internal static bool Sweep(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, out SweepHit hit)
    {
        float tolerance = Tolerance(a, b);
        if (a.Kind == PrimitiveKind.Box && b.Kind == PrimitiveKind.Box) return SweepBoxes(a, b, motion, latest, tolerance, out hit);

        Separation separation = Measure(a, b);
        float closing = -Vector3.Dot(motion, separation.Normal);
        if (separation.Distance <= tolerance)
        {
            if (separation.Distance >= -tolerance && closing <= 0)
            {
                hit = default;
                return false;
            }

            hit = new SweepHit { Time = 0, Normal = separation.Normal, Point = (separation.PointA + separation.PointB) * 0.5f, Depth = MathF.Max(-separation.Distance, 0) };
            return true;
        }

        // Conservative advancement: two convex shapes cannot meet before the gap is closed along the direction between their nearest points.
        WorldPrimitive moved = b;
        float time = 0;
        for (int step = 0; step < MaxAdvanceSteps && closing > 0; step++)
        {
            time += separation.Distance / closing;
            if (!(time <= latest))
            {
                hit = default;
                return false;
            }

            moved.Centre = b.Centre + motion * time;
            separation = Measure(a, moved);
            if (separation.Distance <= tolerance)
            {
                hit = new SweepHit { Time = time, Normal = separation.Normal, Point = (separation.PointA + separation.PointB) * 0.5f };
                return true;
            }

            closing = -Vector3.Dot(motion, separation.Normal);
        }

        if (closing <= 0)
        {
            hit = default;
            return false;
        }

        // Out of steps while still closing: report the hit here, never a miss, so nothing tunnels.
        hit = new SweepHit { Time = time, Normal = separation.Normal, Point = (separation.PointA + separation.PointB) * 0.5f };
        return true;
    }

    /// <summary>The distance from <paramref name="point"/> to the surface of <paramref name="primitive"/>, zero inside it.</summary>
    internal static float DistanceToPoint(Vector3 point, in WorldPrimitive primitive)
    {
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
        float length = delta.Length();
        return new Separation { Distance = length, Normal = length > Epsilon ? delta / length : Vector3.UnitX, PointA = a, PointB = b };
    }

    internal static Separation PointSegment(Vector3 point, Vector3 from, Vector3 to)
    {
        Vector3 along = to - from;
        float lengthSquared = along.LengthSquared();
        float t = lengthSquared > Epsilon ? Math.Clamp(Vector3.Dot(point - from, along) / lengthSquared, 0, 1) : 0;
        return PointPoint(point, from + along * t);
    }

    /// <summary>The nearest points of segments <paramref name="a0"/>–<paramref name="a1"/> and <paramref name="b0"/>–<paramref name="b1"/>.</summary>
    internal static Separation SegmentSegment(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
    {
        Vector3 d1 = a1 - a0, d2 = b1 - b0, r = a0 - b0;
        float a = d1.LengthSquared(), e = d2.LengthSquared(), f = Vector3.Dot(d2, r);
        float s, t;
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
            float c = Vector3.Dot(d1, r);
            if (e <= Epsilon)
            {
                t = 0;
                s = Math.Clamp(-c / a, 0, 1);
            }
            else
            {
                float b = Vector3.Dot(d1, d2);
                float denominator = a * e - b * b;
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

        Vector3 onA = a0 + d1 * s, onB = b0 + d2 * t;
        Separation result = PointPoint(onA, onB);
        if (result.Distance <= Epsilon)
        {
            // Crossing segments have no direction between them: use the one square to both.
            Vector3 cross = Vector3.Cross(d1, d2);
            float length = cross.Length();
            if (length > Epsilon) result.Normal = cross / length;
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
        if (clamped != local)
        {
            Vector3 nearest = box.Centre + box.FromLocal(clamped);
            return PointPoint(point, nearest);
        }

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
        if ((local - clamped).LengthSquared() > Epsilon) return PointPoint(onSegment, box.Centre + box.FromLocal(clamped));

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
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool SweepBoxes(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest, float tolerance, out SweepHit hit)
    {
        hit = default;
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

            float reach = ProjectedRadius(a, axis) + ProjectedRadius(b, axis);
            float offset = Vector3.Dot(between, axis);
            float speed = Vector3.Dot(motion, axis);
            float depth = reach - MathF.Abs(offset);
            Vector3 toward = offset < 0 ? -axis : axis;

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
                if (depth < 0) return false;
                continue;
            }

            float first = (-reach - offset) / speed, second = (reach - offset) / speed;
            if (first > second) (first, second) = (second, first);
            if (first > enter) (enter, enterAxis) = (first, toward);
            leave = MathF.Min(leave, second);
            if (enter > leave) return false;
        }

        if (shallowest >= 0 && shallowestEdge >= 0)
        {
            // Overlapping, or touching, at the start. An edge axis wins only when it is clearly shallower than every face axis, so resting faces do not flip
            // to an edge direction.
            if (shallowestEdge < shallowest * 0.95f - 1e-4f) (shallowest, shallowestAxis) = (shallowestEdge, shallowestEdgeAxis);
            if (shallowest <= tolerance && -Vector3.Dot(motion, shallowestAxis) <= 0) return false;
            hit = new SweepHit { Time = 0, Normal = shallowestAxis, Depth = shallowest, Point = BoxContact(a, b, shallowestAxis, shallowest) };
            return true;
        }

        if (!(enter <= latest) || leave < 0 || enter < 0) return false;
        WorldPrimitive moved = b;
        moved.Centre = b.Centre + motion * enter;
        hit = new SweepHit { Time = enter, Normal = enterAxis, Point = BoxContact(a, moved, enterAxis, 0) };
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ProjectedRadius(in WorldPrimitive box, Vector3 axis) =>
        MathF.Abs(Vector3.Dot(box.AxisX, axis)) * box.HalfExtents.X + MathF.Abs(Vector3.Dot(box.AxisY, axis)) * box.HalfExtents.Y + MathF.Abs(Vector3.Dot(box.AxisZ, axis)) * box.HalfExtents.Z;

    /// <summary>
    /// One point for the contact of two boxes that touch, or overlap by <paramref name="depth"/> along <paramref name="normal"/>: halfway between their
    /// surfaces. Each box offers the corners that reach farthest toward the other: one corner, an edge or a face. Two edges meet at their nearest points;
    /// otherwise the smaller feature, which reaches deepest into the other box, gives the point, moved back by half the depth; two faces give the middle of
    /// their centres, kept inside both boxes.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector3 BoxContact(in WorldPrimitive a, in WorldPrimitive b, Vector3 normal, float depth)
    {
        Span<Vector3> cornersA = stackalloc Vector3[4], cornersB = stackalloc Vector3[4];
        int countA = SupportCorners(a, normal, cornersA);
        int countB = SupportCorners(b, -normal, cornersB);
        if (countA == 2 && countB == 2)
        {
            Separation edges = SegmentSegment(cornersA[0], cornersA[1], cornersB[0], cornersB[1]);
            return (edges.PointA + edges.PointB) * 0.5f;
        }

        Vector3 centreA = Average(cornersA[..countA]), centreB = Average(cornersB[..countB]);
        if (countB < countA) return centreB + normal * (depth * 0.5f);
        if (countA < countB) return centreA - normal * (depth * 0.5f);
        return ClampToBox(ClampToBox((centreA + centreB) * 0.5f, a), b);
    }

    /// <summary>The corners of <paramref name="box"/> that reach farthest along <paramref name="direction"/>: one, two or four of them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SupportCorners(in WorldPrimitive box, Vector3 direction, Span<Vector3> corners)
    {
        Vector3 local = box.ToLocal(direction);
        float slack = 1e-3f;
        Span<float> signsX = stackalloc float[2], signsY = stackalloc float[2], signsZ = stackalloc float[2];
        int countX = AxisSigns(local.X, slack, signsX), countY = AxisSigns(local.Y, slack, signsY), countZ = AxisSigns(local.Z, slack, signsZ);
        // A direction square to two axes at once names a face; three would name the whole box, which only a zero direction does.
        if (countX * countY * countZ > 4) (countX, countY, countZ) = (1, 1, 1);

        int count = 0;
        for (int x = 0; x < countX; x++)
            for (int y = 0; y < countY; y++)
                for (int z = 0; z < countZ; z++)
                    corners[count++] = box.Centre + box.FromLocal(new Vector3(signsX[x], signsY[y], signsZ[z]) * box.HalfExtents);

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

    private static Vector3 ClampToBox(Vector3 point, in WorldPrimitive box) =>
        box.Centre + box.FromLocal(Vector3.Clamp(box.ToLocal(point - box.Centre), -box.HalfExtents, box.HalfExtents));
}
