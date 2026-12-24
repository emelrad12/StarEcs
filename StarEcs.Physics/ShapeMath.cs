using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>Swept tests and distances for whole shapes, each a list of primitives.</summary>
internal static class ShapeMath
{
    /// <summary>
    /// The most primitives a shape has before registration builds a tree of them. A search of a shape with a tree visits only the pieces near the other shape; for
    /// fewer pieces, testing each one's bounding sphere is as fast.
    /// </summary>
    internal const int MaxPiecesWithoutTree = 8;

    /// <summary>How much wider a search of a tree is per metre of the smaller primitive's radius: a little more than the part of the touching tolerance that grows with it.</summary>
    private const float SizeSlack = 0.0011f;

    /// <summary>
    /// Whether shape B, whose body origin starts at <paramref name="offsetB"/> from A's and moves by <paramref name="motion"/> over the tick while A rests,
    /// touches shape A, and where, in the frame of A's origin. Shapes that overlap at the start give their deepest overlap at time zero; otherwise the
    /// primitive pair that touches first gives the hit.
    /// </summary>
    internal static bool SweepShapes(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion,
        out SweepHit hit)
    {
        if (shapeA.Pieces is not null || shapeB.Pieces is not null) return SweepPieces(table, shapeA, rotationA, shapeB, rotationB, offsetB, motion, out hit);

        hit = default;
        bool found = false;
        float latest = 1;
        ReadOnlySpan<PrimitiveData> primitivesA = table.PrimitivesOf(shapeA), primitivesB = table.PrimitivesOf(shapeB);
        for (int indexA = 0; indexA < primitivesA.Length; indexA++)
        {
            WorldPrimitive a = WorldPrimitive.Place(primitivesA[indexA], Vector3.Zero, rotationA);
            for (int indexB = 0; indexB < primitivesB.Length; indexB++)
            {
                ref readonly PrimitiveData dataB = ref primitivesB[indexB];
                Vector3 centreB = offsetB + Vector3.Transform(dataB.Centre, rotationB);
                if (!MayTouch(centreB - a.Centre, motion, latest, a.BoundRadius + dataB.BoundRadius)) continue;

                WorldPrimitive b = WorldPrimitive.Place(dataB, offsetB, rotationB);
                if (!PrimitiveMath.Sweep(a, b, motion, latest, out SweepHit candidate)) continue;
                if (found && !(candidate.Time < hit.Time || (candidate.Time == 0 && hit.Time == 0 && candidate.Depth > hit.Depth))) continue;
                (found, hit, latest) = (true, candidate, candidate.Time);
            }
        }

        return found;
    }

    /// <summary>As <see cref="SweepShapes"/>, for shapes of which at least one has a tree of its pieces. It gives the same hit as testing every pair does.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SweepPieces(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion, out SweepHit hit)
    {
        // The pieces of the shape with fewer look for those of the other near them.
        bool isOuterA = shapeB.Pieces is not null && shapeB.Count >= shapeA.Count;
        var search = new PieceSearch
        {
            Pieces = table.Primitives, FirstA = shapeA.First, FirstB = shapeB.First, CountB = shapeB.Count, RotationA = rotationA, RotationB = rotationB, OffsetB = offsetB, Motion = motion, Latest = 1,
            IsOuterA = isOuterA, InnerTree = (isOuterA ? shapeB : shapeA).Pieces!, InnerFrame = isOuterA ? BodyFrame.Of(rotationB, offsetB) : BodyFrame.Of(rotationA, Vector3.Zero),
            Slack = 0.011f + 1e-6f * (offsetB.Length() + shapeA.BoundRadius + shapeB.BoundRadius + motion.Length()),
        };

        BoxTree? outerTree = (isOuterA ? shapeA : shapeB).Pieces;
        if (outerTree is null)
        {
            int count = isOuterA ? shapeA.Count : shapeB.Count;
            for (int piece = 0; piece < count; piece++) search.FindFor(piece);
        }
        else
        {
            // First only those of its pieces near the other shape as a whole.
            BodyFrame outer = isOuterA ? BodyFrame.Of(rotationA, Vector3.Zero) : BodyFrame.Of(rotationB, offsetB);
            (Vector3 low, Vector3 high) = search.InnerTree.Bounds;
            Vector3 half = (high - low) * 0.5f, centre = search.InnerFrame.Origin + search.InnerFrame.FromLocal((low + high) * 0.5f);
            Vector3 extents = new(Reach(search.InnerFrame, half, outer.X), Reach(search.InnerFrame, half, outer.Y), Reach(search.InnerFrame, half, outer.Z));
            var visitor = new OuterVisitor(ref search);
            // No piece is larger than its shape, so what the smaller shape's size allows holds for every pair.
            float slack = 2 * search.Slack + SizeSlack * MathF.Min(shapeA.BoundRadius, shapeB.BoundRadius);
            Query(outerTree, outer.ToLocal(centre - outer.Origin), extents + new Vector3(slack), outer.ToLocal(isOuterA ? motion : -motion), ref visitor);
        }

        hit = search.Hit;
        return search.Found;
    }

