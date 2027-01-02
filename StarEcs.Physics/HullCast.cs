using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Physics;

/// <summary>
/// The search of a ray without a radius through the primitives of one hull. It works in the hull's frame, so the ray is turned once and the primitives never.
/// It keeps the first hit; of those at the start, where several primitives may hold the ray, the deepest; and of equal ones the primitive with the lower index.
/// <para>
/// A box is where the ray is between all three pairs of its faces at once. That is worked out for eight boxes together and gives the hit on the surface itself.
/// A convex hull is where the ray is behind all its faces at once, worked out for eight faces together, if the ray meets the box around it at all.
/// Two cases are left to the swept test of a point, whose rules say what counts as touching: a start within the touching tolerance of a surface, where the
/// ray's direction decides, and a ray that comes within the tolerance of a box without reaching it.
/// </para>
/// </summary>
/// <param name="start">Where the ray starts, from the hull's origin.</param>
/// <param name="direction">The ray's unit direction.</param>
/// <param name="length">How far the ray goes, in metres.</param>
internal struct HullCast(Vector3 start, Vector3 direction, float length)
{
    /// <summary>The primitive hit, or -1.</summary>
    public int Piece = -1;

    /// <summary>How far along the ray the hit is, in metres.</summary>
    public float Along;

    /// <summary>How deep inside the primitive the ray starts.</summary>
    public float Depth;

    /// <summary>The unit direction from the ray into the surface.</summary>
    public Vector3 Normal;

    /// <summary>The contact point, from where the ray is at the hit. It is halfway to the nearest face when the ray starts inside.</summary>
    public Vector3 Point;

    /// <summary>Whether the swept test found the hit, which then gave the normal and the point too.</summary>
    private bool _swept;

    /// <summary>
    /// Where a point that starts at <paramref name="offset"/> from a resting shape's body and goes on by <paramref name="motion"/> first touches the shape, no
    /// later than <paramref name="latest"/> of that way. <paramref name="time"/> is the hit's time, in doubles.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Find(ShapeTable table, int id, Quaternion rotation, Vector3 offset, Vector3 motion, float latest, out SweepHit hit, out double time)
    {
        ref readonly ShapeData shape = ref table.Shapes[id];
        Quaternion back = Quaternion.Conjugate(rotation);
        float length = motion.Length();
        Vector3 direction = length > 0 ? motion / length : Vector3.UnitX;
        var cast = new HullCast(Vector3.Transform(offset, back), Vector3.Transform(direction, back), length);
        if (!cast.Find(table.PrimitivesOf(shape), table.Hulls[id], shape.BoundRadius, latest * length))
        {
            (hit, time) = (default, 0);
            return false;
        }

        time = length > 0 ? cast.Along / (double)length : 0;
        hit = new SweepHit { Time = (float)time, Depth = cast.Depth, Normal = Vector3.Transform(cast.Normal, rotation), Point = Vector3.Transform(cast.Point, rotation) };
        return true;
    }

    /// <summary>
    /// Finds the first primitive that the ray hits within <paramref name="latest"/> metres. <paramref name="pieces"/> and <paramref name="boxes"/> are the
    /// primitives of a shape of <paramref name="boundRadius"/>.
    /// </summary>
    public bool Find(ReadOnlySpan<PrimitiveData> pieces, HullBoxes boxes, float boundRadius, float latest)
    {
        // At least the swept test's own tolerance for any primitive of this shape, so whatever that test would count as touching reaches it.
        float tolerance = MathF.Max(0.01f, 8e-7f * boundRadius);
        FindStraight(pieces, boxes.Straight, tolerance, ref latest);
        FindTurned(pieces, boxes.Turned, tolerance, ref latest);
        FindConvex(pieces, boxes.Convex, tolerance, ref latest);
        foreach (int piece in boxes.Round)
            if (ShapeMath.MayTouch(pieces[piece].Centre - start, direction * -length, Share(latest), pieces[piece].BoundRadius))
                Sweep(pieces, piece, ref latest);

        if (Piece < 0) return false;
        if (_swept) return true;
        if (pieces[Piece].Kind == PrimitiveKind.Hull) DescribeConvex(pieces[Piece]);
        else DescribeBox(pieces[Piece]);
        return true;
    }

