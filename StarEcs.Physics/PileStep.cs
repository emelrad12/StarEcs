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
    /// ever stops bodies, so a pile does not fly apart when what presses it together ends.
    /// </summary>
    private const float Recovery = 2;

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

        ReadOnlySpan<PrimitiveData> primitivesA = table.PrimitivesOf(shapeA), primitivesB = table.PrimitivesOf(shapeB);
        for (int indexA = 0; indexA < primitivesA.Length; indexA++)
        {
            WorldPrimitive primitiveA = WorldPrimitive.Place(primitivesA[indexA], Vector3.Zero, a.StartRotation);
            for (int indexB = 0; indexB < primitivesB.Length; indexB++)
            {
                if (!Meet(primitiveA, primitivesB[indexB], approach, reach, out WorldPrimitive primitiveB, out Manifold manifold, out SweepHit hit)) continue;

                ref Patch patch = ref _solver.Patches[pair.FirstPatch + pair.PatchCount++];
                patch = new Patch
                {
                    BodyA = bodyA,
                    BodyB = bodyB,
                    PrimitiveA = indexA,
                    PrimitiveB = indexB,
                    Friction = friction,
                    Restitution = restitution,
                    Tolerance = PrimitiveMath.Tolerance(primitiveA, primitiveB),
                    Size = MathF.Min(primitiveA.BoundRadius, primitiveB.BoundRadius),
                    Time = hit.Time,
                    Depth = hit.Depth,
                    MovedA = a.Path * hit.Time,
                    Parted = approach.Motion * hit.Time,
                };
                Fill(ref patch, manifold, approach.Offset + patch.Parted, -Vector3.Dot(patch.Parted, manifold.Normal), met);
            }
        }
    }

    /// <summary>Where B stands from A when the tick begins.</summary>
    private static Vector3 Between(in BodyEntry a, in BodyEntry b) => new((float)(b.StartX - a.StartX), (float)(b.StartY - a.StartY), (float)(b.StartZ - a.StartZ));

    /// <summary>
    /// Whether two primitives are near each other as they stand, or meet as B goes on, and where they then touch. <paramref name="b"/> is B's as it stands at
    /// that moment.
    /// </summary>
    private static bool Meet(in WorldPrimitive a, in PrimitiveData dataB, in Approach approach, float reach, out WorldPrimitive b, out Manifold manifold, out SweepHit hit)
    {
        (b, manifold, hit) = (default, default, default);
        Vector3 centreB = approach.Offset + Vector3.Transform(dataB.Centre, approach.RotationB);
        if (!ShapeMath.MayTouch(centreB - a.Centre, approach.Motion, 1, a.BoundRadius + dataB.BoundRadius + reach)) return false;

        b = WorldPrimitive.Place(dataB, approach.Offset, approach.RotationB);
        if (!PrimitiveMath.Sweep(a, b, approach.Motion, 1, reach, out hit, out bool near) && !near) return false;
        b.Centre += approach.Motion * hit.Time;
        return Manifold.Find(a, b, MathF.Max(reach, PrimitiveMath.Tolerance(a, b)), out manifold);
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
    /// </summary>
    private void Refind(float elapsed, float substep)
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                if (patch.HasPushed || patch.Depth > 0) continue;
                ref readonly PileBody a = ref _bodies[patch.BodyA];
                ref readonly PileBody b = ref _bodies[patch.BodyB];
                if (patch.Count == 0 || (!IsWhereFound(patch, a, b) && IsReached(ref patch, a, b, substep))) Refind(ref patch, pair, a, b, elapsed);
            }
        }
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
        if (!Meet(primitiveA, table.PrimitivesOf(shapeB)[patch.PrimitiveB], approach, PhysicsSpace.NearReach(shapeA, shapeB), out _, out Manifold manifold, out SweepHit hit))
        {
            patch.Count = 0;
            return;
        }

        Vector3 until = approach.Motion * hit.Time;
        patch.Time = (elapsed + hit.Time * left) / _seconds;
        patch.MovedA = a.Moved + a.Linear * (hit.Time * left);
        patch.Parted = parted + until;
        Fill(ref patch, manifold, approach.Offset + until, -Vector3.Dot(until, manifold.Normal), new Speeds(speed, a.Angular, b.Angular));
        // A gap counts from the beginning of the tick.
        foreach (ref PatchPoint point in patch.Used) point.Gap -= point.Press.Parted(a, b);
    }

    /// <summary>
    /// Compares the patches with those of the last tick. It says which overlaps are new, so that they are pushed apart: those that were not there when the last
    /// tick ended, or not as deep, such as that of a body that was spawned inside another or has turned into it. The overlap that a contact had at the end of the
    /// last tick is its own to part. It also gives how hard the pile is driven together: the greatest speed at which points that were near before would close
    /// beyond the gap they have left. A new hit does not count, however fast it is, because it is over within the tick. So one that was near but did not press
    /// counts for at most twice what drove the pile in the last tick: it may have lost touch for a moment, or it may be about to hit.
    /// </summary>
    private float Compare(out bool overlap)
    {
        overlap = false;
        float drive = 0;
        foreach (ref PilePair pair in _pairs)
        {
            ReadOnlySpan<PatchMemory> memories = Recall(pair, out bool flipped);
            foreach (ref Patch patch in PatchesOf(pair))
            {
                int found = Find(memories, patch, flipped);
                float own = found >= 0 ? MathF.Min(memories[found].Gap, 0) : 0;
                bool isNew = patch.Gap < own - patch.Tolerance;
                patch.LeastGap = isNew ? own : MathF.Min(patch.Gap, 0);
                overlap |= isNew;

                if (found < 0) continue;
                float most = memories[found].HasPressed ? float.PositiveInfinity : 2 * memories[found].Drive;
                foreach (ref PatchPoint point in patch.Used) drive = MathF.Max(drive, MathF.Min(point.Closing - MathF.Max(point.Gap, 0) / _seconds, most));
            }
        }

        return drive;
    }

    /// <summary>Pushes overlapping bodies apart as far as their patches allow no overlap.</summary>
    private void PushApart()
    {
        for (int pass = 0; pass < PushPasses; pass++)
        {
            foreach (ref PilePair pair in _pairs)
            {
                foreach (ref Patch patch in PatchesOf(pair))
                {
                    ref PileBody a = ref _bodies[patch.BodyA];
                    ref PileBody b = ref _bodies[patch.BodyB];
                    float missing = patch.LeastGap - patch.Gap - Vector3.Dot(b.Push - a.Push, patch.Normal);
                    float push = MathF.Max(patch.Push + missing / (a.InverseMass + b.InverseMass), 0), change = push - patch.Push;
                    patch.Push = push;
                    a.Push -= patch.Normal * (change * a.InverseMass);
                    b.Push += patch.Normal * (change * b.InverseMass);
                }
            }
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

    private ReadOnlySpan<PatchMemory> Recall(in PilePair pair, out bool flipped)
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
            ReadOnlySpan<PatchMemory> memories = Recall(pair, out bool flipped);
            if (memories.IsEmpty) continue;
            Quaternion frame = entries[flipped ? pair.B : pair.A].StartRotation;
            foreach (ref Patch patch in PatchesOf(pair))
            {
                int found = Find(memories, patch, flipped);
                if (found >= 0) Recall(ref patch, memories[found], flipped, frame, memories[found].Drive > drive ? drive / memories[found].Drive : 1);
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

    /// <summary>Begins a substep with the pushes of the one before.</summary>
    private void Resume()
    {
        foreach (ref PilePair pair in _pairs)
        {
            foreach (ref Patch patch in PatchesOf(pair))
            {
                ref PileBody a = ref _bodies[patch.BodyA];
                ref PileBody b = ref _bodies[patch.BodyB];
                foreach (ref PatchPoint point in patch.Used) point.Press.Push(ref a, ref b, point.Press.Impulse);
                patch.SlideU.Push(ref a, ref b, patch.SlideU.Impulse);
                patch.SlideV.Push(ref a, ref b, patch.SlideV.Impulse);
                patch.Twist.Push(ref a, ref b, patch.Twist.Impulse);
            }
        }
    }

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
            float most = before + point.Press.Mass * (Recovery * MathF.Max(-gap - patch.Tolerance, 0) - speed);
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
            for (int index = 0; index < patches.Length; index++)
            {
                ref Patch patch = ref patches[index];
                ref PatchMemory memory = ref _solver.Memory[pair.FirstPatch + index];
                memory.PrimitiveA = patch.PrimitiveA;
                memory.PrimitiveB = patch.PrimitiveB;
                memory.Count = patch.Count;
                memory.Drive = drive;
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

                memory.Slide = Vector3.Transform(patch.SlideU.Direction * patch.SlideU.Impulse + patch.SlideV.Direction * patch.SlideV.Impulse, toFrame) * share;
                memory.Twist = patch.Twist.Impulse * share;
            }
        }
    }

    /// <summary>Gives every pair its contact, and the bodies that something pushed their new paths and velocities. The others keep what the motion step gave them.</summary>
    private void WriteBack()
    {
        for (int index = 0; index < _pairs.Length; index++)
        {
            ref PilePair pair = ref _pairs[index];
            pair.HasContact = Report(pair, out _solver.Contacts[_pile.FirstPair + index]);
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

    /// <summary>
    /// The contact of a pair, which stands where the bodies pressed hardest or, if they did not press, where they overlapped most. False when they did neither.
    /// </summary>
    private bool Report(in PilePair pair, out Contact contact)
    {
        ref readonly BodyEntry a = ref _solver.Space.Bodies[pair.A];
        contact = new Contact { A = a.Entity, B = _solver.Space.Bodies[pair.B].Entity, Time = 1 };
        float hardest = 0, smallestGap = float.PositiveInfinity;
        Vector3 normal = Vector3.Zero;
        bool touched = false;
        foreach (ref Patch patch in PatchesOf(pair))
        {
            if (!patch.HasPushed && patch.Depth == 0) continue;
            touched = true;
            (contact.Time, contact.Depth) = (MathF.Min(contact.Time, patch.Time), MathF.Max(contact.Depth, patch.Depth));
            foreach (ref PatchPoint point in patch.Used)
            {
                if (point.Total > hardest || (hardest == 0 && point.Gap < smallestGap))
                {
                    Vector3 at = patch.MovedA + point.LeverA;
                    (contact.PointX, contact.PointY, contact.PointZ) = (a.StartX + at.X, a.StartY + at.Y, a.StartZ + at.Z);
                    contact.ClosingSpeed = point.Closing;
                    normal = patch.Normal;
                }

                (hardest, smallestGap) = (MathF.Max(hardest, point.Total), MathF.Min(smallestGap, point.Gap));
            }
        }

        // The pieces of the pair may push in different directions, such as the floor and the wall of a corner. Only what goes along the normal counts.
        (contact.NormalX, contact.NormalY, contact.NormalZ) = (normal.X, normal.Y, normal.Z);
        foreach (ref Patch patch in PatchesOf(pair))
        {
            float along = MathF.Max(Vector3.Dot(patch.Normal, normal), 0);
            foreach (ref PatchPoint point in patch.Used) contact.NormalImpulse += point.Total * along;
        }

        return touched;
    }
}