    /// <summary>Visits the pieces in a tree that a box of half size <paramref name="extents"/>, moving from <paramref name="centre"/> by <paramref name="motion"/>, passes near.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Query<TVisitor>(BoxTree tree, Vector3 centre, Vector3 extents, Vector3 motion, ref TVisitor visitor) where TVisitor : struct, IBoxVisitor, allows ref struct
    {
        Vector3 end = centre + motion, low = Vector3.Min(centre, end) - extents, high = Vector3.Max(centre, end) + extents;
        tree.QueryBox(low.X, low.Y, low.Z, high.X, high.Y, high.Z, ref visitor);
    }

    private static float Reach(in BodyFrame frame, Vector3 half, Vector3 axis) =>
        MathF.Abs(Vector3.Dot(frame.X, axis)) * half.X + MathF.Abs(Vector3.Dot(frame.Y, axis)) * half.Y + MathF.Abs(Vector3.Dot(frame.Z, axis)) * half.Z;

    /// <summary>Where a body's axes and origin are in the frame of a test.</summary>
    private readonly record struct BodyFrame(Vector3 X, Vector3 Y, Vector3 Z, Vector3 Origin)
    {
        public static BodyFrame Of(Quaternion rotation, Vector3 origin) =>
            new(Vector3.Transform(Vector3.UnitX, rotation), Vector3.Transform(Vector3.UnitY, rotation), Vector3.Transform(Vector3.UnitZ, rotation), origin);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 ToLocal(Vector3 vector) => new(Vector3.Dot(vector, X), Vector3.Dot(vector, Y), Vector3.Dot(vector, Z));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 FromLocal(Vector3 local) => X * local.X + Y * local.Y + Z * local.Z;
    }

    /// <summary>
    /// The search for the first contact between two shapes of many pieces: each piece of the outer shape looks through the tree of the inner one's. Equal hits
    /// go to the pair that comes first, so the outcome does not depend on the order in which the trees give the pieces.
    /// </summary>
    private struct PieceSearch
    {
        public PrimitiveData[] Pieces;
        public int FirstA, FirstB, CountB;
        public Quaternion RotationA, RotationB;
        public Vector3 OffsetB, Motion;
        public BoxTree InnerTree;
        public BodyFrame InnerFrame;
        public bool IsOuterA;

        /// <summary>How far apart two boxes may be while their pieces still count as touching, apart from the part that grows with the piece's size.</summary>
        public float Slack;

        public bool Found;
        public SweepHit Hit;
        public float Latest;
        private int _pair;

        /// <summary>Tests one piece of the outer shape against the pieces of the inner one it passes near.</summary>
        public void FindFor(int outerPiece)
        {
            WorldPrimitive outer = IsOuterA ? WorldPrimitive.Place(Pieces[FirstA + outerPiece], Vector3.Zero, RotationA) : WorldPrimitive.Place(Pieces[FirstB + outerPiece], OffsetB, RotationB);
            Vector3 extents = outer.Extents(InnerFrame.X, InnerFrame.Y, InnerFrame.Z) + new Vector3(Slack + SizeSlack * outer.BoundRadius);
            var visitor = new InnerVisitor(ref this, ref outer, outerPiece);
            Query(InnerTree, InnerFrame.ToLocal(outer.Centre - InnerFrame.Origin), extents, InnerFrame.ToLocal(IsOuterA ? -Motion : Motion) * Latest, ref visitor);
        }

