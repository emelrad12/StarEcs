using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>
/// One tick of one pile. The tick is cut into substeps, and each contact is a stiff, damped spring that starts from the push it ended the last tick with. That
/// is what lets a stack stand: the push that carries the whole stack is already there when the tick begins, so each tick has only small changes to work out,
/// and the springs forget a little of it each time, so an error dies away in place of being handed on.
/// </summary>
internal readonly ref struct PileStep(PileSolver solver, Pile pile, PilePair[] pairs)
{
    /// <summary>
    /// The longest substep, in seconds. A push gets one body further in each, so shorter ones carry taller stacks, at a cost that grows with their number. At
    /// this length rows of thirty bodies stand still; at twice this length they ripple.
    /// </summary>
    private const float MaxSubstep = 1f / 240;

    /// <summary>
    /// How stiff the contacts are, as the frequency of a spring in hertz, and how much more than enough they are damped. A spring much faster than four
    /// substeps an oscillation would shake the pile; a softer one lets a body that is pushed hard sink in.
    /// </summary>
    private const float Frequency = 30, Damping = 2;

    /// <summary>
    /// The share of an overlap, per second, that a contact may turn into speed, for the part beyond the touching tolerance. The rest of a spring's push only
    /// ever stops bodies, so a pile does not fly apart when what presses it together ends. That speed is never more than <see cref="MaxDrift"/>.
    /// </summary>
    private const float Recovery = 2;

    /// <summary>
    /// How many times deeper than the touching tolerance an overlap must be to count as one that bodies are stuck in, and for how many seconds it must not get
    /// less. One that a hard push holds up for some ticks, while a hull speeds up or turns, does not count.
    /// </summary>
    private const float Deep = 10, StuckTime = 3;

    /// <summary>
    /// How fast bodies that got inside each other may be moved apart, in m/s. It only shifts them and is no speed of theirs. Slowly enough, the walls of a hull
    /// take along what lies in it, and nothing jumps.
    /// </summary>
    private const float MaxDrift = 10;

    /// <summary>
    /// How many pairs of pieces the pile may look at in a tick to find ways out of overlaps, before the last search begins. That is a few milliseconds. The
    /// bodies that are left hold each other where they are until a later tick, so a crowd of big hulls does not hold up the tick.
    /// </summary>
    private const int MaxLooked = 200_000;

    /// <summary>The friction of a small body that is stuck in a big one: so great that it never slides.</summary>
    private const float Stuck = 1e6f;

    /// <summary>How nearly the same direction, as a cosine, a patch must push in to be the one that it was in the last tick, after its bodies were moved apart.</summary>
    private const float SameNormal = 0.99f;

    /// <summary>How often the pile's pairs are gone through to push new overlaps apart, and to settle its velocities.</summary>
    private const int PushPasses = 8, SettlePasses = 4;

    /// <summary>
    /// How far a point may shift between two ticks, as a share of the smaller primitive's size, and still be the same point. As far may two primitives be from
    /// where their patch was found, across its normal, and still touch there.
    /// </summary>
    private const float SamePoint = 0.2f;

    private readonly PileSolver _solver = solver;
    private readonly Span<PilePair> _pairs = pairs.AsSpan(pile.FirstPair, pile.PairCount);
    private readonly Span<PileBody> _bodies = solver.Bodies.AsSpan(pile.FirstBody, pile.BodyRoom);
    private readonly Pile _pile = pile;
    private readonly float _seconds = (float)solver.Space.Seconds;

    /// <summary>
    /// How a contact answers: the speed per metre of overlap at which it parts the bodies, the share of a wrong speed it corrects at once, and the share of its
    /// push it forgets.
    /// </summary>
    private readonly record struct Stiffness(float Rate, float Share, float Forgotten)
    {
        internal static readonly Stiffness Rigid = new(0, 1, 0);

        internal static Stiffness Spring(float substep)
        {
            float omega = 2 * MathF.PI * Frequency, damped = 2 * Damping + substep * omega, stiff = substep * omega * damped;
            return new Stiffness(omega / damped, stiff / (1 + stiff), 1 / (1 + stiff));
        }
    }

    /// <summary>How the bodies of a pair stand, B from A, and how B goes on against A from there.</summary>
    private readonly record struct Approach(Vector3 Offset, Quaternion RotationA, Quaternion RotationB, Vector3 Motion);

    /// <summary>How B moves against A, and how both spin, in the world frame.</summary>
    private readonly record struct Speeds(Vector3 Linear, Vector3 SpinA, Vector3 SpinB);

    internal void Run()
    {
        Gather();
        float drive = Compare(out bool overlap);
        if (overlap) PushApart();

        int substeps = (int)MathF.Ceiling(_seconds / MaxSubstep - 1e-3f);
        float substep = _seconds / substeps;
        BeginSubsteps(substeps);
        if (overlap)
        {
            RefindInside();
            KeepShovedOverlaps();
        }

        Settle();
        Recall(drive);

        Stiffness spring = Stiffness.Spring(substep);
        for (int index = 0; index < substeps; index++)
        {
            foreach (ref PileBody body in _bodies) (body.Linear, body.Angular) = (body.Linear + body.LinearGain, body.Angular + body.AngularGain);
            Refind(index * substep, substep);
            Resume();
            Press(spring, substep);
            foreach (ref PileBody body in _bodies) (body.Moved, body.Turned) = (body.Moved + body.Linear * substep, body.Turned + body.Angular * substep);
            Relax(substep);
            CountImpulses();
        }

        Remember(drive, substeps);
        Settle();
        WriteBack();
    }

    private Span<Patch> PatchesOf(in PilePair pair) => _solver.Patches.AsSpan(pair.FirstPatch, pair.PatchCount);

    /// <summary>Finds the patches of every pair and the bodies they push on.</summary>
    private void Gather()
    {
        _bodies.Fill(new PileBody { Entry = -1 });
        int bodies = 1;
        foreach (ref PilePair pair in _pairs)
        {
            pair.PatchCount = 0;
            int a = BodyOf(pair.A, ref bodies), b = BodyOf(pair.B, ref bodies);
            FindPatches(ref pair, a, b);
        }
    }

    /// <summary>The body of an index entry, added to the pile if this is the first pair that names it.</summary>
    private int BodyOf(int entry, ref int count)
    {
        ref readonly BodyEntry from = ref _solver.Space.Bodies[entry];
        if (!from.IsRigid) return 0;
        ref int index = ref _solver.BodyOf[entry];
        if (index > 0) return index;

        index = count++;
        Matrix4x4 axes = Matrix4x4.CreateFromQuaternion(from.EndRotation);
        var x = new Vector3(axes.M11, axes.M12, axes.M13);
        var y = new Vector3(axes.M21, axes.M22, axes.M23);
        var z = new Vector3(axes.M31, axes.M32, axes.M33);
        Vector3 inverse = from.InverseInertia;
        _bodies[index] = new PileBody
        {
            Entry = entry,
            InverseMass = from.InverseMass,
            TurnX = x * (inverse.X * x.X) + y * (inverse.Y * y.X) + z * (inverse.Z * z.X),
            TurnY = x * (inverse.X * x.Y) + y * (inverse.Y * y.Y) + z * (inverse.Z * z.Y),
            TurnZ = x * (inverse.X * x.Z) + y * (inverse.Y * y.Z) + z * (inverse.Z * z.Z),
            Linear = from.Linear,
            Angular = Vector3.Transform(from.Angular, from.EndRotation),
        };
        return index;
    }

    /// <summary>The body of an index entry that some pair of the pile has named.</summary>
    private ref PileBody BodyAt(int entry) => ref _bodies[_solver.BodyOf[entry]];

    /// <summary>
    /// Finds where the primitives of a pair touch or nearly do. Ones that come together only in the course of the tick are taken as they stand at that moment,
    /// with the way they had left as their gap, so a body that crosses a hangar in one tick still lands flat on its far wall.
    /// </summary>
    private void FindPatches(ref PilePair pair, int bodyA, int bodyB)
    {
        PhysicsSpace space = _solver.Space;
        ShapeTable table = space.Table;
        ref readonly BodyEntry a = ref space.Bodies[pair.A];
        ref readonly BodyEntry b = ref space.Bodies[pair.B];
        ref readonly ShapeData shapeA = ref table.Shapes[a.Shape];
        ref readonly ShapeData shapeB = ref table.Shapes[b.Shape];
        var approach = new Approach(Between(a, b), a.StartRotation, b.StartRotation, b.Path - a.Path);
        var met = new Speeds(b.StartLinear - a.StartLinear, Vector3.Transform(a.StartAngular, a.StartRotation), Vector3.Transform(b.StartAngular, b.StartRotation));
        float reach = PhysicsSpace.NearReach(shapeA, shapeB);
        float friction = Response.CombineFriction(shapeA.Friction, shapeB.Friction), restitution = Response.CombineRestitution(shapeA.Restitution, shapeB.Restitution);

        var finder = new PatchFinder(this, _solver.Patches.AsSpan(pair.FirstPatch), approach, met, reach)
        {
            BodyA = bodyA, BodyB = bodyB, PathA = a.Path, Friction = friction, Restitution = restitution,
        };
        ShapeMath.VisitPieces(table, shapeA, a.StartRotation, shapeB, b.StartRotation, approach.Offset, approach.Motion, reach, ref finder);
        pair.PatchCount = finder.Count;
    }

    /// <summary>Makes a patch of every two primitives of a pair that touch or nearly do.</summary>
    private ref struct PatchFinder(PileStep step, Span<Patch> patches, Approach approach, Speeds met, float reach) : IPieceVisitor
    {
        private readonly PileStep _step = step;
        private readonly Span<Patch> _patches = patches;

        public required int BodyA, BodyB;
        public required float Friction, Restitution;

        /// <summary>How A goes on in the tick.</summary>
        public required Vector3 PathA;

        public int Count;

        public void Visit(scoped in WorldPrimitive a, int indexA, scoped in WorldPrimitive b, int indexB)
        {
            if (!Meet(a, b, approach, reach, out Manifold manifold, out SweepHit hit, out float tolerance)) return;

            ref Patch patch = ref _patches[Count++];
            patch = new Patch
            {
                BodyA = BodyA,
                BodyB = BodyB,
                PrimitiveA = indexA,
                PrimitiveB = indexB,
                Friction = Friction,
                Restitution = Restitution,
                Tolerance = tolerance,
                Size = MathF.Min(a.BoundRadius, b.BoundRadius),
                Time = hit.Time,
                Depth = hit.Depth,
                MovedA = PathA * hit.Time,
                Parted = approach.Motion * hit.Time,
            };
            _step.Fill(ref patch, manifold, approach.Offset + patch.Parted, -Vector3.Dot(patch.Parted, manifold.Normal), met);
        }
    }

    /// <summary>Where B stands from A when the tick begins.</summary>
    private static Vector3 Between(in BodyEntry a, in BodyEntry b) => new((float)(b.StartX - a.StartX), (float)(b.StartY - a.StartY), (float)(b.StartZ - a.StartZ));

    /// <summary>
    /// Whether two primitives are near each other as they stand, or meet as B goes on, and where they then touch. <paramref name="tolerance"/> is how
    /// far apart they may be there and still count as touching.
    /// </summary>
    private static bool Meet(in WorldPrimitive a, in WorldPrimitive b, in Approach approach, float reach, out Manifold manifold, out SweepHit hit, out float tolerance)
    {
        (manifold, tolerance) = (default, 0);
        if (!PrimitiveMath.Sweep(a, b, approach.Motion, 1, reach, out hit, out bool near) && !near) return false;
        WorldPrimitive then = b;
        then.Centre += approach.Motion * hit.Time;
        tolerance = PrimitiveMath.Tolerance(a, then);
        return Manifold.Find(a, then, MathF.Max(reach, tolerance), out manifold);
    }

    /// <summary>
    /// Fills a patch with the points of a manifold. <paramref name="offset"/> is where B stands from A when they touch there, <paramref name="wayLeft"/> how much
    /// farther apart they are now, and <paramref name="met"/> the speeds that a bounce returns.
    /// </summary>
    private void Fill(ref Patch patch, in Manifold manifold, Vector3 offset, float wayLeft, in Speeds met)
    {
        ref readonly PileBody a = ref _bodies[patch.BodyA];
        ref readonly PileBody b = ref _bodies[patch.BodyB];
        Vector3 normal = manifold.Normal, middle = Vector3.Zero;
        patch.Normal = normal;
        patch.Count = manifold.Count;
        patch.Gap = float.PositiveInfinity;
        for (int index = 0; index < manifold.Count; index++)
        {
            Vector3 leverA = manifold.Points[index].Position, leverB = leverA - offset;
            float gap = manifold.Points[index].Gap + wayLeft;
            ContactRow press = ContactRow.Along(a, b, leverA, leverB, normal);
            // A bounce returns the speed the bodies met at, not what this tick's forces alone add: a ship that thrusts against a wall lies still on it.
            float closing = -press.Speed(a, b), before = -Vector3.Dot(met.Linear + Vector3.Cross(met.SpinB, leverB) - Vector3.Cross(met.SpinA, leverA), normal);
            patch.Points[index] = new PatchPoint
            {
                Press = press,
                LeverA = leverA,
                LeverB = leverB,
                At = patch.MovedA + leverA,
                Gap = gap,
                Closing = closing,
                Bounce = patch.Restitution * MathF.Max(before, 0),
                Struck = gap <= patch.Tolerance && before > 0,
            };
            patch.Gap = MathF.Min(patch.Gap, gap);
            middle += leverA / manifold.Count;
        }

        Vector3 middleB = middle - offset, across = PrimitiveMath.SquareTo(normal);
        foreach (ref PatchPoint point in patch.Used) point.FromMiddle = Vector3.Distance(point.LeverA, middle);
        patch.SlideU = ContactRow.Along(a, b, middle, middleB, across);
        patch.SlideV = ContactRow.Along(a, b, middle, middleB, Vector3.Cross(normal, across));
        patch.Twist = ContactRow.About(a, b, normal);
    }

    /// <summary>
    /// Finds the patches again whose bodies are about to touch elsewhere than where the patch was found, because another push turned one of them away. A patch
    /// has no edges, so without this a body would be stopped by what it flies past. One that no longer touches anything keeps no points and is looked for again
    /// in every substep, because the next push may turn the body back.
    /// <para>
    /// It also finds those again whose bodies have turned against each other since. A craft that hits a deck with its nose falls over at once: its other end comes
    /// down where the patch has no point, and would go through the deck.
    /// </para>
    /// </summary>
    private void Refind(float elapsed, float substep)
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                ref readonly PileBody a = ref _bodies[patch.BodyA];
                ref readonly PileBody b = ref _bodies[patch.BodyB];
                if (patch.Count == 0) Refind(ref patch, pair, a, b, elapsed);
                else if (HasTurned(patch, a, b)) RefindTurned(ref patch, pair, a, b, elapsed);
                else if (!patch.HasPushed && patch.Depth == 0 && !IsWhereFound(patch, a, b) && IsReached(ref patch, a, b, substep)) Refind(ref patch, pair, a, b, elapsed);
            }
        }
    }

    /// <summary>Whether the bodies have turned so far against each other that a corner at the end of the smaller one is no longer where it was.</summary>
    private static bool HasTurned(in Patch patch, in PileBody a, in PileBody b) =>
        (b.Turned - patch.TurnedB - (a.Turned - patch.TurnedA)).LengthSquared() > SamePoint * SamePoint;

    /// <summary>
    /// Finds a patch again whose bodies have turned. The points that it still has go on pushing as they did. A point is the same if it has stayed in its place on
    /// the lighter body: a corner of a craft that slides over a deck does.
    /// </summary>
    private void RefindTurned(ref Patch patch, in PilePair pair, in PileBody a, in PileBody b, float elapsed)
    {
        Patch before = patch;
        Refind(ref patch, pair, a, b, elapsed);

        bool isOnA = a.InverseMass > b.InverseMass;
        Quaternion turn = isOnA ? PileBody.TurnBetween(before.TurnedA, a.Turned) : PileBody.TurnBetween(before.TurnedB, b.Turned);
        int known = 0;
        foreach (ref PatchPoint old in before.Used)
        {
            Vector3 at = Vector3.Transform(isOnA ? old.LeverA : old.LeverB, turn);
            int same = -1;
            float nearest = SamePoint * SamePoint * patch.Size * patch.Size;
            for (int index = 0; index < patch.Count; index++)
            {
                float distance = Vector3.DistanceSquared(at, isOnA ? patch.Points[index].LeverA : patch.Points[index].LeverB);
                if ((known & (1 << index)) == 0 && distance < nearest) (nearest, same) = (distance, index);
            }

            if (same < 0)
            {
                patch.Earlier.Add(old, before.Normal);
                continue;
            }

            known |= 1 << same;
            ref PatchPoint now = ref patch.Points[same];
            now.Press.Impulse = old.Press.Impulse;
            (now.At, now.Closing, now.Bounce, now.Struck, now.Total) = (old.At, old.Closing, old.Bounce, old.Struck, old.Total);
        }

        Vector3 slide = patch.Count > 0 ? before.SlideU.Direction * before.SlideU.Impulse + before.SlideV.Direction * before.SlideV.Impulse : Vector3.Zero;
        patch.SlideU.Impulse = Vector3.Dot(slide, patch.SlideU.Direction);
        patch.SlideV.Impulse = Vector3.Dot(slide, patch.SlideV.Direction);
        patch.Twist.Impulse = patch.Count > 0 ? before.Twist.Impulse : 0;
    }

    private static bool IsWhereFound(in Patch patch, in PileBody a, in PileBody b)
    {
        Vector3 off = b.Moved - a.Moved - patch.Parted;
        return Vector3.Cross(off, patch.Normal).LengthSquared() <= SamePoint * SamePoint * patch.Size * patch.Size;
    }

    /// <summary>
    /// Whether the patch may push in this substep. It holds the bodies back for the substep and then, from where they have got to, for the next one, so it does
    /// if they would reach one of its points within two.
    /// </summary>
    private static bool IsReached(ref Patch patch, in PileBody a, in PileBody b, float substep)
    {
        foreach (ref PatchPoint point in patch.Used)
            if (point.Press.Impulse > 0 || point.Gap + point.Press.Parted(a, b) + point.Press.Speed(a, b) * (2 * substep) <= 0)
                return true;
        return false;
    }

    private void Refind(ref Patch patch, in PilePair pair, in PileBody a, in PileBody b, float elapsed)
    {
        ShapeTable table = _solver.Space.Table;
        ref readonly BodyEntry entryA = ref _solver.Space.Bodies[pair.A];
        ref readonly BodyEntry entryB = ref _solver.Space.Bodies[pair.B];
        ref readonly ShapeData shapeA = ref table.Shapes[entryA.Shape];
        ref readonly ShapeData shapeB = ref table.Shapes[entryB.Shape];
        float left = _seconds - elapsed;
        Vector3 parted = b.Moved - a.Moved, speed = b.Linear - a.Linear;
        var approach = new Approach(Between(entryA, entryB) + parted, a.TurnedFrom(entryA.StartRotation), b.TurnedFrom(entryB.StartRotation), speed * left);

        WorldPrimitive primitiveA = WorldPrimitive.Place(table.PrimitivesOf(shapeA)[patch.PrimitiveA], Vector3.Zero, approach.RotationA);
        WorldPrimitive primitiveB = WorldPrimitive.Place(table.PrimitivesOf(shapeB)[patch.PrimitiveB], approach.Offset, approach.RotationB);
        float reach = PhysicsSpace.NearReach(shapeA, shapeB);
        if (!ShapeMath.MayTouch(primitiveB.Centre - primitiveA.Centre, approach.Motion, 1, primitiveA.BoundRadius + primitiveB.BoundRadius + reach)
            || !Meet(primitiveA, primitiveB, approach, reach, out Manifold manifold, out SweepHit hit, out _))
        {
            patch.Count = 0;
            return;
        }

        Vector3 until = approach.Motion * hit.Time;
        if (!patch.HasPushed && patch.Depth == 0) patch.Time = (elapsed + hit.Time * left) / _seconds;
        patch.MovedA = a.Moved + a.Linear * (hit.Time * left);
        (patch.TurnedA, patch.TurnedB) = (a.Turned, b.Turned);
        patch.Parted = parted + until;
        Fill(ref patch, manifold, approach.Offset + until, -Vector3.Dot(until, manifold.Normal), new Speeds(speed, a.Angular, b.Angular));
        // A gap counts from the beginning of the tick. An overlap found here is one that the bodies have not been moved out of yet. It is not for the contact to
        // part, which would give them a speed: the contact only keeps it from getting deeper.
        patch.Gap = float.PositiveInfinity;
        foreach (ref PatchPoint point in patch.Used)
        {
            point.Gap = MathF.Max(point.Gap, -MathF.Max(patch.Tolerance, pair.Pressed)) - point.Press.Parted(a, b);
            patch.Gap = MathF.Min(patch.Gap, point.Gap);
        }
    }

    /// <summary>
    /// Compares the pile with how the last tick left it. It says which bodies are in each other, so that they are moved apart. It also gives how hard the pile is
    /// driven together: the greatest speed at which points that were near before would close beyond the gap they have left.
    /// </summary>
    private float Compare(out bool overlap)
    {
        overlap = false;
        float drive = 0;
        int looked = 0;
        for (int index = 0; index < _pairs.Length; index++)
        {
            ref PilePair pair = ref _pairs[index];
            PairMemory memory = Recall(pair, out bool flipped);
            ReadOnlySpan<PatchMemory> memories = _solver.PatchesOf(memory);
            drive = MathF.Max(drive, DriveOf(pair, memories, flipped));
            if (!IsInside(ref pair, memory, memories, flipped, ref looked))
            {
                if (Overlaps(pair, Deep)) MarkWedged(pair);
                continue;
            }

            overlap = pair.IsInside = true;
            Describe(pair, ref ContactOf(index));
            pair.Distance = MathF.Min(pair.Left, MaxDrift * _seconds);
            if (!pair.GetsOut) continue;
            // Where B will stand it also touches other pieces of A, such as the floor beside a wall it was in. They must hold it if a third body pushes it another way.
            PileBody parted = BodyAt(pair.B);
            parted.Moved = pair.WayOut * pair.Distance;
            Refind(pair, BodyAt(pair.A), parted);
        }

        return drive;
    }

    /// <summary>Marks the lighter body of a pair as wedged in the other.</summary>
    private void MarkWedged(in PilePair pair)
    {
        ref PileBody a = ref BodyAt(pair.A);
        ref PileBody b = ref BodyAt(pair.B);
        if (a.InverseMass > b.InverseMass) a.IsWedged = true;
        else if (b.InverseMass > a.InverseMass) b.IsWedged = true;
    }

    /// <summary>
    /// How hard a pair is driven together. A new hit does not count, however fast it is, because it is over within the tick. So one that was near but did not press
    /// counts for at most twice what drove the pile in the last tick: it may have lost touch for a moment, or it may be about to hit.
    /// </summary>
    private float DriveOf(in PilePair pair, ReadOnlySpan<PatchMemory> memories, bool flipped)
    {
        float drive = 0;
        foreach (ref Patch patch in PatchesOf(pair))
        {
            int found = Find(memories, patch, flipped);
            if (found < 0) continue;
            float most = memories[found].HasPressed ? float.PositiveInfinity : 2 * memories[found].Drive;
            foreach (ref PatchPoint point in patch.Used) drive = MathF.Max(drive, MathF.Min(point.Closing - MathF.Max(point.Gap, 0) / _seconds, most));
        }

        return drive;
    }

    /// <summary>
    /// Whether the bodies of a pair are in each other and have to be moved apart, and by which way. They are if that is what the last tick did and they still
    /// overlap, if they got into an overlap since then, or if they are stuck. The slight overlap of a contact that presses is its own to part.
    /// </summary>
    private bool IsInside(ref PilePair pair, in PairMemory memory, ReadOnlySpan<PatchMemory> memories, bool flipped, ref int looked)
    {
        bool isStuck = IsStuck(ref pair, memory);
        if (memory.WayOut != Vector3.Zero && Overlaps(pair, 1))
        {
            ref readonly BodyEntry a = ref _solver.Space.Bodies[pair.A];
            ref readonly BodyEntry b = ref _solver.Space.Bodies[pair.B];
            pair.WayOut = Vector3.Transform(flipped ? -memory.WayOut : memory.WayOut, a.Entity == memory.Frame ? a.StartRotation : b.StartRotation);
            pair.Left = memory.End - Vector3.Dot(Between(a, b), pair.WayOut);
            if (pair.Left > 0) return true;
        }

        (pair.WayOut, pair.Left) = (Vector3.Zero, 0);
        if (!isStuck && !IsOverlapNew(pair, memories, flipped)) return false;
        if (looked > MaxLooked) return true;
        if (!FindWayOut(ref pair, isStuck, ref looked)) return false;
        pair.Pressed = MathF.Min(PressedOverlap(pair, memories, flipped), 0.5f * pair.Left);
        pair.Left -= pair.Pressed;
        return true;
    }

    /// <summary>How deep the bodies of a pair lay in each other at the end of the last tick, as far as that comes from pressing.</summary>
    private float PressedOverlap(in PilePair pair, ReadOnlySpan<PatchMemory> memories, bool flipped)
    {
        float least = float.PositiveInfinity;
        foreach (ref Patch patch in PatchesOf(pair))
        {
            if (patch.Gap >= -patch.Tolerance) continue;
            int found = Find(memories, patch, flipped);
            float pressed = found >= 0 && memories[found].HasPressed ? MathF.Max(-memories[found].Gap, 0) : 0;
            // Deeper than this, it is no longer pressing that keeps them in each other.
            least = MathF.Min(least, pressed <= Deep * patch.Tolerance ? pressed : 0);
        }

        return float.IsFinite(least) ? least : 0;
    }

    /// <summary>Whether any pieces of a pair overlap by more than some times what pieces that only touch may.</summary>
    private bool Overlaps(in PilePair pair, float times)
    {
        foreach (ref Patch patch in PatchesOf(pair))
            if (patch.Gap < -times * patch.Tolerance)
                return true;
        return false;
    }

    /// <summary>Whether the bodies of a pair got into an overlap since the last tick ended.</summary>
    private bool IsOverlapNew(in PilePair pair, ReadOnlySpan<PatchMemory> memories, bool flipped)
    {
        foreach (ref Patch patch in PatchesOf(pair))
        {
            int found = Find(memories, patch, flipped);
            if (patch.Gap < (found >= 0 ? MathF.Min(memories[found].Gap, 0) : 0) - patch.Tolerance) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the bodies of a pair are stuck in each other: far deeper than what pressing leaves, for a while, and without getting less so, because their
    /// contacts push against each other.
    /// </summary>
    private bool IsStuck(ref PilePair pair, in PairMemory memory)
    {
        (float overlap, float tolerance) = (0, 0);
        foreach (ref Patch patch in PatchesOf(pair))
            if (-patch.Gap > overlap)
                (overlap, tolerance) = (-patch.Gap, patch.Tolerance);

        if (overlap <= Deep * tolerance) return false;
        bool isLess = memory.LeastOverlap == 0 || overlap < 0.99f * memory.LeastOverlap;
        (pair.Memory.LeastOverlap, pair.Memory.StuckFor) = isLess ? (overlap, 0) : (memory.LeastOverlap, memory.StuckFor + _seconds);
        return pair.Memory.StuckFor > StuckTime;
    }

    /// <summary>
    /// Finds the one way by which the bodies of a pair get out of each other. The patches cannot tell it: each knows only the way out of its own two pieces, and
    /// where a body lies across two pieces of a hull, those ways may point against each other. False if they only touch, or if one is squeezed in a room of the
    /// other and should not leave it: then their patches part them, which also turns it. Bodies that are stuck take any way.
    /// </summary>
    private bool FindWayOut(ref PilePair pair, bool isStuck, ref int looked)
    {
        PhysicsSpace space = _solver.Space;
        ref readonly BodyEntry a = ref space.Bodies[pair.A];
        ref readonly BodyEntry b = ref space.Bodies[pair.B];
        var search = new WayOut(space.Table, space.Table.Shapes[a.Shape], a.StartRotation, space.Table.Shapes[b.Shape], b.StartRotation, Between(a, b));
        Vector3 way = search.Find(out int lookedNow);
        looked += lookedNow;
        if (way == Vector3.Zero) return false;
        // Only a much heavier hull has rooms for the other body to turn in.
        bool mayTurn = !isStuck && (PhysicsSpace.IsMuchLighter(a, b) || PhysicsSpace.IsMuchLighter(b, a));
        if (mayTurn && search.LeadsThrough(way)) return false;
        pair.Left = way.Length();
        pair.WayOut = way / pair.Left;
        return true;
    }

    /// <summary>
    /// Moves bodies that are in each other apart, each pair along its one way, and those that this would push others into along with them. The slight overlap of a
    /// contact that presses is its own to part.
    /// </summary>
    private void PushApart()
    {
        for (int pass = 0; pass < PushPasses; pass++)
        {
            foreach (ref PilePair pair in _pairs)
            {
                ref PileBody a = ref BodyAt(pair.A);
                ref PileBody b = ref BodyAt(pair.B);
                if (pair.Distance > 0) PushApart(ref a, ref b, pair.WayOut, pair.Distance, ref pair.Push);
                foreach (ref Patch patch in PatchesOf(pair))
                {
                    // What B still has to go through on its way out must not stop it.
                    float along = Vector3.Dot(patch.Normal, pair.WayOut);
                    if (patch.Count == 0 || (!pair.GetsOut && along < 0)) continue;
                    // Where B gets out it may overlap as much as its way out leaves it.
                    PushApart(ref a, ref b, patch.Normal, pair.GetsOut ? MathF.Min(-patch.Gap, along * pair.Distance) : -MathF.Max(patch.Gap, 0), ref patch.Push);
                }
            }
        }

        // A body that several others push goes no faster for it. What it does not get out of now is left for the next tick.
        float most = MaxDrift * _seconds;
        foreach (ref PileBody body in _bodies)
            if (body.Push.LengthSquared() > most * most)
                body.Push *= most / body.Push.Length();
    }

    /// <summary>Pushes B from A until it has gone at least <paramref name="least"/> along a direction. Later passes take back what turned out too much.</summary>
    private static void PushApart(ref PileBody a, ref PileBody b, Vector3 direction, float least, ref float push)
    {
        float missing = least - Vector3.Dot(b.Push - a.Push, direction), before = push;
        push = MathF.Max(before + missing / (a.InverseMass + b.InverseMass), 0);
        a.Push -= direction * ((push - before) * a.InverseMass);
        b.Push += direction * ((push - before) * b.InverseMass);
    }

    /// <summary>
    /// Finds the patches again of bodies that are in each other, where the pushes of the whole pile have taken them. A small body that does not get out of a big
    /// one yet is held like a part of it. Otherwise it would slide and turn in it, mostly deeper, while a hull that was hit is thrown about.
    /// </summary>
    private void RefindInside()
    {
        BodyEntry[] entries = _solver.Space.Bodies;
        foreach (ref PilePair pair in _pairs)
        {
            if (!pair.IsInside) continue;
            Refind(pair, BodyAt(pair.A), BodyAt(pair.B));
            if (!pair.StaysInside || !(PhysicsSpace.IsMuchLighter(entries[pair.A], entries[pair.B]) || PhysicsSpace.IsMuchLighter(entries[pair.B], entries[pair.A]))) continue;
            foreach (ref Patch patch in PatchesOf(pair)) patch.Friction = Stuck;
            MarkWedged(pair);
        }
    }

    /// <summary>
    /// Takes from the contacts the overlaps into which bodies that drift apart have shoved others, because there was no room for all of them. A contact would part
    /// such an overlap by giving the bodies a speed. Here it only keeps it from getting deeper, and the next tick finds a new overlap, of which the bodies drift out.
    /// What a contact had to part before is still its own.
    /// </summary>
    private void KeepShovedOverlaps()
    {
        foreach (ref PilePair pair in _pairs)
        {
            if (pair.IsInside) continue;
            foreach (ref Patch patch in PatchesOf(pair))
            {
                foreach (ref PatchPoint point in patch.Used)
                {
                    float shoved = point.Press.Parted(_bodies[patch.BodyA], _bodies[patch.BodyB]), own = MathF.Min(point.Gap, -patch.Tolerance);
                    point.Gap = MathF.Max(point.Gap, own - shoved);
                }
            }
        }
    }

    /// <summary>
    /// Finds all patches of a pair again as its bodies have been pushed. Their old ones pushed where the pieces overlapped, and would go on doing so.
    /// </summary>
    private void Refind(in PilePair pair, in PileBody a, in PileBody b)
    {
        foreach (ref Patch patch in PatchesOf(pair))
        {
            patch.Depth = 0;
            Refind(ref patch, pair, a, b, 0);
        }
    }

    /// <summary>
    /// Takes every body back to the momentum it began the tick with, and spreads what the tick's forces added over the substeps. The spin is the one that this
    /// momentum means at the rotation the pile is solved at, where the tick's free motion ends. The spin the body began with belongs to the rotation it had then,
    /// and the difference between the two is no force: added as one, it would give energy to a long body that tumbles.
    /// </summary>
    private void BeginSubsteps(int substeps)
    {
        foreach (ref PileBody body in _bodies)
        {
            if (body.Entry < 0) continue;
            ref readonly BodyEntry entry = ref _solver.Space.Bodies[body.Entry];
            Vector3 angular = body.TurnFrom(Vector3.Transform(entry.StartAngular / entry.InverseInertia, entry.StartRotation));
            (body.LinearGain, body.AngularGain) = ((body.Linear - entry.StartLinear) / substeps, (body.Angular - angular) / substeps);
            body.FreeTurn = (angular + body.AngularGain * ((substeps + 1) * 0.5f)) * _seconds;
            (body.Linear, body.Angular, body.Moved) = (entry.StartLinear, angular, body.Push);
        }
    }

    /// <summary>
    /// Gives the points that were struck their bounce: it changes all the impulse they have had in the tick, never to a pull, so they part at that speed. For
    /// points at rest that speed is zero, and this takes away what speed the substeps left between them. Bodies that something else has parted since no longer
    /// touch, so what they had is not taken back.
    /// </summary>
    private void Settle()
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                float far = SamePoint * patch.Size;
                foreach (ref PatchPoint point in patch.Used) point.HasParted = point.Gap + point.Press.Parted(_bodies[patch.BodyA], _bodies[patch.BodyB]) > far;
            }
        }

        for (int pass = 0; pass < SettlePasses; pass++)
        {
            foreach (ref PilePair pair in _pairs)
            {
                foreach (ref Patch patch in PatchesOf(pair))
                {
                    ref PileBody a = ref _bodies[patch.BodyA];
                    ref PileBody b = ref _bodies[patch.BodyB];
                    foreach (ref PatchPoint point in patch.Used)
                    {
                        if (!point.Struck) continue;
                        float total = MathF.Max(point.Total + (point.Bounce - point.Press.Speed(a, b)) * point.Press.Mass, point.HasParted ? point.Total : 0);
                        point.Press.Push(ref a, ref b, total - point.Total);
                        point.Total = total;
                        patch.HasPushed |= total > 0;
                    }
                }
            }
        }

        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                foreach (ref PatchPoint point in patch.Used)
                {
                    if (!point.Struck) continue;
                    (point.Struck, point.Bounce) = (false, 0);
                }
            }
        }
    }

    private PairMemory Recall(in PilePair pair, out bool flipped)
    {
        BodyEntry[] entries = _solver.Space.Bodies;
        return _solver.Recall(entries[pair.A].Entity, entries[pair.B].Entity, out flipped);
    }

    private static int Find(ReadOnlySpan<PatchMemory> memories, in Patch patch, bool flipped)
    {
        for (int index = 0; index < memories.Length; index++)
        {
            ref readonly PatchMemory memory = ref memories[index];
            if (flipped ? memory.PrimitiveA == patch.PrimitiveB && memory.PrimitiveB == patch.PrimitiveA : memory.PrimitiveA == patch.PrimitiveA && memory.PrimitiveB == patch.PrimitiveB)
                return index;
        }

        return -1;
    }

    /// <summary>
    /// Starts every patch from the push it ended the last tick with. A pile that is driven together less hard than then, because the thrust behind it ended,
    /// starts with as much less, or the push would throw it apart.
    /// </summary>
    private void Recall(float drive)
    {
        BodyEntry[] entries = _solver.Space.Bodies;
        foreach (ref PilePair pair in _pairs)
        {
            PairMemory memory = Recall(pair, out bool flipped);
            // What keeps two bodies from going deeper into each other is not what holds them once they are out.
            if (memory.WayOut != Vector3.Zero || (pair.IsInside && !pair.GetsOut)) continue;
            ReadOnlySpan<PatchMemory> memories = _solver.PatchesOf(memory);
            Quaternion frame = entries[flipped ? pair.B : pair.A].StartRotation;
            foreach (ref Patch patch in PatchesOf(pair))
            {
                int found = Find(memories, patch, flipped);
                if (found < 0) continue;
                // A patch of bodies that were just moved may be in another place, where it pushes in another direction.
                if (pair.IsInside && Vector3.Dot(Vector3.Transform(memories[found].Normal, frame), flipped ? -patch.Normal : patch.Normal) < SameNormal) continue;
                Recall(ref patch, memories[found], flipped, frame, memories[found].Drive > drive ? drive / memories[found].Drive : 1);
            }
        }
    }

    /// <summary>
    /// Finds the remembered push of each point by where it was on the body, and shares out what is left over among the points that are new, so the patch as a
    /// whole presses as hard as before.
    /// </summary>
    private static void Recall(ref Patch patch, in PatchMemory memory, bool flipped, Quaternion frame, float share)
    {
        Quaternion toFrame = Quaternion.Conjugate(frame);
        float farthest = SamePoint * SamePoint * patch.Size * patch.Size, left = 0;
        for (int index = 0; index < memory.Count; index++) left += memory.Points[index].Impulse;

        int used = 0, known = 0;
        for (int index = 0; index < patch.Count; index++)
        {
            ref PatchPoint point = ref patch.Points[index];
            Vector3 at = Vector3.Transform(flipped ? point.LeverB : point.LeverA, toFrame);
            int best = -1;
            float nearest = farthest;
            for (int old = 0; old < memory.Count; old++)
            {
                float distance = Vector3.DistanceSquared(at, memory.Points[old].At);
                if ((used & (1 << old)) == 0 && distance < nearest) (nearest, best) = (distance, old);
            }

            if (best < 0) continue;
            used |= 1 << best;
            known |= 1 << index;
            point.Press.Impulse = share * memory.Points[best].Impulse;
            left -= memory.Points[best].Impulse;
        }

        int unknown = patch.Count - BitOperations.PopCount((uint)known);
        for (int index = 0; index < patch.Count; index++)
            if ((known & (1 << index)) == 0)
                patch.Points[index].Press.Impulse = share * MathF.Max(left, 0) / unknown;

        Vector3 slide = Vector3.Transform(memory.Slide, frame) * (flipped ? -share : share);
        patch.SlideU.Impulse = Vector3.Dot(slide, patch.SlideU.Direction);
        patch.SlideV.Impulse = Vector3.Dot(slide, patch.SlideV.Direction);
        patch.Twist.Impulse = share * memory.Twist;
    }

    /// <summary>
    /// Begins a substep with the pushes of the one before. Those on a body that is wedged are limited: it cannot give way to everything that pushes it, so they
    /// would grow from substep to substep, until they fling it away.
    /// </summary>
    private void Resume()
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                ref PileBody a = ref _bodies[patch.BodyA];
                ref PileBody b = ref _bodies[patch.BodyB];
                if (a.IsWedged || b.IsWedged) Limit(ref patch);
                foreach (ref PatchPoint point in patch.Used) point.Press.Push(ref a, ref b, point.Press.Impulse);
                patch.SlideU.Push(ref a, ref b, patch.SlideU.Impulse);
                patch.SlideV.Push(ref a, ref b, patch.SlideV.Impulse);
                patch.Twist.Push(ref a, ref b, patch.Twist.Impulse);
            }
        }
    }

    /// <summary>Limits each push of a patch to what changes the speed there by <see cref="MaxDrift"/>.</summary>
    private static void Limit(ref Patch patch)
    {
        foreach (ref PatchPoint point in patch.Used) Limit(ref point.Press, MaxDrift);
        Limit(ref patch.SlideU, MaxDrift);
        Limit(ref patch.SlideV, MaxDrift);
        Limit(ref patch.Twist, MaxDrift / patch.Size);
    }

    private static void Limit(ref ContactRow row, float speed) => row.Impulse = Math.Clamp(row.Impulse, -speed * row.Mass, speed * row.Mass);

    private void Press(in Stiffness spring, float substep)
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                ref PileBody a = ref _bodies[patch.BodyA];
                ref PileBody b = ref _bodies[patch.BodyB];
                Press(ref patch, ref a, ref b, spring, substep);
                Hold(ref patch, ref a, ref b);
            }
        }
    }

    /// <summary>
    /// Takes away the speed the springs gave the bodies to part their overlaps, once they have moved by it. It goes through the pairs backward, so an error does
    /// not always run the same way, and leaves friction as it is: that belongs to the push of the springs, part of which this takes back.
    /// </summary>
    private void Relax(float substep)
    {
        for (int index = _pairs.Length - 1; index >= 0; index--)
        {
            foreach (ref Patch patch in PatchesOf(_pairs[index])) Press(ref patch, ref _bodies[patch.BodyA], ref _bodies[patch.BodyB], Stiffness.Rigid, substep);
        }
    }

    private static void Press(ref Patch patch, ref PileBody a, ref PileBody b, in Stiffness stiffness, float substep)
    {
        foreach (ref PatchPoint point in patch.Used)
        {
            float gap = point.Gap + point.Press.Parted(a, b), speed = point.Press.Speed(a, b), before = point.Press.Impulse;
            // Across a gap the bodies may close just fast enough to meet at the end of the substep.
            float allowed = gap > 0 ? gap / substep : gap * stiffness.Rate;
            float wanted = before * (1 - stiffness.Forgotten) - point.Press.Mass * stiffness.Share * (speed + allowed);
            float most = before + point.Press.Mass * (MathF.Min(Recovery * MathF.Max(-gap - patch.Tolerance, 0), MaxDrift) - speed);
            point.Press.PushTo(ref a, ref b, MathF.Max(MathF.Min(wanted, most), 0));
        }
    }

    /// <summary>Lets friction stop the patch from sliding and turning, as far as the push on its points allows.</summary>
    private static void Hold(ref Patch patch, ref PileBody a, ref PileBody b)
    {
        float pressed = 0, turning = 0;
        foreach (ref PatchPoint point in patch.Used)
        {
            pressed += point.Press.Impulse;
            turning += point.Press.Impulse * point.FromMiddle;
        }

        patch.HasPushed |= pressed > 0;
        float slideU = patch.SlideU.Impulse - patch.SlideU.Speed(a, b) * patch.SlideU.Mass, slideV = patch.SlideV.Impulse - patch.SlideV.Speed(a, b) * patch.SlideV.Mass;
        float slide = MathF.Sqrt(slideU * slideU + slideV * slideV), limit = patch.Friction * pressed;
        if (slide > limit) (slideU, slideV) = (slideU * limit / slide, slideV * limit / slide);
        patch.SlideU.PushTo(ref a, ref b, slideU);
        patch.SlideV.PushTo(ref a, ref b, slideV);

        float twist = patch.Twist.Impulse - patch.Twist.Speed(a, b) * patch.Twist.Mass, twistLimit = patch.Friction * turning;
        patch.Twist.PushTo(ref a, ref b, Math.Clamp(twist, -twistLimit, twistLimit));
    }

    private void CountImpulses()
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                foreach (ref PatchPoint point in patch.Used)
                {
                    if (point.Press.Impulse == 0) continue;
                    point.Total += point.Press.Impulse;
                    point.Struck = patch.HasPushed = true;
                }
            }
        }
    }

    /// <summary>
    /// Keeps the pushes of the last substep for the next tick. One that ended the tick at less than half or more than twice its mean was still changing, because a
    /// hit passed through it, and says little of what comes next, so the less of it is kept the more it changed. Patches the hit did not reach keep theirs whole.
    /// </summary>
    private void Remember(float drive, int substeps)
    {
        BodyEntry[] entries = _solver.Space.Bodies;
        foreach (ref PilePair pair in _pairs)
        {
            Quaternion toFrame = Quaternion.Conjugate(entries[pair.A].StartRotation);
            Span<Patch> patches = PatchesOf(pair);
            (pair.Memory.First, pair.Memory.Count) = (pair.FirstPatch, pair.PatchCount);
            if (pair.IsInside && !pair.GetsOut) RememberWayOut(ref pair);
            for (int index = 0; index < patches.Length; index++)
            {
                ref Patch patch = ref patches[index];
                ref PatchMemory memory = ref _solver.Memory[pair.FirstPatch + index];
                memory.PrimitiveA = patch.PrimitiveA;
                memory.PrimitiveB = patch.PrimitiveB;
                memory.Count = patch.Count;
                memory.Drive = drive;
                memory.Normal = Vector3.Transform(patch.Normal, toFrame);
                memory.Gap = float.PositiveInfinity;
                float last = 0, usual = 0;
                foreach (ref PatchPoint point in patch.Used) (last, usual) = (last + point.Press.Impulse, usual + point.Total / substeps);
                float share = last > 0 ? MathF.Min(2 * MathF.Min(last, usual) / MathF.Max(last, usual), 1) : 0;
                memory.HasPressed = last > 0;
                for (int at = 0; at < patch.Count; at++)
                {
                    ref readonly PatchPoint point = ref patch.Points[at];
                    memory.Points[at] = new PointMemory { At = Vector3.Transform(point.LeverA, toFrame), Impulse = point.Press.Impulse * share };
                    memory.Gap = MathF.Min(memory.Gap, point.Gap + point.Press.Parted(_bodies[patch.BodyA], _bodies[patch.BodyB]));
                }

                // Bodies that are in each other are kept from going deeper as if they only touched, so how deep they are must not count as the contact's own.
                if (pair.IsInside && memory.Gap <= -MathF.Max(patch.Tolerance, pair.Pressed)) memory.Gap = 0;
                memory.Slide = Vector3.Transform(patch.SlideU.Direction * patch.SlideU.Impulse + patch.SlideV.Direction * patch.SlideV.Impulse, toFrame) * share;
                memory.Twist = patch.Twist.Impulse * share;
            }
        }
    }

    /// <summary>Keeps the way out of bodies that need more ticks for it.</summary>
    private void RememberWayOut(ref PilePair pair)
    {
        ref readonly BodyEntry a = ref _solver.Space.Bodies[pair.A];
        ref readonly BodyEntry b = ref _solver.Space.Bodies[pair.B];
        ref readonly BodyEntry heavier = ref a.InverseMass <= b.InverseMass ? ref a : ref b;
        pair.Memory.Frame = heavier.Entity;
        pair.Memory.WayOut = Vector3.Transform(pair.WayOut, Quaternion.Conjugate(heavier.StartRotation));
        pair.Memory.End = pair.Left + Vector3.Dot(Between(a, b), pair.WayOut);
    }

    /// <summary>Gives every pair its contact, and the bodies that something pushed their new paths and velocities. The others keep what the motion step gave them.</summary>
    private void WriteBack()
    {
        for (int index = 0; index < _pairs.Length; index++)
        {
            ref PilePair pair = ref _pairs[index];
            pair.HasContact = Report(pair, ref ContactOf(index));
            if (!pair.HasContact) continue;
            foreach (ref Patch patch in PatchesOf(pair)) _bodies[patch.BodyA].IsPushed = _bodies[patch.BodyB].IsPushed = true;
        }

        foreach (ref PileBody body in _bodies)
        {
            if (body.Entry < 0) continue;
            if (body.IsPushed || body.Push != Vector3.Zero) WriteBack(body, ref _solver.Space.Bodies[body.Entry]);
            else body.Entry = -1;
        }
    }

    private static void WriteBack(in PileBody body, ref BodyEntry entry)
    {
        entry.ContactTime = 0;
        entry.Path = body.Moved;
        entry.Push = body.Push;
        entry.Linear = body.Linear;

        // The solver turns a body at a steady spin, but a long one that tumbles changes its spin on the way. So only what the contacts turned it is added to where
        // its free motion ends. The angular velocity goes with the momentum it has there, or a body that is not round would gain or lose some by turning.
        Vector3 spin = Vector3.Transform(body.Angular, Quaternion.Conjugate(entry.EndRotation));
        Vector3 momentum = Vector3.Transform(spin / entry.InverseInertia, entry.EndRotation);
        entry.EndRotation = body.TurnedByContacts(entry.EndRotation);
        entry.Angular = Vector3.Transform(momentum, Quaternion.Conjugate(entry.EndRotation)) * entry.InverseInertia;

        // A hard hit on a long body can still turn it so far that the same momentum means more energy. Turning adds none, so the spin is held to what it had.
        float had = SpinEnergy(spin, entry.InverseInertia), has = SpinEnergy(entry.Angular, entry.InverseInertia);
        if (has > had) entry.Angular *= MathF.Sqrt(had / has);
    }

    /// <summary>Twice the energy of a spin in the body's own frame.</summary>
    private static float SpinEnergy(Vector3 angular, Vector3 inverseInertia) => Vector3.Dot(angular * angular, Vector3.One / inverseInertia);

    /// <summary>The contact of a pair, by its place in the pile.</summary>
    private ref Contact ContactOf(int pair) => ref _solver.Contacts[_pile.FirstPair + pair];

    /// <summary>The contact of bodies that are in each other, before they are moved: where and how they overlap most.</summary>
    private void Describe(in PilePair pair, ref Contact contact)
    {
        ref readonly BodyEntry a = ref _solver.Space.Bodies[pair.A];
        contact = new Contact { A = a.Entity, B = _solver.Space.Bodies[pair.B].Entity };
        float smallestGap = 0;
        foreach (ref Patch patch in PatchesOf(pair))
        {
            contact.Depth = MathF.Max(contact.Depth, patch.Depth);
            foreach (ref PatchPoint point in patch.Used)
            {
                if (point.Gap >= smallestGap) continue;
                smallestGap = point.Gap;
                Place(ref contact, a, point.LeverA, point.Closing);
                (contact.NormalX, contact.NormalY, contact.NormalZ) = (patch.Normal.X, patch.Normal.Y, patch.Normal.Z);
            }
        }
    }

    /// <summary>
    /// The contact of a pair, which stands where the bodies pressed hardest or, if they did not press, where they overlapped most. False when they did neither.
    /// That of bodies which are in each other already says where they overlap.
    /// </summary>
    private bool Report(in PilePair pair, ref Contact contact)
    {
        ref readonly BodyEntry a = ref _solver.Space.Bodies[pair.A];
        bool touched = pair.IsInside;
        if (!touched) contact = new Contact { A = a.Entity, B = _solver.Space.Bodies[pair.B].Entity, Time = 1 };
        float hardest = 0, smallestGap = touched ? float.NegativeInfinity : float.PositiveInfinity;
        var normal = new Vector3(contact.NormalX, contact.NormalY, contact.NormalZ);
        foreach (ref Patch patch in PatchesOf(pair))
        {
            if (!patch.HasPushed && patch.Depth == 0) continue;
            touched = true;
            (contact.Time, contact.Depth) = (MathF.Min(contact.Time, patch.Time), MathF.Max(contact.Depth, patch.Depth));
            if (patch.Earlier.Hardest > hardest)
            {
                Place(ref contact, a, patch.Earlier.At, patch.Earlier.Closing);
                (hardest, normal) = (patch.Earlier.Hardest, patch.Earlier.Normal);
            }

            foreach (ref PatchPoint point in patch.Used)
            {
                if (point.Total > hardest || (hardest == 0 && point.Gap < smallestGap))
                {
                    Place(ref contact, a, point.At, point.Closing);
                    normal = patch.Normal;
                }

                (hardest, smallestGap) = (MathF.Max(hardest, point.Total), MathF.Min(smallestGap, point.Gap));
            }
        }

        // The pieces of the pair may push in different directions, such as the floor and the wall of a corner. Only what goes along the normal counts.
        (contact.NormalX, contact.NormalY, contact.NormalZ) = (normal.X, normal.Y, normal.Z);
        foreach (ref Patch patch in PatchesOf(pair))
        {
            contact.NormalImpulse += MathF.Max(Vector3.Dot(patch.Earlier.Impulse, normal), 0);
            float along = MathF.Max(Vector3.Dot(patch.Normal, normal), 0);
            foreach (ref PatchPoint point in patch.Used) contact.NormalImpulse += point.Total * along;
        }

        return touched;
    }

    /// <summary>Puts a contact at a point of body A, given from where A's origin is when the tick begins.</summary>
    private static void Place(ref Contact contact, in BodyEntry a, Vector3 at, float closing)
    {
        (contact.PointX, contact.PointY, contact.PointZ) = (a.StartX + at.X, a.StartY + at.Y, a.StartZ + at.Z);
        contact.ClosingSpeed = closing;
    }
}
