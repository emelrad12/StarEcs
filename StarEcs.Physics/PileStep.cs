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

    /// <summary>How far a point may shift between two ticks, as a share of the smaller primitive's size, and still be the same point.</summary>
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

    internal void Run()
    {
        float drive = Gather();
        PushApart();

        int substeps = (int)MathF.Ceiling(_seconds / MaxSubstep - 1e-3f);
        float substep = _seconds / substeps;
        BeginSubsteps(substeps);
        Settle();
        Recall(drive);

        Stiffness spring = Stiffness.Spring(substep);
        for (int index = 0; index < substeps; index++)
        {
            foreach (ref PileBody body in _bodies) (body.Linear, body.Angular) = (body.Linear + body.LinearGain, body.Angular + body.AngularGain);
            Resume();
            Press(spring, substep);
            foreach (ref PileBody body in _bodies) (body.Moved, body.Turned) = (body.Moved + body.Linear * substep, body.Turned + body.Angular * substep);
            Relax(substep);
            CountImpulses();
        }

        Remember(drive);
        Settle();
        WriteBack();
    }

    private Span<Patch> PatchesOf(in PilePair pair) => _solver.Patches.AsSpan(pair.FirstPatch, pair.PatchCount);

    /// <summary>
    /// Finds the patches of every pair and the bodies they push on, and gives the greatest speed at which points would close beyond the gap they have left, which
    /// says how hard the pile is driven together.
    /// </summary>
    private float Gather()
    {
        _bodies.Fill(new PileBody { Entry = -1 });
        int bodies = 1;
        float drive = 0;
        foreach (ref PilePair pair in _pairs)
        {
            pair.PatchCount = 0;
            int a = BodyOf(pair.A, ref bodies), b = BodyOf(pair.B, ref bodies);
            FindPatches(ref pair, a, b);
            foreach (ref Patch patch in PatchesOf(pair))
            {
                foreach (ref PatchPoint point in patch.Used) drive = MathF.Max(drive, point.Closing - MathF.Max(point.Gap, 0) / _seconds);
            }
        }

        return drive;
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
        var offset = new Vector3((float)(b.StartX - a.StartX), (float)(b.StartY - a.StartY), (float)(b.StartZ - a.StartZ));
        Vector3 motion = b.Path - a.Path;
        float reach = PhysicsSpace.NearReach(shapeA, shapeB);
        float friction = Response.CombineFriction(shapeA.Friction, shapeB.Friction), restitution = Response.CombineRestitution(shapeA.Restitution, shapeB.Restitution);

        ReadOnlySpan<PrimitiveData> primitivesA = table.PrimitivesOf(shapeA), primitivesB = table.PrimitivesOf(shapeB);
        for (int indexA = 0; indexA < primitivesA.Length; indexA++)
        {
            WorldPrimitive primitiveA = WorldPrimitive.Place(primitivesA[indexA], Vector3.Zero, a.StartRotation);
            for (int indexB = 0; indexB < primitivesB.Length; indexB++)
            {
                ref readonly PrimitiveData dataB = ref primitivesB[indexB];
                Vector3 centreB = offset + Vector3.Transform(dataB.Centre, b.StartRotation);
                if (!ShapeMath.MayTouch(centreB - primitiveA.Centre, motion, 1, primitiveA.BoundRadius + dataB.BoundRadius + reach)) continue;

                WorldPrimitive primitiveB = WorldPrimitive.Place(dataB, offset, b.StartRotation);
                bool hits = PrimitiveMath.Sweep(primitiveA, primitiveB, motion, 1, reach, out SweepHit hit, out bool near);
                if (!hits && !near) continue;

                float tolerance = PrimitiveMath.Tolerance(primitiveA, primitiveB);
                Vector3 until = hits ? motion * hit.Time : Vector3.Zero;
                primitiveB.Centre += until;
                if (!Manifold.Find(primitiveA, primitiveB, MathF.Max(reach, tolerance), out Manifold manifold)) continue;

                ref Patch patch = ref _solver.Patches[pair.FirstPatch + pair.PatchCount++];
                patch = new Patch
                {
                    BodyA = bodyA,
                    BodyB = bodyB,
                    PrimitiveA = indexA,
                    PrimitiveB = indexB,
                    Friction = friction,
                    Tolerance = tolerance,
                    Size = MathF.Min(primitiveA.BoundRadius, primitiveB.BoundRadius),
                    Time = hit.Time,
                    Depth = hit.Depth,
                };
                Fill(ref patch, manifold, offset, until, a, b, restitution);
            }
        }
    }

    private void Fill(ref Patch patch, in Manifold manifold, Vector3 offset, Vector3 until, in BodyEntry entryA, in BodyEntry entryB, float restitution)
    {
        ref readonly PileBody a = ref _bodies[patch.BodyA];
        ref readonly PileBody b = ref _bodies[patch.BodyB];
        Vector3 spinA = Vector3.Transform(entryA.StartAngular, entryA.StartRotation), spinB = Vector3.Transform(entryB.StartAngular, entryB.StartRotation);
        Vector3 normal = manifold.Normal, middle = Vector3.Zero;
        float wayLeft = -Vector3.Dot(until, normal);
        patch.Normal = normal;
        patch.Count = manifold.Count;
        patch.Gap = float.PositiveInfinity;
        for (int index = 0; index < manifold.Count; index++)
        {
            Vector3 leverA = manifold.Points[index].Position, leverB = leverA - offset - until;
            float gap = manifold.Points[index].Gap + wayLeft;
            ContactRow press = ContactRow.Along(a, b, leverA, leverB, normal);
            // A bounce returns the speed the bodies met at, not what this tick's forces alone add: a ship that thrusts against a wall lies still on it.
            float met = -Vector3.Dot(entryB.StartLinear + Vector3.Cross(spinB, leverB) - entryA.StartLinear - Vector3.Cross(spinA, leverA), normal);
            patch.Points[index] = new PatchPoint
            {
                Press = press,
                LeverA = leverA,
                LeverB = leverB,
                Gap = gap,
                Closing = -press.Speed(a, b),
                Bounce = restitution * MathF.Max(met, 0),
                Struck = gap <= patch.Tolerance && met > 0,
            };
            patch.Gap = MathF.Min(patch.Gap, gap);
            middle += leverA / manifold.Count;
        }

        Vector3 middleB = middle - offset - until, across = PrimitiveMath.SquareTo(normal);
        foreach (ref PatchPoint point in patch.Used) point.FromMiddle = Vector3.Distance(point.LeverA, middle);
        patch.SlideU = ContactRow.Along(a, b, middle, middleB, across);
        patch.SlideV = ContactRow.Along(a, b, middle, middleB, Vector3.Cross(normal, across));
        patch.Twist = ContactRow.About(a, b, normal);
    }

    /// <summary>
    /// Pushes bodies apart that overlap when the tick begins and were not in touch before it, such as one that was spawned inside another. Overlaps of bodies
    /// that press on each other are the contacts' own.
    /// </summary>
    private void PushApart()
    {
        bool overlap = false;
        foreach (ref PilePair pair in _pairs)
        {
            ReadOnlySpan<PatchMemory> memories = Recall(pair, out bool flipped);
            foreach (ref Patch patch in PatchesOf(pair))
            {
                bool isNew = patch.Gap < -patch.Tolerance && Find(memories, patch, flipped) < 0;
                patch.LeastGap = isNew ? 0 : MathF.Min(patch.Gap, 0);
                overlap |= isNew;
            }
        }

        for (int pass = 0; overlap && pass < PushPasses; pass++)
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

    /// <summary>Takes every body back to the velocities it began the tick with, and spreads what the tick's forces added over the substeps.</summary>
    private void BeginSubsteps(int substeps)
    {
        foreach (ref PileBody body in _bodies)
        {
            if (body.Entry < 0) continue;
            ref readonly BodyEntry entry = ref _solver.Space.Bodies[body.Entry];
            Vector3 angular = Vector3.Transform(entry.StartAngular, entry.StartRotation);
            (body.LinearGain, body.AngularGain) = ((body.Linear - entry.StartLinear) / substeps, (body.Angular - angular) / substeps);
            (body.Linear, body.Angular, body.Moved) = (entry.StartLinear, angular, body.Push);
        }
    }

    /// <summary>
    /// Gives the points that were struck their bounce: it changes all the impulse they have had in the tick, never to a pull, so they part at that speed. For
    /// points at rest that speed is zero, and this takes away what speed the substeps left between them.
    /// </summary>
    private void Settle()
    {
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
                        float total = MathF.Max(point.Total + (point.Bounce - point.Press.Speed(a, b)) * point.Press.Mass, 0);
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
                    point.Struck = true;
                }
            }
        }
    }

    private void Remember(float drive)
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
                memory.Slide = Vector3.Transform(patch.SlideU.Direction * patch.SlideU.Impulse + patch.SlideV.Direction * patch.SlideV.Impulse, toFrame);
                memory.Twist = patch.Twist.Impulse;
                memory.Drive = drive;
                for (int point = 0; point < patch.Count; point++)
                    memory.Points[point] = new PointMemory { At = Vector3.Transform(patch.Points[point].LeverA, toFrame), Impulse = patch.Points[point].Press.Impulse };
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
            if (body.IsPushed) WriteBack(body, ref _solver.Space.Bodies[body.Entry]);
            else body.Entry = -1;
        }
    }

    private static void WriteBack(in PileBody body, ref BodyEntry entry)
    {
        entry.ContactTime = 0;
        entry.Path = body.Moved;
        entry.Push = body.Push;
        entry.Linear = body.Linear;

        // The angular velocity goes with the momentum the body has where its turn ends, or a body that is not round would gain or lose some by turning.
        Vector3 momentum = Vector3.Transform(Vector3.Transform(body.Angular, Quaternion.Conjugate(entry.EndRotation)) / entry.InverseInertia, entry.EndRotation);
        float angle = body.Turned.Length();
        Quaternion turn = angle > 1e-9f ? new Quaternion(body.Turned * (MathF.Sin(angle * 0.5f) / angle), MathF.Cos(angle * 0.5f)) : Quaternion.Identity;
        entry.EndRotation = Quaternion.Normalize(turn * entry.StartRotation);
        entry.Angular = Vector3.Transform(momentum, Quaternion.Conjugate(entry.EndRotation)) * entry.InverseInertia;
    }

    /// <summary>
    /// The contact of a pair, which stands where the bodies pressed hardest or, if they did not press, where they overlapped most. False when they did neither.
    /// </summary>
    private bool Report(in PilePair pair, out Contact contact)
    {
        ref readonly BodyEntry a = ref _solver.Space.Bodies[pair.A];
        contact = new Contact { A = a.Entity, B = _solver.Space.Bodies[pair.B].Entity, Time = 1 };
        float hardest = 0, smallestGap = float.PositiveInfinity;
        bool touched = false;
        foreach (ref Patch patch in PatchesOf(pair))
        {
            foreach (ref PatchPoint point in patch.Used)
            {
                if (point.Total > hardest || (hardest == 0 && point.Gap < smallestGap))
                {
                    Vector3 at = a.Path * patch.Time + point.LeverA;
                    (contact.PointX, contact.PointY, contact.PointZ) = (a.StartX + at.X, a.StartY + at.Y, a.StartZ + at.Z);
                    (contact.NormalX, contact.NormalY, contact.NormalZ) = (patch.Normal.X, patch.Normal.Y, patch.Normal.Z);
                    contact.ClosingSpeed = point.Closing;
                }

                (hardest, smallestGap) = (MathF.Max(hardest, point.Total), MathF.Min(smallestGap, point.Gap));
                contact.NormalImpulse += point.Total;
            }

            if (!patch.HasPushed && patch.Depth == 0) continue;
            touched = true;
            (contact.Time, contact.Depth) = (MathF.Min(contact.Time, patch.Time), MathF.Max(contact.Depth, patch.Depth));
        }

        return touched;
    }
}
