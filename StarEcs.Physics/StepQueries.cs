using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Physics;

/// <summary>
/// The queries of the step calls of <see cref="PhysicsSpace"/>. Each is argument-free, so every archetype that includes a body group takes part, and each
/// receives the space it works for as a per-job argument: StarEcs does not allow queries in generic types, and the space is not generic over its world.
/// </summary>
internal static partial class StepQueries
{
    /// <summary>
    /// Adds the number of rigid and immovable bodies the index will hold, those on some layer, to <see cref="PhysicsSpace.Counter"/>, and records the first
    /// body found, on a layer or not, whose shape id the table does not hold, so <see cref="PhysicsSpace.StepBodies{TWorld}"/> throws before it moves anything.
    /// </summary>
    [VectorizedQuery(VectorSize = 64)]
    private static void CountShaped<TWorld>(QueryBatch<TWorld> batch, ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space)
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

        AddLanes(ref space.Counter, LayeredLanes(mask, filters));
    }

    /// <summary>
    /// Moves the rigid bodies of a piece under their wrench and drag, and writes an index entry for each that is on a layer, with its start pose, its path
    /// and its bounds.
    /// </summary>
    [VectorizedQuery(VectorSize = 64)]
    private static void MoveRigid<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, RotationComponent.Columns rotations,
        LinearVelocityComponent.Columns linear, AngularVelocityComponent.Columns angular, WrenchComponent.Columns wrenches, MassComponent.ReadOnlyColumns masses,
        InertiaComponent.ReadOnlyColumns inertias, DragComponent.ReadOnlyColumns drags, ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters,
        PhysicsSpace space) where TWorld : struct, IWorld
    {
        ulong mask = batch.Mask[0], indexed = LayeredLanes(mask, filters);
        int first = AddLanes(ref space.BodyCount, indexed);
        BodyEntry[] bodies = space.Bodies;

        int entry = first;
        for (ulong bits = indexed; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            ref BodyEntry body = ref bodies[entry++];
            body.Entity = batch.GetEntity(lane);
            (body.StartX, body.StartY, body.StartZ) = (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            body.StartRotation = new Quaternion(rotations.X.Span[lane], rotations.Y.Span[lane], rotations.Z.Span[lane], rotations.W.Span[lane]);
        }

        for (int index = 0; index < batch.Length; index += 8)
        {
            if (((mask >> index) & 0xFF) != 0) RigidMotion.StepLanes(index, (float)space.Seconds, positions, rotations, linear, angular, wrenches, masses, inertias, drags);
        }

        ShapeTable table = space.Table;
        entry = first;
        for (ulong bits = indexed; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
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
            FinishEntry(space, table, index, ref body, shapes.Id.Span[lane], filters.Layers.Span[lane], filters.Mask.Span[lane], filters.Group.Span[lane]);
        }
    }

    /// <summary>Writes an index entry for each immovable body of a piece that is on a layer: it stands still, with infinite mass.</summary>
    [VectorizedQuery(VectorSize = 64), Without(typeof(LinearVelocityComponent))]
    private static void GatherImmovable<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, RotationComponent.ReadOnlyColumns rotations,
        ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space) where TWorld : struct, IWorld =>
        Gather(batch, positions, rotations, shapes, filters, space);

    /// <summary>As <see cref="GatherImmovable{TWorld}"/>, for a schema in which no archetype has a velocity, so every body with a shape is immovable.</summary>
    [VectorizedQuery(VectorSize = 64)]
    private static void GatherShaped<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, RotationComponent.ReadOnlyColumns rotations,
        ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space) where TWorld : struct, IWorld =>
        Gather(batch, positions, rotations, shapes, filters, space);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Gather<TWorld>(QueryBatch<TWorld> batch, PositionComponent.ReadOnlyColumns positions, RotationComponent.ReadOnlyColumns rotations,
        ShapeComponent.ReadOnlyColumns shapes, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space) where TWorld : struct, IWorld
    {
        ulong indexed = LayeredLanes(batch.Mask[0], filters);
        int entry = AddLanes(ref space.BodyCount, indexed);
        BodyEntry[] bodies = space.Bodies;
        ShapeTable table = space.Table;
        for (ulong bits = indexed; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            int index = entry++;
            ref BodyEntry body = ref bodies[index];
            body.Entity = batch.GetEntity(lane);
            (body.StartX, body.StartY, body.StartZ) = (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            body.StartRotation = body.EndRotation = new Quaternion(rotations.X.Span[lane], rotations.Y.Span[lane], rotations.Z.Span[lane], rotations.W.Span[lane]);
            body.Path = body.Linear = body.Angular = body.InverseInertia = Vector3.Zero;
            body.InverseMass = 0;
            body.IsRigid = false;
            FinishEntry(space, table, index, ref body, shapes.Id.Span[lane], filters.Layers.Span[lane], filters.Mask.Span[lane], filters.Group.Span[lane]);
        }
    }

    /// <summary>Fills what rigid and immovable entries share, and records the entry's bounds. <see cref="CountShaped{TWorld}"/> has checked the shape id.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FinishEntry(PhysicsSpace space, ShapeTable table, int index, ref BodyEntry body, int shape, uint layers, uint mask, uint group)
    {
        body.Shape = shape;
        (body.Layers, body.Mask, body.Group) = (layers, mask, group);
        body.ContactTime = float.PositiveInfinity;
        body.StopTime = 1;
        body.Push = Vector3.Zero;
        body.TouchedIn = 0;
        space.SetBodyBounds(index, body, table.Shapes[shape].BoundRadius);
    }

    /// <summary>
    /// The lanes of <paramref name="matched"/> whose body or particle is on some layer. The filter rule needs a layer on both sides, and a ray or range query
    /// sees only the layers of its mask, so nothing can hit or find the others: the step moves them and spends nothing more on them.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong LayeredLanes(ulong matched, CollisionFilterComponent.ReadOnlyColumns filters)
    {
        ulong none = 0;
        for (int index = 0; index < filters.Layers.Span.Length; index += Vector256<uint>.Count)
            none |= (ulong)Vector256.Equals(filters.Layers.Load(index), Vector256<uint>.Zero).ExtractMostSignificantBits() << index;

        return matched & ~none;
    }

    /// <summary>Adds the number of <paramref name="lanes"/> to a count every worker adds to, and returns what it was before.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AddLanes(ref int counter, ulong lanes)
    {
        if (lanes == 0) return 0;
        int count = BitOperations.PopCount(lanes);
        return Interlocked.Add(ref counter, count) - count;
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
            (target.Layers, target.Mask, target.Group) = (filters.Layers.Span[lane], filters.Mask.Span[lane], filters.Group.Span[lane]);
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

    /// <summary>As <see cref="CastParticles{TWorld}"/>, for a schema in which no archetype has the <see cref="Interceptor"/> tag, so every particle is ordinary.</summary>
    [VectorizedQuery(VectorSize = 64)]
    private static void CastEveryParticle<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, LinearVelocityComponent.Columns velocities,
        MassComponent.ReadOnlyColumns masses, ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space)
        where TWorld : struct, IWorld =>
        Cast(batch, positions, velocities, masses, particles, filters, space, hitsParticles: false);

    /// <summary>
    /// Moves each particle of a piece along its velocity for the tick, as a ray cast through the body index, and, when <paramref name="hitsParticles"/>,
    /// through the standing particles too. At its first hit it applies its own half of the response and goes on with its new velocity for the rest of the
    /// tick; the other half is recorded with the contact and applied once the phase's queries are done. That second leg is cast too, and at a second hit the
    /// particle stops there, with no contact and its velocity unchanged. A particle that hits nothing moves to the end of its path.
    /// <para>
    /// The second leg is cast against the bodies' motion from before this phase's impulses, since their halves land only after it. So a particle that hits a
    /// light body with little restitution is still closing on that body's old motion, meets it again at once and stops at the contact for the rest of the
    /// tick. It never sinks in, and from the next tick on the two move apart or together as the impulse left them.
    /// </para>
    /// <para>A particle on no layer can hit nothing, so it moves to the end of its path without a cast.</para>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Cast<TWorld>(QueryBatch<TWorld> batch, PositionComponent.Columns positions, LinearVelocityComponent.Columns velocities, MassComponent.ReadOnlyColumns masses,
        ParticleComponent.ReadOnlyColumns particles, CollisionFilterComponent.ReadOnlyColumns filters, PhysicsSpace space, bool hitsParticles) where TWorld : struct, IWorld
    {
        float seconds = (float)space.Seconds;
        ulong layered = LayeredLanes(batch.Mask[0], filters);
        for (ulong bits = batch.Mask[0] & ~layered; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            positions.X.Span[lane] += velocities.X.Span[lane] * seconds;
            positions.Y.Span[lane] += velocities.Y.Span[lane] * seconds;
            positions.Z.Span[lane] += velocities.Z.Span[lane] * seconds;
        }

        for (ulong bits = layered; bits != 0; bits = Bmi1.X64.ResetLowestSetBit(bits))
        {
            int lane = (int)Bmi1.X64.TrailingZeroCount(bits);
            var start = new Double3(positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]);
            var velocity = new Vector3(velocities.X.Span[lane], velocities.Y.Span[lane], velocities.Z.Span[lane]);
            // The path is the float product, as the motion of a particle is defined; the cast along it runs in doubles.
            Double3 path = Double3.Of(velocity * seconds);
            float radius = particles.Radius.Span[lane];
            uint layers = filters.Layers.Span[lane], mask = filters.Mask.Span[lane], group = filters.Group.Span[lane];

            if (!FindHit(space, start, path, 0, 1, radius, layers, mask, group, hitsParticles, out SweepHit hit, out double time, out int entryB, out bool hitParticle))
            {
                Double3 end = start + path;
                (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]) = (end.X, end.Y, end.Z);
                continue;
            }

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
                && FindHit(space, restart, leg, (float)time, 1, radius, layers, mask, group, hitsParticles, out _, out double stop, out _, out _))
                moved = restart + leg * stop;

            (positions.X.Span[lane], positions.Y.Span[lane], positions.Z.Span[lane]) = (moved.X, moved.Y, moved.Z);
            (velocities.X.Span[lane], velocities.Y.Span[lane], velocities.Z.Span[lane]) = (particle.Linear.X, particle.Linear.Y, particle.Linear.Z);

            space.ThreadContacts.Add(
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
    /// The first thing a particle's leg meets: a body where it is at that moment, and, when <paramref name="hitsParticles"/>, a standing particle. The leg runs
    /// from <paramref name="start"/>, in world metres, along <paramref name="leg"/>, over the part of the tick from <paramref name="startTime"/> to
    /// <paramref name="endTime"/>; <paramref name="time"/> is the fraction of the leg at the hit, and the hit's point is relative to where the leg is then. A
    /// body and a particle hit at the same time are ordered as <see cref="HitOrder"/> orders hits, deeper first, and on a full tie the body wins.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FindHit(PhysicsSpace space, Double3 start, Double3 leg, float startTime, float endTime, float radius, uint layers, uint mask, uint group,
        bool hitsParticles, out SweepHit hit, out double time, out int entry, out bool hitParticle)
    {
        var bodyCast = new BodyCast(space, start, leg, startTime, endTime, radius, layers, mask, group, moving: true);
        space.BodyTree.QueryRay(start.X, start.Y, start.Z, leg.X, leg.Y, leg.Z, radius, 1, ref bodyCast);
        (hit, time, entry, hitParticle) = (bodyCast.Hit, bodyCast.Time, bodyCast.Entry, false);
        bool found = bodyCast.Found;
        if (!hitsParticles) return found;

        var targetCast = new TargetCast(space, start, leg, radius, layers, mask, group);
        space.TargetTree.QueryRay(start.X, start.Y, start.Z, leg.X, leg.Y, leg.Z, radius, found ? time : 1, ref targetCast);
        if (targetCast.Found && (!found || targetCast.Time < time || (targetCast.Time == time && targetCast.Hit.Depth > hit.Depth)))
        {
            (hit, time, entry, hitParticle) = (targetCast.Hit, targetCast.Time, targetCast.Entry, true);
            found = true;
        }

        return found;
    }
}
