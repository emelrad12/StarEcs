using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using StarEcs.Scheduling;

namespace StarEcs.Physics;

/// <summary>
/// The queries of the step calls of <see cref="PhysicsSpace"/>. Each is argument-free, so every archetype that includes a body group takes part, and each
/// receives the space it works for as a per-job argument: StarEcs does not allow queries in generic types, and the space is not generic over its world.
/// <para>
/// Whether a body collides is its archetype's choice. The queries that index, search and cast name <see cref="CollisionFilterComponent"/>, so they never visit
/// a body without a collider; other queries, which exclude it, move those.
/// </para>
/// <para>
/// The queries that count, move and index rigid bodies leave out those with the <see cref="Held"/> tag, so a held body is in no index and costs next to nothing.
/// </para>
/// </summary>
internal static partial class StepQueries
{
    /// <summary>
    /// Adds the number of rigid and immovable bodies, everything with a position and a shape, to <see cref="PhysicsSpace.Counter"/>, and records the first body
    /// found whose shape id the table does not hold, so <see cref="PhysicsSpace.StepBodies{TWorld}"/> throws before it moves anything. It names the positions only
    /// to pass over a shape on what is no body.
    /// </summary>
    [VectorizedQuery(VectorSize = 64), IfNotTag(typeof(Held))]
    private static void CountShaped<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, ShapeComponent.ReadOnlyColumns shapes, PhysicsSpace space)
        where TWorld : struct, IWorld
    {
        ulong mask = batch.Mask[0];
        ShapeTable table = space.Table;
        for (ulong bits = mask; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            int shape = shapes.Id.Span[lane];
            if (!table.Contains(shape) && Interlocked.CompareExchange(ref space.InvalidShapeFound, 1, 0) == 0)
                (space.InvalidShapeEntity, space.InvalidShapeId) = (batch.GetEntity(lane), shape);
        }

        Interlocked.Add(ref space.Counter, BitOperations.PopCount(mask));
    }

    /// <summary>
    /// Moves the rigid bodies of a piece under their wrench and drag, and writes an index entry for each, with its start pose, its path and
    /// its bounds. It reports a body that is no longer finite then.
    /// </summary>
    [VectorizedQuery(VectorSize = 64), IfNotTag(typeof(Held))]
    private static void MoveRigid<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, RotationComponent.Columns rotations,
        LinearVelocityComponent.Columns linear, AngularVelocityComponent.Columns angular, WrenchComponent.Columns wrenches, MassComponent.ReadOnlyColumns masses,
        InertiaComponent.ReadOnlyColumns inertias, DragComponent.ReadOnlyColumns drags, ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters,
        PhysicsSpace space) where TWorld : struct, IWorld
    {
        ulong mask = batch.Mask[0];
        int count = BitOperations.PopCount(mask);
        int first = Interlocked.Add(ref space.BodyCount, count) - count;
        BodyEntry[] bodies = space.Bodies;

        int entry = first;
        for (ulong bits = mask; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            ref BodyEntry body = ref bodies[entry++];
            body.Entity = batch.GetEntity(lane);
            (body.StartX, body.StartY, body.StartZ) = (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            body.StartRotation = new Quaternion(rotations.X.Span[lane], rotations.Y.Span[lane], rotations.Z.Span[lane], rotations.W.Span[lane]);
            body.StartLinear = new Vector3(linear.X.Span[lane], linear.Y.Span[lane], linear.Z.Span[lane]);
            body.StartAngular = new Vector3(angular.X.Span[lane], angular.Y.Span[lane], angular.Z.Span[lane]);
        }

        ulong notFinite = RigidMotion.StepPiece(mask, (float)space.Seconds, positions, rotations, linear, angular, wrenches, masses, inertias, drags);
        if (notFinite != 0) space.ReportNotFinite(batch.GetEntity((int)Bmi1.X64.TrailingZeroCount(notFinite)));

        ShapeTable table = space.Table;
        entry = first;
        for (ulong bits = mask; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            int index = entry++;
            ref BodyEntry body = ref bodies[index];
            body.Path = new Vector3((float)(positions.X.Span[lane] - body.StartX), (float)(positions.Y.Span[lane] - body.StartY), (float)(positions.Z.Span[lane] - body.StartZ));
            body.EndRotation = new Quaternion(rotations.X.Span[lane], rotations.Y.Span[lane], rotations.Z.Span[lane], rotations.W.Span[lane]);
            body.Linear = new Vector3(linear.X.Span[lane], linear.Y.Span[lane], linear.Z.Span[lane]);
            body.Angular = new Vector3(angular.X.Span[lane], angular.Y.Span[lane], angular.Z.Span[lane]);
            body.InverseMass = (float)(1 / masses.Kilograms.Span[lane]);
            body.InverseInertia = Vector3.One / new Vector3(inertias.X.Span[lane], inertias.Y.Span[lane], inertias.Z.Span[lane]);
            body.IsRigid = true;
            FinishEntry(space, table, index, ref body, shapes.Id.Span[lane], FilterOf(filters, lane));
        }
    }

    /// <summary>Moves the rigid bodies that have no collider under their wrench and drag, and reports one that is no longer finite then.</summary>
    [VectorizedQuery(VectorSize = 64), Without(typeof(CollisionFilterComponent)), IfNotTag(typeof(Held))]
    private static void MoveRigidWithoutCollider<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, RotationComponent.Columns rotations,
        LinearVelocityComponent.Columns linear, AngularVelocityComponent.Columns angular, WrenchComponent.Columns wrenches, MassComponent.ReadOnlyColumns masses,
        InertiaComponent.ReadOnlyColumns inertias, DragComponent.ReadOnlyColumns drags, PhysicsSpace space) where TWorld : struct, IWorld
    {
        ulong notFinite = RigidMotion.StepPiece(batch.Mask[0], (float)space.Seconds, positions, rotations, linear, angular, wrenches, masses, inertias, drags);
        if (notFinite != 0) space.ReportNotFinite(batch.GetEntity((int)Bmi1.X64.TrailingZeroCount(notFinite)));
    }

    /// <summary>
    /// Drops what was added to the wrenches of the held bodies of a piece. A wrench is for one tick; left to add up while a body is held, it would all act when the
    /// body is let go.
    /// </summary>
    [VectorizedQuery(VectorSize = 64, Weight = JobWeightHint.Medium), IfTag(typeof(Held))]
    private static void ClearHeldWrenches(QueryBatch batch, WrenchComponent.Columns wrenches)
    {
        ulong mask = batch.Mask[0];
        for (int index = 0; index < 64; index += 8)
        {
            if (((mask >> index) & 0xFF) == 0) continue;
            Vector256<float> held = batch.LaneMask<float>(index);
            wrenches.ForceX.Store(index, Vector256.AndNot(wrenches.ForceX.Load(index), held));
            wrenches.ForceY.Store(index, Vector256.AndNot(wrenches.ForceY.Load(index), held));
            wrenches.ForceZ.Store(index, Vector256.AndNot(wrenches.ForceZ.Load(index), held));
            wrenches.TorqueX.Store(index, Vector256.AndNot(wrenches.TorqueX.Load(index), held));
            wrenches.TorqueY.Store(index, Vector256.AndNot(wrenches.TorqueY.Load(index), held));
            wrenches.TorqueZ.Store(index, Vector256.AndNot(wrenches.TorqueZ.Load(index), held));
        }
    }

    /// <summary>Writes an index entry for each immovable body of a piece: it stands still, with infinite mass. It reports one that is not finite.</summary>
    [VectorizedQuery(VectorSize = 64), Without(typeof(LinearVelocityComponent))]
    private static void GatherImmovable<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, RotationComponent.ReadOnlyColumns rotations,
        ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space) where TWorld : struct, IWorld =>
        Gather(batch, positions, rotations, shapes, filters, space);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Gather<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, RotationComponent.ReadOnlyColumns rotations,
        ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space) where TWorld : struct, IWorld
    {
        ulong mask = batch.Mask[0];
        int count = BitOperations.PopCount(mask);
        int entry = Interlocked.Add(ref space.BodyCount, count) - count;
        BodyEntry[] bodies = space.Bodies;
        ShapeTable table = space.Table;
        for (ulong bits = mask; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            int index = entry++;
            ref BodyEntry body = ref bodies[index];
            body.Entity = batch.GetEntity(lane);
            (body.StartX, body.StartY, body.StartZ) = (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            body.StartRotation = body.EndRotation = new Quaternion(rotations.X.Span[lane], rotations.Y.Span[lane], rotations.Z.Span[lane], rotations.W.Span[lane]);
            body.Path = body.Linear = body.Angular = body.StartLinear = body.StartAngular = body.InverseInertia = Vector3.Zero;
            body.InverseMass = 0;
            body.IsRigid = false;
            if (!(PhysicsValidation.IsFinite(body.StartX, body.StartY, body.StartZ) && PhysicsValidation.IsFinite(body.StartRotation))) space.ReportNotFinite(body.Entity);
            FinishEntry(space, table, index, ref body, shapes.Id.Span[lane], FilterOf(filters, lane));
        }
    }

    /// <summary>Fills what rigid and immovable entries share, and records the entry's bounds. <see cref="CountShaped{TWorld}"/> has checked the shape id.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FinishEntry(PhysicsSpace space, ShapeTable table, int index, ref BodyEntry body, int shape, in CollisionFilter filter)
    {
        body.Shape = shape;
        body.Filter = filter;
        body.ContactTime = float.PositiveInfinity;
        body.StopTime = 1;
        body.Push = Vector3.Zero;
        body.TouchedIn = 0;
        body.Pile = -1;
        space.SetBodyBounds(index, body, table.Shapes[shape].BoundRadius);
    }

    /// <summary>Counts the interceptors into <see cref="PhysicsSpace.InterceptorCount"/> and gathers the layers their masks can hit.</summary>
    [VectorizedQuery(VectorSize = 64), IfTag(typeof(Interceptor))]
    private static void SurveyInterceptors(QueryBatch batch, ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space)
    {
        ulong mask = batch.Mask[0];
        uint layers = 0;
        for (ulong bits = mask; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits)) layers |= filters.Mask.Span[(int)Bmi1.X64.TrailingZeroCount(bits)];
        Interlocked.Add(ref space.InterceptorCount, BitOperations.PopCount(mask));
        Interlocked.Or(ref space.InterceptorMask, layers);
    }

    /// <summary>Adds the number of particles an interceptor may hit, those whose layers meet <paramref name="mask"/>, to <see cref="PhysicsSpace.Counter"/>.</summary>
    [VectorizedQuery(VectorSize = 64), IfNotTag(typeof(Interceptor))]
    private static void CountTargets(QueryBatch batch, ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space, uint mask) =>
        Interlocked.Add(ref space.Counter, BitOperations.PopCount(TargetLanes(batch.Mask[0], filters, mask)));

    /// <summary>Writes a target entry, and its bounds, for each particle of a piece whose layers meet <paramref name="mask"/>.</summary>
    [VectorizedQuery(VectorSize = 64), IfNotTag(typeof(Interceptor))]
    private static void GatherTargets<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, LinearVelocityComponent.ReadOnlyColumns velocities,
        MassComponent.ReadOnlyColumns masses, ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space, uint mask)
        where TWorld : struct, IWorld
    {
        ulong lanes = TargetLanes(batch.Mask[0], filters, mask);
        int count = BitOperations.PopCount(lanes);
        int entry = Interlocked.Add(ref space.TargetCount, count) - count;
        TargetEntry[] targets = space.Targets;
        for (ulong bits = lanes; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            int index = entry++;
            ref TargetEntry target = ref targets[index];
            target.Entity = batch.GetEntity(lane);
            (target.X, target.Y, target.Z) = (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            target.Linear = new Vector3(velocities.X.Span[lane], velocities.Y.Span[lane], velocities.Z.Span[lane]);
            target.InverseMass = (float)(1 / masses.Kilograms.Span[lane]);
            (target.Radius, target.Restitution, target.Friction) = (particles.Radius.Span[lane], particles.Restitution.Span[lane], particles.Friction.Span[lane]);
            target.Filter = FilterOf(filters, lane);
            target.Touched = false;
            space.SetTargetBounds(index, target);
        }
    }

    /// <summary>The lanes of <paramref name="matched"/> whose layers meet <paramref name="mask"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong TargetLanes(ulong matched, CollisionFilterComponent.ReadOnlyColumns filters, uint mask)
    {
        ulong lanes = 0;
        for (ulong bits = matched; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            if ((filters.Layers.Span[lane] & mask) != 0) lanes |= 1UL << lane;
        }

        return lanes;
    }

    /// <summary>Moves the interceptors of a piece, each to the first body or standing particle its path meets.</summary>
    [VectorizedQuery(VectorSize = 64), IfTag(typeof(Interceptor))]
    private static void CastInterceptors<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, LinearVelocityComponent.Columns velocities,
        MassComponent.ReadOnlyColumns masses, ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space)
        where TWorld : struct, IWorld =>
        Cast(batch, positions, velocities, masses, particles, filters, space, hitsParticles: true);

    /// <summary>Moves the other particles of a piece, each to the first body its path meets.</summary>
    [VectorizedQuery(VectorSize = 64), IfNotTag(typeof(Interceptor))]
    private static void CastParticles<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, LinearVelocityComponent.Columns velocities,
        MassComponent.ReadOnlyColumns masses, ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space)
        where TWorld : struct, IWorld =>
        Cast(batch, positions, velocities, masses, particles, filters, space, hitsParticles: false);

    /// <summary>Moves the particles that have no collider to the end of their path, and reports one that is no longer finite then.</summary>
    [VectorizedQuery(VectorSize = 64), Without(typeof(CollisionFilterComponent))]
    private static void MoveParticlesWithoutCollider<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, LinearVelocityComponent.ReadOnlyColumns velocities,
        ParticleComponent.ReadOnlyColumns particles, PhysicsSpace space) where TWorld : struct, IWorld
    {
        ulong notFinite = Coast(batch.Mask[0], (float)space.Seconds, positions, velocities);
        if (notFinite != 0) space.ReportNotFinite(batch.GetEntity((int)Bmi1.X64.TrailingZeroCount(notFinite)));
    }

    /// <summary>
    /// Moves the particles of a piece whose bits <paramref name="mask"/> has along their velocity, eight lanes at a time. The path is the float product, widened
    /// as it is added, the same path a particle that hits nothing takes in <see cref="Cast{TWorld}"/>, to the bit. It returns the bits of those that are no
    /// longer finite, which a velocity that is not finite makes them too.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Coast(ulong mask, float seconds, PositionComponent.Columns positions, LinearVelocityComponent.ReadOnlyColumns velocities)
    {
        Vector256<float> time = Vector256.Create(seconds);
        ulong notFinite = 0;
        for (int index = 0; index < 64; index += 8)
        {
            if (((mask >> index) & 0xFF) == 0) continue;
            (Vector256<double> xLow, Vector256<double> xHigh) = Vector256.Widen(velocities.X.Load(index) * time);
            (Vector256<double> yLow, Vector256<double> yHigh) = Vector256.Widen(velocities.Y.Load(index) * time);
            (Vector256<double> zLow, Vector256<double> zHigh) = Vector256.Widen(velocities.Z.Load(index) * time);
            xLow += positions.X.Load(index);
            xHigh += positions.X.Load(index + 4);
            yLow += positions.Y.Load(index);
            yHigh += positions.Y.Load(index + 4);
            zLow += positions.Z.Load(index);
            zHigh += positions.Z.Load(index + 4);
            positions.X.Store(index, xLow);
            positions.X.Store(index + 4, xHigh);
            positions.Y.Store(index, yLow);
            positions.Y.Store(index + 4, yHigh);
            positions.Z.Store(index, zLow);
            positions.Z.Store(index + 4, zHigh);
            notFinite |= (ulong)(PhysicsValidation.NotFinite(xLow, yLow, zLow) | (PhysicsValidation.NotFinite(xHigh, yHigh, zHigh) << 4)) << index;
        }

        return notFinite & mask;
    }

    /// <summary>
    /// Moves each particle of a piece along its velocity for the tick, as a ray cast through the body index, and, when <paramref name="hitsParticles"/>,
    /// through the standing particles too. At its first hit it applies its own half of the response and goes on with its new velocity for the rest of the
    /// tick; the other half is recorded with the contact and applied once the phase's queries are done. That second leg is cast too, and at a second hit the
    /// particle stops there, with no contact and its velocity unchanged. A particle that hits nothing moves to the end of its path. One whose path does not end
    /// at a finite place is reported and goes nowhere.
    /// <para>
    /// The second leg is cast against the bodies' motion from before this phase's impulses, since their halves land only after it. So a particle that hits a
    /// light body with little restitution is still closing on that body's old motion, meets it again at once and stops at the contact for the rest of the
    /// tick. It never sinks in, and from the next tick on the two move apart or together as the impulse left them.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Cast<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, LinearVelocityComponent.Columns velocities, MassComponent.ReadOnlyColumns masses,
        ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space, bool hitsParticles) where TWorld : struct, IWorld
    {
        float seconds = (float)space.Seconds;
        for (ulong bits = batch.Mask[0]; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            var start = new Double3(positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            var velocity = new Vector3(velocities.X.Span[lane], velocities.Y.Span[lane], velocities.Z.Span[lane]);
            // The path is the float product, as the motion of a particle is defined; the cast along it runs in doubles.
            Double3 path = Double3.Of(velocity * seconds), end = start + path;
            if (!PhysicsValidation.IsFinite(end.X, end.Y, end.Z))
            {
                space.ReportNotFinite(batch.GetEntity(lane));
                continue;
            }

            var firstLeg = new ParticleLeg(start, path, 0, 1, particles.Radius.Span[lane], FilterOf(filters, lane));
            if (!FindHit(space, firstLeg, hitsParticles, out LegHit found))
            {
                (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]) = (end.X, end.Y, end.Z);
                continue;
            }

            (SweepHit hit, double time, int entryB, bool hitParticle) = found;
            // Where the particle is when it touches, and the contact point, in world metres.
            Double3 at = start + path * time, point = at + hit.Point;
            var particle = new ImpulseBody { Linear = velocity, Rotation = Quaternion.Identity, InverseMass = (float)(1 / masses.Kilograms.Span[lane]) };
            ImpulseBody other;
            Vector3 leverB;
            Entity entityB;
            float restitution, friction;
            if (hitParticle)
            {
                ref readonly TargetEntry target = ref space.Targets[entryB];
                other = new ImpulseBody { Linear = target.Linear, Rotation = Quaternion.Identity, InverseMass = target.InverseMass };
                leverB = (point - new Double3(target.X, target.Y, target.Z)).ToVector3();
                (entityB, restitution, friction) = (target.Entity, target.Restitution, target.Friction);
            }
            else
            {
                ref readonly BodyEntry body = ref space.Bodies[entryB];
                other = body.ForImpulse;
                leverB = (point - (new Double3(body.StartX, body.StartY, body.StartZ) + body.OffsetAt((float)time))).ToVector3();
                ref readonly ShapeData shape = ref space.Table.Shapes[body.Shape];
                (entityB, restitution, friction) = (body.Entity, shape.Restitution, shape.Friction);
            }

            Response.Resolve(ref particle, ref other, hit.Point, leverB, hit.Normal, Response.CombineRestitution(particles.Restitution.Span[lane], restitution),
                Response.CombineFriction(particles.Friction.Span[lane], friction), out float closingSpeed, out float normalImpulse, out Vector3 impulseOnB);

            // The second leg, from where the particle touched, pushed out of any overlap, with its new velocity. The thing just hit is touching and falling
            // behind, so the touching rule keeps the cast from finding it again.
            Double3 restart = at - hit.Normal * hit.Depth, leg = Double3.Of(particle.Linear * (float)(seconds * (1 - time)));
            Double3 moved = restart + leg;
            if (time < 1 && leg != default
                && FindHit(space, firstLeg with { Start = restart, Path = leg, StartTime = (float)time }, hitsParticles, out LegHit second))
                moved = restart + leg * second.Time;

            (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]) = (moved.X, moved.Y, moved.Z);
            (velocities.X.Span[lane], velocities.Y.Span[lane], velocities.Z.Span[lane]) = (particle.Linear.X, particle.Linear.Y, particle.Linear.Z);

            space.ThreadContacts.Current.Add(
                new Contact
                {
                    A = batch.GetEntity(lane),
                    B = entityB,
                    PointX = point.X,
                    PointY = point.Y,
                    PointZ = point.Z,
                    NormalX = hit.Normal.X,
                    NormalY = hit.Normal.Y,
                    NormalZ = hit.Normal.Z,
                    Time = (float)time,
                    Depth = hit.Depth,
                    ClosingSpeed = closingSpeed,
                    NormalImpulse = normalImpulse,
                },
                new ContactExtra { EntryB = entryB, LeverB = leverB, ImpulseOnB = impulseOnB, HitParticle = hitParticle });
        }
    }

    /// <summary>
    /// The first thing a particle's leg meets: a body where it is at that moment, and, when <paramref name="hitsParticles"/>, a standing particle. A body and a
    /// particle hit at the same time are ordered as <see cref="HitOrder"/> orders hits, deeper first, and on a full tie the body wins.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FindHit(PhysicsSpace space, in ParticleLeg leg, bool hitsParticles, out LegHit hit)
    {
        (Double3 start, Double3 path, float radius) = (leg.Start, leg.Path, leg.Radius);
        var bodyCast = new BodyCast(space, start, path, leg.StartTime, leg.EndTime, radius, leg.Filter, moving: true);
        space.BodyTree.QueryRay(start.X, start.Y, start.Z, path.X, path.Y, path.Z, radius, 1, ref bodyCast);
        hit = new LegHit(bodyCast.Hit, bodyCast.Time, bodyCast.Entry, false);
        bool found = bodyCast.Found;
        if (!hitsParticles) return found;

        var targetCast = new TargetCast(space, start, path, radius, leg.Filter);
        space.TargetTree.QueryRay(start.X, start.Y, start.Z, path.X, path.Y, path.Z, radius, found ? hit.Time : 1, ref targetCast);
        if (targetCast.Found && (!found || targetCast.Time < hit.Time || (targetCast.Time == hit.Time && targetCast.Hit.Depth > hit.Hit.Depth)))
        {
            hit = new LegHit(targetCast.Hit, targetCast.Time, targetCast.Entry, true);
            found = true;
        }

        return found;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CollisionFilter FilterOf(CollisionFilterComponent.ReadOnlyColumns filters, int lane) => new(filters.Layers.Span[lane], filters.Mask.Span[lane], filters.Group.Span[lane]);
}

/// <summary>A stretch of a particle's way through the tick.</summary>
/// <param name="Start">Where it begins, in world metres.</param>
/// <param name="Path">From there to its end.</param>
/// <param name="StartTime">When in the tick it begins, from 0 to 1.</param>
/// <param name="EndTime">When in the tick it ends, from 0 to 1.</param>
/// <param name="Radius">The particle's, in metres.</param>
/// <param name="Filter">What the particle meets.</param>
internal readonly record struct ParticleLeg(Double3 Start, Double3 Path, float StartTime, float EndTime, float Radius, CollisionFilter Filter);

/// <summary>What a <see cref="ParticleLeg"/> meets first.</summary>
/// <param name="Hit">The touch, with its point relative to where the leg is then.</param>
/// <param name="Time">When it is, as a fraction of the leg.</param>
/// <param name="Entry">The index of what was hit, among the particles that can be hit if <paramref name="IsParticle"/> and among the bodies otherwise.</param>
/// <param name="IsParticle">Whether it is a particle.</param>
internal readonly record struct LegHit(SweepHit Hit, double Time, int Entry, bool IsParticle);