    private void FindStraight(ReadOnlySpan<PrimitiveData> pieces, ReadOnlySpan<BoxLanes> straight, float tolerance, ref float latest)
    {
        if (straight.IsEmpty) return;
        var ray = new RayLanes(Vector256.Create(Inverse(direction.X)), Vector256.Create(Inverse(direction.Y)), Vector256.Create(Inverse(direction.Z)), tolerance);
        Vector256<float> x = Vector256.Create(start.X), y = Vector256.Create(start.Y), z = Vector256.Create(start.Z);
        foreach (ref readonly BoxLanes boxes in straight) Test(pieces, boxes, x - boxes.CentreX, y - boxes.CentreY, z - boxes.CentreZ, ray, ref latest);
    }

    private void FindTurned(ReadOnlySpan<PrimitiveData> pieces, ReadOnlySpan<TurnedBoxLanes> turned, float tolerance, ref float latest)
    {
        if (turned.IsEmpty) return;
        Vector256<float> startX = Vector256.Create(start.X), startY = Vector256.Create(start.Y), startZ = Vector256.Create(start.Z);
        Vector256<float> wayX = Vector256.Create(direction.X), wayY = Vector256.Create(direction.Y), wayZ = Vector256.Create(direction.Z);
        foreach (ref readonly TurnedBoxLanes lanes in turned)
        {
            Vector256<float> x = startX - lanes.Boxes.CentreX, y = startY - lanes.Boxes.CentreY, z = startZ - lanes.Boxes.CentreZ;
            var ray = new RayLanes(Inverse(Dot(wayX, wayY, wayZ, lanes.XX, lanes.XY, lanes.XZ)), Inverse(Dot(wayX, wayY, wayZ, lanes.YX, lanes.YY, lanes.YZ)),
                Inverse(Dot(wayX, wayY, wayZ, lanes.ZX, lanes.ZY, lanes.ZZ)), tolerance);
            Test(pieces, lanes.Boxes, Dot(x, y, z, lanes.XX, lanes.XY, lanes.XZ), Dot(x, y, z, lanes.YX, lanes.YY, lanes.YZ), Dot(x, y, z, lanes.ZX, lanes.ZY, lanes.ZZ), ray, ref latest);
        }
    }

    private void FindConvex(ReadOnlySpan<PrimitiveData> pieces, ReadOnlySpan<BoxLanes> convex, float tolerance, ref float latest)
    {
        if (convex.IsEmpty) return;
        var ray = new RayLanes(Vector256.Create(Inverse(direction.X)), Vector256.Create(Inverse(direction.Y)), Vector256.Create(Inverse(direction.Z)), tolerance);
        Vector256<float> x = Vector256.Create(start.X), y = Vector256.Create(start.Y), z = Vector256.Create(start.Z);
        foreach (ref readonly BoxLanes boxes in convex)
        {
            // Where the ray is between the faces of every box, which is larger by the tolerance.
            Vector256<float> middleX = (boxes.CentreX - x) * ray.InverseX, middleY = (boxes.CentreY - y) * ray.InverseY, middleZ = (boxes.CentreZ - z) * ray.InverseZ;
            Vector256<float> halfX = boxes.HalfX * ray.PerMetreX + ray.SlackX, halfY = boxes.HalfY * ray.PerMetreY + ray.SlackY, halfZ = boxes.HalfZ * ray.PerMetreZ + ray.SlackZ;
            Vector256<float> touches = Vector256.Max(Vector256.Max(middleX - halfX, middleY - halfY), middleZ - halfZ);
            Vector256<float> parts = Vector256.Min(Vector256.Min(middleX + halfX, middleY + halfY), middleZ + halfZ);
            Vector256<float> reached = Vector256.LessThanOrEqual(touches, parts) & Vector256.GreaterThanOrEqual(parts, Vector256<float>.Zero)
                & Vector256.LessThanOrEqual(touches, Vector256.Create(latest));
            for (uint hits = reached.ExtractMostSignificantBits(); hits != 0; hits = Bmi1.ResetLowestSetBit(hits))
            {
                int lane = BitOperations.TrailingZeroCount(hits);
                if (touches.GetElement(lane) <= latest) TestConvex(pieces, boxes.Piece.GetElement(lane), tolerance, ref latest);
            }
        }
    }

