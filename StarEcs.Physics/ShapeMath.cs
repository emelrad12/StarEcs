using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>
/// Takes the pairs of primitives of two shapes that may come near each other, as they stand when the tick begins, with which primitive of its shape each is.
/// </summary>
internal interface IPieceVisitor
{
    void Visit(scoped in WorldPrimitive a, int indexA, scoped in WorldPrimitive b, int indexB);
}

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
        out SweepHit hit) => SweepShapes(table, shapeA, rotationA, shapeB, rotationB, offsetB, motion, 0, default, false, out hit, out _, out _);

    /// <summary>
    /// As the sweep above. It also says whether the shapes are near: some primitives of theirs are within the touching tolerance, or <paramref name="reach"/>
    /// if that is more, when the tick begins. <paramref name="patches"/> counts the primitive pairs that are near or touch. The primitive pairs that have a patch
    /// in <paramref name="solved"/>, whose A is shape B if <paramref name="flipped"/>, are left out.
    /// </summary>
    internal static bool SweepShapes(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion,
        float reach, ReadOnlySpan<Patch> solved, bool flipped, out SweepHit hit, out bool near, out int patches)
    {
        var sweep = new SweepVisitor(motion, reach, solved, flipped, shapeB.Count);
        VisitPieces(table, shapeA, rotationA, shapeB, rotationB, offsetB, motion, reach, ref sweep);
        (hit, near, patches) = (sweep.Hit, sweep.Near, sweep.Patches);
        return sweep.Found;
    }

    private ref struct SweepVisitor(Vector3 motion, float reach, ReadOnlySpan<Patch> solved, bool flipped, int countB) : IPieceVisitor
    {
        private readonly ReadOnlySpan<Patch> _solved = solved;
        private int _pair;

        public bool Found, Near;
        public SweepHit Hit;
        public int Patches;

        /// <summary>Equal hits go to the pair that comes first, so the outcome does not depend on the order in which a tree gives the pieces.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Visit(scoped in WorldPrimitive a, int indexA, scoped in WorldPrimitive b, int indexB)
        {
            if (!_solved.IsEmpty && HasPatch(_solved, flipped ? indexB : indexA, flipped ? indexA : indexB)) return;
            bool hits = PrimitiveMath.Sweep(a, b, motion, 1, reach, out SweepHit candidate, out bool near);
            Near |= near;
            if (hits || near) Patches++;
            int pair = indexA * countB + indexB;
            if (!hits || (Found && !HitOrder.IsBetter(candidate, pair, Hit, _pair))) return;
            (Found, Hit, _pair) = (true, candidate, pair);
        }
    }

    private static bool HasPatch(ReadOnlySpan<Patch> patches, int primitiveA, int primitiveB)
    {
        foreach (ref readonly Patch patch in patches)
            if (patch.PrimitiveA == primitiveA && patch.PrimitiveB == primitiveB)
                return true;
        return false;
    }

    /// <summary>
    /// Gives <paramref name="visitor"/> every pair of primitives that may touch in the course of the tick, or are within <paramref name="reach"/> of each other
    /// at some moment of it. The shapes stand and move as in a sweep. Without a tree the pairs come in the order of their indices.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void VisitPieces<TVisitor>(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion,
        float reach, ref TVisitor visitor) where TVisitor : struct, IPieceVisitor, allows ref struct
    {
        if (shapeA.Pieces is not null || shapeB.Pieces is not null)
        {
            SearchPieces(table, shapeA, rotationA, shapeB, rotationB, offsetB, motion, reach, ref visitor);
            return;
        }

        ReadOnlySpan<PrimitiveData> primitivesA = table.PrimitivesOf(shapeA), primitivesB = table.PrimitivesOf(shapeB);
        for (int indexA = 0; indexA < primitivesA.Length; indexA++)
        {
            WorldPrimitive a = WorldPrimitive.Place(primitivesA[indexA], Vector3.Zero, rotationA);
            for (int indexB = 0; indexB < primitivesB.Length; indexB++)
            {
                ref readonly PrimitiveData dataB = ref primitivesB[indexB];
                Vector3 centreB = offsetB + Vector3.Transform(dataB.Centre, rotationB);
                if (!MayTouch(centreB - a.Centre, motion, 1, a.BoundRadius + dataB.BoundRadius + reach)) continue;
                visitor.Visit(a, indexA, WorldPrimitive.Place(dataB, offsetB, rotationB), indexB);
            }
        }
    }

    /// <summary>As <see cref="VisitPieces"/>, for shapes of which at least one has a tree of its pieces.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SearchPieces<TVisitor>(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion,
        float reach, ref TVisitor visitor) where TVisitor : struct, IPieceVisitor, allows ref struct
    {
        // The pieces of the shape with fewer look for those of the other near them.
        bool isOuterA = shapeB.Pieces is not null && shapeB.Count >= shapeA.Count;
        var search = new PieceSearch<TVisitor>
        {
            Visitor = visitor, PiecesA = table.PrimitivesOf(shapeA), PiecesB = table.PrimitivesOf(shapeB), RotationA = rotationA, RotationB = rotationB, OffsetB = offsetB, Motion = motion,
            Reach = reach, IsOuterA = isOuterA, InnerTree = (isOuterA ? shapeB : shapeA).Pieces!, InnerFrame = isOuterA ? BodyFrame.Of(rotationB, offsetB) : BodyFrame.Of(rotationA, Vector3.Zero),
            Slack = 0.011f + reach + 1e-6f * (offsetB.Length() + shapeA.BoundRadius + shapeB.BoundRadius + motion.Length()),
        };

        BoxTree? outerTree = (isOuterA ? shapeA : shapeB).Pieces;
        if (outerTree is null)
        {
            int count = isOuterA ? shapeA.Count : shapeB.Count;
            for (int piece = 0; piece < count; piece++) search.FindFor(piece);
            visitor = search.Visitor;
            return;
        }

        // First only those of its pieces near the other shape as a whole.
        BodyFrame outer = isOuterA ? BodyFrame.Of(rotationA, Vector3.Zero) : BodyFrame.Of(rotationB, offsetB);
        (Vector3 low, Vector3 high) = search.InnerTree.Bounds;
        Vector3 half = (high - low) * 0.5f, centre = search.InnerFrame.Origin + search.InnerFrame.FromLocal((low + high) * 0.5f);
        Vector3 extents = new(Extent(search.InnerFrame, half, outer.X), Extent(search.InnerFrame, half, outer.Y), Extent(search.InnerFrame, half, outer.Z));
        // No piece is larger than its shape, so what the smaller shape's size allows holds for every pair.
        float slack = 2 * search.Slack + SizeSlack * MathF.Min(shapeA.BoundRadius, shapeB.BoundRadius);
        var outerVisitor = new OuterVisitor<TVisitor> { Search = search };
        Query(outerTree, outer.ToLocal(centre - outer.Origin), extents + new Vector3(slack), outer.ToLocal(isOuterA ? motion : -motion), ref outerVisitor);
        visitor = outerVisitor.Search.Visitor;
    }

    /// <summary>Visits the pieces in a tree that a box of half size <paramref name="extents"/>, moving from <paramref name="centre"/> by <paramref name="motion"/>, passes near.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Query<TVisitor>(BoxTree tree, Vector3 centre, Vector3 extents, Vector3 motion, ref TVisitor visitor) where TVisitor : struct, IBoxVisitor, allows ref struct
    {
        Vector3 end = centre + motion;
        tree.QueryBox(new Bounds(Double3.Of(Vector3.Min(centre, end) - extents), Double3.Of(Vector3.Max(centre, end) + extents)), ref visitor);
    }

    private static float Extent(in BodyFrame frame, Vector3 half, Vector3 axis) =>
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
    /// The search for the pairs of pieces of two shapes that come near each other: each piece of the outer shape looks through the tree of the inner one's. It is
    /// what that tree gives the pieces to.
    /// </summary>
    private ref struct PieceSearch<TVisitor> : IBoxVisitor where TVisitor : struct, IPieceVisitor, allows ref struct
    {
        public TVisitor Visitor;
        public ReadOnlySpan<PrimitiveData> PiecesA, PiecesB;
        public Quaternion RotationA, RotationB;
        public Vector3 OffsetB, Motion;
        public float Reach;
        public BoxTree InnerTree;
        public BodyFrame InnerFrame;
        public bool IsOuterA;

        /// <summary>How far apart two boxes may be while their pieces still count as near, apart from the part that grows with the piece's size.</summary>
        public float Slack;

        private WorldPrimitive _outer;
        private int _outerPiece;

        /// <summary>Gives the visitor one piece of the outer shape with each piece of the inner one it passes near.</summary>
        public void FindFor(int outerPiece)
        {
            _outerPiece = outerPiece;
            _outer = IsOuterA ? WorldPrimitive.Place(PiecesA[outerPiece], Vector3.Zero, RotationA) : WorldPrimitive.Place(PiecesB[outerPiece], OffsetB, RotationB);
            Vector3 extents = _outer.Extents(InnerFrame.X, InnerFrame.Y, InnerFrame.Z) + new Vector3(Slack + SizeSlack * _outer.BoundRadius);
            Query(InnerTree, InnerFrame.ToLocal(_outer.Centre - InnerFrame.Origin), extents, InnerFrame.ToLocal(IsOuterA ? -Motion : Motion), ref this);
        }

        public void Visit(int innerPiece)
        {
            WorldPrimitive inner = IsOuterA ? WorldPrimitive.Place(PiecesB[innerPiece], OffsetB, RotationB) : WorldPrimitive.Place(PiecesA[innerPiece], Vector3.Zero, RotationA);
            Vector3 between = IsOuterA ? inner.Centre - _outer.Centre : _outer.Centre - inner.Centre;
            if (!MayTouch(between, Motion, 1, _outer.BoundRadius + inner.BoundRadius + Reach)) return;
            if (IsOuterA) Visitor.Visit(_outer, _outerPiece, inner, innerPiece);
            else Visitor.Visit(inner, innerPiece, _outer, _outerPiece);
        }
    }

    /// <summary>What the outer shape's tree gives its pieces to.</summary>
    private ref struct OuterVisitor<TVisitor> : IBoxVisitor where TVisitor : struct, IPieceVisitor, allows ref struct
    {
        public PieceSearch<TVisitor> Search;

        public void Visit(int item) => Search.FindFor(item);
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
            tree.QueryBox(Bounds.OfSphere(Double3.Of(origin), reach), ref visitor);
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
    internal static bool MayTouch(Vector3 between, Vector3 motion, float latest, float reach)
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

    /// <summary>
    /// How much a unit impulse changes the speed of its own point, along itself, by turning the body, if its world-frame torque is <paramref name="torque"/>.
    /// Never negative. The angular velocity that the impulse adds must not be turned into the world frame for this: turning a vector leaves an error that does
    /// not shrink with it, about 2e-8, and a unit impulse turns a heavy ship by less than that.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly float TurnResistance(Vector3 torque)
    {
        Vector3 local = Vector3.Transform(torque, Quaternion.Conjugate(Rotation));
        return Vector3.Dot(local * local, InverseInertia);
    }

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
        a.InverseMass + b.InverseMass + a.TurnResistance(Vector3.Cross(leverA, direction)) + b.TurnResistance(Vector3.Cross(leverB, direction));
}