        public void Test(in WorldPrimitive outer, int outerPiece, int innerPiece)
        {
            ref readonly PrimitiveData data = ref Pieces[(IsOuterA ? FirstB : FirstA) + innerPiece];
            WorldPrimitive inner = IsOuterA ? WorldPrimitive.Place(data, OffsetB, RotationB) : WorldPrimitive.Place(data, Vector3.Zero, RotationA);
            Vector3 between = IsOuterA ? inner.Centre - outer.Centre : outer.Centre - inner.Centre;
            if (!MayTouch(between, Motion, Latest, outer.BoundRadius + inner.BoundRadius)) return;
            if (!(IsOuterA ? PrimitiveMath.Sweep(outer, inner, Motion, Latest, out SweepHit candidate) : PrimitiveMath.Sweep(inner, outer, Motion, Latest, out candidate))) return;

            int pair = IsOuterA ? outerPiece * CountB + innerPiece : innerPiece * CountB + outerPiece;
            if (Found && !HitOrder.IsBetter(candidate, pair, Hit, _pair)) return;
            (Found, Hit, Latest, _pair) = (true, candidate, candidate.Time, pair);
        }
    }

    private readonly ref struct OuterVisitor(ref PieceSearch search) : IBoxVisitor
    {
        private readonly ref PieceSearch _search = ref search;

        public void Visit(int item) => _search.FindFor(item);
    }

    private readonly ref struct InnerVisitor(ref PieceSearch search, ref WorldPrimitive outer, int outerPiece) : IBoxVisitor
    {
        private readonly ref PieceSearch _search = ref search;
        private readonly ref WorldPrimitive _outer = ref outer;

        public void Visit(int item) => _search.Test(_outer, outerPiece, item);
    }

    /// <summary>
    /// Whether a ball of <paramref name="radius"/> that rests at the frame's origin is touched by a shape whose body origin starts at
    /// <paramref name="offset"/> and moves by <paramref name="motion"/>, no later than <paramref name="latest"/>. A ray or a particle moving along a path is
    /// this with the motion reversed, so the ball stays at the origin.
    /// </summary>
    internal static bool SweepBall(ShapeTable table, float radius, in ShapeData shape, Quaternion rotation, Vector3 offset, Vector3 motion, float latest, out SweepHit hit)
    {
        if (shape.Pieces is { } tree)
        {
            // In the body's frame, where the pieces rest and the ball moves the other way.
            BodyFrame frame = BodyFrame.Of(rotation, offset);
            Vector3 start = frame.ToLocal(-offset), path = frame.ToLocal(-motion);
            float slack = 0.011f + SizeSlack * radius + 1e-6f * (offset.Length() + shape.BoundRadius + motion.Length());
            var visitor = new BallVisitor(table.PrimitivesOf(shape), WorldPrimitive.Ball(Vector3.Zero, radius), rotation, offset, motion, latest);
            tree.QueryRay(start.X, start.Y, start.Z, path.X, path.Y, path.Z, radius + slack, latest, ref visitor);
            hit = visitor.Hit;
            return visitor.Found;
        }

        hit = default;
        bool found = false;
        WorldPrimitive ball = WorldPrimitive.Ball(Vector3.Zero, radius);
        foreach (ref readonly PrimitiveData data in table.PrimitivesOf(shape))
        {
            Vector3 centre = offset + Vector3.Transform(data.Centre, rotation);
            if (!MayTouch(centre, motion, latest, radius + data.BoundRadius)) continue;

            WorldPrimitive primitive = WorldPrimitive.Place(data, offset, rotation);
            if (!PrimitiveMath.Sweep(ball, primitive, motion, latest, out SweepHit candidate)) continue;
            if (found && !(candidate.Time < hit.Time || (candidate.Time == 0 && hit.Time == 0 && candidate.Depth > hit.Depth))) continue;
            (found, hit, latest) = (true, candidate, candidate.Time);
        }

        return found;
    }