    /// <summary>Tests one convex hull: the ray enters it where it has passed the last of the faces it comes from outside of, and leaves it by the first of the others.</summary>
    private void TestConvex(ReadOnlySpan<PrimitiveData> pieces, int piece, float tolerance, ref float latest)
    {
        HullData hull = pieces[piece].Hull!;
        Vector3 from = start - pieces[piece].Centre;
        ref float faces = ref hull.Faces;
        nuint stride = (nuint)hull.FaceStride;
        Vector256<float> x = Vector256.Create(from.X), y = Vector256.Create(from.Y), z = Vector256.Create(from.Z);
        Vector256<float> wayX = Vector256.Create(direction.X), wayY = Vector256.Create(direction.Y), wayZ = Vector256.Create(direction.Z), slack = Vector256.Create(tolerance);
        Vector256<float> never = Vector256.Create(float.NegativeInfinity), always = Vector256.Create(float.PositiveInfinity);
        Vector256<float> enters = never, touches = never, leaves = always, parts = always, highest = never;
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> height = HullData.Along(ref faces, stride, at, x, y, z) - Vector256.LoadUnsafe(ref faces, 3 * stride + at);
            Vector256<float> inverse = Inverse(HullData.Along(ref faces, stride, at, wayX, wayY, wayZ));
            Vector256<float> passes = -height * inverse, wider = slack * Vector256.Abs(inverse);
            // The sign of the inverse says whether the ray goes in by the face or out.
            enters = Vector256.Max(enters, Avx.BlendVariable(never, passes, inverse));
            touches = Vector256.Max(touches, Avx.BlendVariable(never, passes - wider, inverse));
            leaves = Vector256.Min(leaves, Avx.BlendVariable(passes, always, inverse));
            parts = Vector256.Min(parts, Avx.BlendVariable(passes + wider, always, inverse));
            highest = Vector256.Max(highest, height);
        }

        float touch = Greatest(touches), part = -Greatest(-parts), above = Greatest(highest);
        if (touch > part || part < 0 || touch > latest) return;
        float enter = Greatest(enters);
        if (above < -tolerance) Keep(piece, 0, -above, ref latest);
        else if (touch <= 0 || enter > -Greatest(-leaves)) Sweep(pieces, piece, ref latest);
        else if (enter <= latest) Keep(piece, enter, 0, ref latest);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Greatest(Vector256<float> values)
    {
        HullData.LaneOfGreatest(values, out float greatest);
        return greatest;
    }

    /// <summary>Tests eight boxes, given where the ray starts from each box's centre, along the box's axes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Test(ReadOnlySpan<PrimitiveData> pieces, in BoxLanes boxes, Vector256<float> x, Vector256<float> y, Vector256<float> z, in RayLanes ray, ref float latest)
    {
        // Where along the ray it passes the middle between two faces, and how far before and after that it passes the faces themselves.
        Vector256<float> middleX = -x * ray.InverseX, middleY = -y * ray.InverseY, middleZ = -z * ray.InverseZ;
        Vector256<float> halfX = boxes.HalfX * ray.PerMetreX, halfY = boxes.HalfY * ray.PerMetreY, halfZ = boxes.HalfZ * ray.PerMetreZ;
        Vector256<float> nearX = middleX - halfX, nearY = middleY - halfY, nearZ = middleZ - halfZ;
        Vector256<float> farX = middleX + halfX, farY = middleY + halfY, farZ = middleZ + halfZ;

        // First with every box larger by the tolerance, which leaves out most of them.
        Vector256<float> touches = Vector256.Max(Vector256.Max(nearX - ray.SlackX, nearY - ray.SlackY), nearZ - ray.SlackZ);
        Vector256<float> parts = Vector256.Min(Vector256.Min(farX + ray.SlackX, farY + ray.SlackY), farZ + ray.SlackZ);
        Vector256<float> end = Vector256.Create(latest);
        Vector256<float> reached = Vector256.LessThanOrEqual(touches, parts) & Vector256.GreaterThanOrEqual(parts, Vector256<float>.Zero) & Vector256.LessThanOrEqual(touches, end);
        if (reached == Vector256<float>.Zero) return;

        Vector256<float> enter = Vector256.Max(Vector256.Max(nearX, nearY), nearZ), leave = Vector256.Min(Vector256.Min(farX, farY), farZ);
        Vector256<float> depth = Vector256.Min(Vector256.Min(boxes.HalfX - Vector256.Abs(x), boxes.HalfY - Vector256.Abs(y)), boxes.HalfZ - Vector256.Abs(z));
        Vector256<float> inside = Vector256.GreaterThan(depth, ray.Tolerance);
        Vector256<float> passes = Vector256.GreaterThan(touches, Vector256<float>.Zero) & Vector256.LessThanOrEqual(enter, leave);
        uint hits = (reached & (inside | (passes & Vector256.LessThanOrEqual(enter, end)))).ExtractMostSignificantBits();
        uint unclear = Vector256.AndNot(reached, inside | passes).ExtractMostSignificantBits();
        Vector256<float> along = Vector256.AndNot(enter, inside);
        depth &= inside;
        for (; hits != 0; hits = Bmi1.ResetLowestSetBit(hits))
        {
            int lane = BitOperations.TrailingZeroCount(hits);
            Keep(boxes.Piece.GetElement(lane), along.GetElement(lane), depth.GetElement(lane), ref latest);
        }

        for (; unclear != 0; unclear = Bmi1.ResetLowestSetBit(unclear)) Sweep(pieces, boxes.Piece.GetElement(BitOperations.TrailingZeroCount(unclear)), ref latest);
    }