    /// <summary>Sweeps a ball against the pieces a tree finds along its path; equal hits go to the piece that comes first.</summary>
    private ref struct BallVisitor(ReadOnlySpan<PrimitiveData> pieces, WorldPrimitive ball, Quaternion rotation, Vector3 offset, Vector3 motion, float latest) : IRayVisitor
    {
        private readonly ReadOnlySpan<PrimitiveData> _pieces = pieces;
        private float _latest = latest;
        private int _piece;

        public bool Found;
        public SweepHit Hit;

        public double Visit(int item, double latest)
        {
            WorldPrimitive piece = WorldPrimitive.Place(_pieces[item], offset, rotation);
            if (!PrimitiveMath.Sweep(ball, piece, motion, _latest, out SweepHit candidate)) return latest;
            if (Found && !HitOrder.IsBetter(candidate, item, Hit, _piece)) return latest;
            (Found, Hit, _latest, _piece) = (true, candidate, candidate.Time, item);
            return candidate.Time;
        }
    }

    /// <summary>
    /// The distance from the frame's origin to the surface of a shape whose body origin is at <paramref name="offset"/>; zero inside it. A distance greater than
    /// <paramref name="within"/> may come back as any greater one.
    /// </summary>
    internal static float DistanceToOrigin(ShapeTable table, in ShapeData shape, Quaternion rotation, Vector3 offset, float within = float.PositiveInfinity)
    {
        if (shape.Pieces is { } tree && float.IsFinite(within))
        {
            Vector3 origin = BodyFrame.Of(rotation, offset).ToLocal(-offset);
            double reach = within * 1.000001 + 1e-6 * (offset.Length() + shape.BoundRadius);
            var visitor = new DistanceVisitor(table.PrimitivesOf(shape), rotation, offset);
            tree.QueryBox(origin.X - reach, origin.Y - reach, origin.Z - reach, origin.X + reach, origin.Y + reach, origin.Z + reach, ref visitor);
            return visitor.Nearest;
        }

        float nearest = float.PositiveInfinity;
        foreach (ref readonly PrimitiveData data in table.PrimitivesOf(shape))
        {
            WorldPrimitive primitive = WorldPrimitive.Place(data, offset, rotation);
            nearest = MathF.Min(nearest, PrimitiveMath.DistanceToPoint(Vector3.Zero, primitive));
        }

        return nearest;
    }

    private ref struct DistanceVisitor(ReadOnlySpan<PrimitiveData> pieces, Quaternion rotation, Vector3 offset) : IBoxVisitor
    {
        private readonly ReadOnlySpan<PrimitiveData> _pieces = pieces;

        public float Nearest = float.PositiveInfinity;

        public void Visit(int item) => Nearest = MathF.Min(Nearest, PrimitiveMath.DistanceToPoint(Vector3.Zero, WorldPrimitive.Place(_pieces[item], offset, rotation)));
    }

    /// <summary>
    /// Whether two bounding spheres whose centres start <paramref name="between"/> apart can come within reach while one moves by
    /// <paramref name="motion"/> until <paramref name="latest"/>. A cheap test before the exact one; it errs toward yes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MayTouch(Vector3 between, Vector3 motion, float latest, float reach)
    {
        double bx = between.X, by = between.Y, bz = between.Z;
        double mx = motion.X, my = motion.Y, mz = motion.Z;
        double lengthSquared = mx * mx + my * my + mz * mz;
        double t = lengthSquared > 0 ? Math.Clamp(-(bx * mx + by * my + bz * mz) / lengthSquared, 0, latest) : 0;
        double cx = bx + mx * t, cy = by + my * t, cz = bz + mz * t;
        double betweenLength = Math.Sqrt(bx * bx + by * by + bz * bz);
        double slack = reach * 1.01 + 0.05 + 1e-6 * betweenLength;
        return cx * cx + cy * cy + cz * cz <= slack * slack;
    }
}

/// <summary>What an impulse needs to know about a body, and changes: its velocities. A particle or an immovable body has zero inverse inertia.</summary>
internal struct ImpulseBody
{
    /// <summary>World-frame linear velocity.</summary>
    public Vector3 Linear;