    /// <summary>The swept test of the ray's point against one primitive, by the rules of every other cast.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Sweep(ReadOnlySpan<PrimitiveData> pieces, int piece, ref float latest)
    {
        WorldPrimitive point = WorldPrimitive.Ball(Vector3.Zero, 0), placed = WorldPrimitive.Place(pieces[piece], -start, Quaternion.Identity);
        if (!PrimitiveMath.Sweep(point, placed, direction * -length, Share(latest), out SweepHit hit) || !Keep(piece, hit.Time * length, hit.Depth, ref latest)) return;
        (_swept, Normal, Point) = (true, hit.Normal, hit.Point);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Keep(int piece, float along, float depth, ref float latest)
    {
        if (Piece >= 0 && !HitOrder.IsBetter(along, depth, piece, Along, Depth, Piece)) return false;
        (Piece, Along, Depth, _swept) = (piece, along, depth, false);
        latest = MathF.Min(latest, along);
        return true;
    }

    /// <summary>What part of the ray <paramref name="along"/> metres are.</summary>
    private readonly float Share(float along) => length > 0 ? MathF.Min(1, along / length) : 1;

    /// <summary>The normal and the point of a hit on a box: the face that the ray enters by, or, from inside, the nearest one.</summary>
    private void DescribeBox(in PrimitiveData box)
    {
        Vector3 from = start - box.Centre;
        from = new Vector3(Vector3.Dot(from, box.AxisX), Vector3.Dot(from, box.AxisY), Vector3.Dot(from, box.AxisZ));
        var way = new Vector3(Vector3.Dot(direction, box.AxisX), Vector3.Dot(direction, box.AxisY), Vector3.Dot(direction, box.AxisZ));
        bool inside = Along == 0;
        // Of the three pairs of faces, the one nearest to a start inside, or the one the ray passes last on its way in.
        Vector3 rank = inside
            ? Vector3.Abs(from) - box.HalfExtents
            : new Vector3(Near(from.X, way.X, box.HalfExtents.X), Near(from.Y, way.Y, box.HalfExtents.Y), Near(from.Z, way.Z, box.HalfExtents.Z));
        Vector3 toward = inside ? -from : way;
        (Vector3 axis, float sign) = rank.X >= rank.Y && rank.X >= rank.Z ? (box.AxisX, toward.X) : rank.Y >= rank.Z ? (box.AxisY, toward.Y) : (box.AxisZ, toward.Z);
        Normal = axis * (sign < 0 ? -1 : 1);
        Point = inside ? Normal * (-0.5f * Depth) : Vector3.Zero;
    }

    /// <summary>As for a box: the normal and the point of a hit on a convex hull.</summary>
    private void DescribeConvex(in PrimitiveData piece)
    {
        HullData hull = piece.Hull!;
        Vector3 from = start - piece.Centre;
        bool inside = Along == 0;
        ref float faces = ref hull.Faces;
        nuint stride = (nuint)hull.FaceStride;
        Vector256<float> x = Vector256.Create(from.X), y = Vector256.Create(from.Y), z = Vector256.Create(from.Z);
        Vector256<float> wayX = Vector256.Create(direction.X), wayY = Vector256.Create(direction.Y), wayZ = Vector256.Create(direction.Z);
        Vector256<float> never = Vector256.Create(float.NegativeInfinity), best = never;
        Vector256<int> bestAt = default;
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> rank = HullData.Along(ref faces, stride, at, x, y, z) - Vector256.LoadUnsafe(ref faces, 3 * stride + at);
            if (!inside)
            {
                // Of the faces that the ray comes from outside of, the one it passes last.
                Vector256<float> inverse = Inverse(HullData.Along(ref faces, stride, at, wayX, wayY, wayZ));
                rank = Avx.BlendVariable(never, -rank * inverse, inverse);
            }

            bestAt = Avx2.BlendVariable(bestAt, Vector256.Create((int)at), Avx.CompareGreaterThan(rank, best).AsInt32());
            best = Avx.Max(rank, best);
        }

        int lane = HullData.LaneOfGreatest(best, out _);
        Normal = -hull.Face(bestAt.GetElement(lane) + lane).Normal;
        Point = inside ? Normal * (-0.5f * Depth) : Vector3.Zero;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Near(float from, float way, float half)
    {
        float inverse = Inverse(way);
        return -from * inverse - half * MathF.Abs(inverse);
    }

    /// <summary>One over a component of a direction. One that is zero counts as tiny, so that zero times its inverse is a number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Inverse(float way) => 1 / MathF.CopySign(MathF.Max(MathF.Abs(way), 1e-15f), way);

    /// <summary>As the inverse above, of eight.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Inverse(Vector256<float> way) =>
        Vector256<float>.One / (Vector256.Max(Vector256.Abs(way), Vector256.Create(1e-15f)) | (way & Vector256.Create(-0f)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Dot(Vector256<float> ax, Vector256<float> ay, Vector256<float> az, Vector256<float> bx, Vector256<float> by, Vector256<float> bz) =>
        Fma.MultiplyAdd(ax, bx, Fma.MultiplyAdd(ay, by, az * bz));

    /// <summary>A ray's direction along the axes of eight boxes: its inverse, how far the ray goes for each metre along an axis, and how far for the tolerance.</summary>
    private readonly struct RayLanes
    {
        public readonly Vector256<float> InverseX, InverseY, InverseZ;
        public readonly Vector256<float> PerMetreX, PerMetreY, PerMetreZ;
        public readonly Vector256<float> SlackX, SlackY, SlackZ;
        public readonly Vector256<float> Tolerance;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RayLanes(Vector256<float> inverseX, Vector256<float> inverseY, Vector256<float> inverseZ, float tolerance)
        {
            (InverseX, InverseY, InverseZ) = (inverseX, inverseY, inverseZ);
            (PerMetreX, PerMetreY, PerMetreZ) = (Vector256.Abs(inverseX), Vector256.Abs(inverseY), Vector256.Abs(inverseZ));
            Tolerance = Vector256.Create(tolerance);
            (SlackX, SlackY, SlackZ) = (Tolerance * PerMetreX, Tolerance * PerMetreY, Tolerance * PerMetreZ);
        }
    }
}