    /// <summary>Body-frame angular velocity.</summary>
    public Vector3 Angular;

    public Quaternion Rotation;
    public Vector3 InverseInertia;
    public float InverseMass;

    /// <summary>The world velocity of the point at <paramref name="lever"/> from the centre of mass.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 VelocityAt(Vector3 lever) => Linear + Vector3.Cross(Vector3.Transform(Angular, Rotation), lever);

    /// <summary>What a world-frame torque impulse adds to the world-frame angular velocity.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 TurnFrom(Vector3 torqueImpulse) => Vector3.Transform(Vector3.Transform(torqueImpulse, Quaternion.Conjugate(Rotation)) * InverseInertia, Rotation);

    /// <summary>Applies a world-frame impulse at <paramref name="lever"/> from the centre of mass.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Apply(Vector3 impulse, Vector3 lever)
    {
        Linear += impulse * InverseMass;
        Angular += Vector3.Transform(Vector3.Cross(lever, impulse), Quaternion.Conjugate(Rotation)) * InverseInertia;
    }
}

/// <summary>The one-pass impulse response.</summary>
internal static class Response
{
    /// <summary>The larger of two restitutions.</summary>
    internal static float CombineRestitution(float a, float b) => MathF.Max(a, b);

    /// <summary>The square root of the product of two friction coefficients.</summary>
    internal static float CombineFriction(float a, float b) => MathF.Sqrt(a) * MathF.Sqrt(b);

    /// <summary>
    /// Resolves one contact between <paramref name="a"/> and <paramref name="b"/>, whose normal points from a toward b. If the contact points are closing,
    /// it applies a normal impulse with <paramref name="restitution"/> and then a friction impulse against the sliding velocity, limited to
    /// <paramref name="friction"/> times the normal impulse. Returns the closing speed before the response, the normal impulse, and the whole impulse that
    /// went into b.
    /// </summary>
    internal static void Resolve(ref ImpulseBody a, ref ImpulseBody b, Vector3 leverA, Vector3 leverB, Vector3 normal, float restitution, float friction, out float closingSpeed,
        out float normalImpulse, out Vector3 impulseOnB)
    {
        Vector3 relative = b.VelocityAt(leverB) - a.VelocityAt(leverA);
        closingSpeed = -Vector3.Dot(relative, normal);
        normalImpulse = 0;
        impulseOnB = Vector3.Zero;
        if (!(closingSpeed > 0)) return;

        float resistance = Resistance(a, b, leverA, leverB, normal);
        if (!(resistance > 0)) return;
        normalImpulse = (1 + restitution) * closingSpeed / resistance;
        Vector3 impulse = normal * normalImpulse;
        a.Apply(-impulse, leverA);
        b.Apply(impulse, leverB);
        impulseOnB = impulse;
        if (!(friction > 0)) return;

        relative = b.VelocityAt(leverB) - a.VelocityAt(leverA);
        Vector3 sliding = relative - normal * Vector3.Dot(relative, normal);
        float slidingSpeed = sliding.Length();
        if (!(slidingSpeed > 1e-6f)) return;

        Vector3 tangent = sliding / slidingSpeed;
        float tangentResistance = Resistance(a, b, leverA, leverB, tangent);
        if (!(tangentResistance > 0)) return;
        float frictionImpulse = MathF.Min(slidingSpeed / tangentResistance, friction * normalImpulse);
        Vector3 against = tangent * -frictionImpulse;
        a.Apply(-against, leverA);
        b.Apply(against, leverB);
        impulseOnB += against;
    }

    /// <summary>How much the two bodies' relative speed along <paramref name="direction"/> at the contact changes per unit of impulse along it.</summary>
    private static float Resistance(in ImpulseBody a, in ImpulseBody b, Vector3 leverA, Vector3 leverB, Vector3 direction) =>
        a.InverseMass + b.InverseMass
        + Vector3.Dot(direction, Vector3.Cross(a.TurnFrom(Vector3.Cross(leverA, direction)), leverA))
        + Vector3.Dot(direction, Vector3.Cross(b.TurnFrom(Vector3.Cross(leverB, direction)), leverB));
}
