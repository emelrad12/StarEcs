using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>First validation problem found by a parallel gather; later problems are dropped.</summary>
internal sealed class GatherErrors
{
    private string? _first;

    internal string? First => Volatile.Read(ref _first);

    internal void Report(string message) => Interlocked.CompareExchange(ref _first, message, null);

    internal void Clear() => Volatile.Write(ref _first, null);
}

/// <summary>
/// Moves one archetype's physics components between ECS storage and the simulation's packed arrays, where body index = base index + slot.
/// Each registration remembers the pose it last wrote per slot so a game write in between is recognized as a teleport.
/// </summary>
internal abstract class Registration(int index, Type archetype, BodyKind kind)
{
    private Vector2[] _lastPositions = [];
    private float[] _lastAngles = [];
    private uint[] _lastGenerations = [];

    internal int Index { get; } = index;

    internal Type Archetype { get; } = archetype;

    internal BodyKind Kind { get; } = kind;

    internal int BaseIndex { get; private set; }

    internal int SlotCount { get; private set; }

    internal void Layout(int baseIndex)
    {
        BaseIndex = baseIndex;
        SlotCount = ReadUsedLength();
        if (_lastGenerations.Length < SlotCount)
        {
            var capacity = Math.Max(SlotCount, 2 * _lastGenerations.Length);
            Array.Resize(ref _lastPositions, capacity);
            Array.Resize(ref _lastAngles, capacity);
            Array.Resize(ref _lastGenerations, capacity);
        }
    }

    internal abstract void Gather(PhysicsSimulation simulation, int start, int end, GatherErrors errors);

    internal abstract void Scatter(PhysicsSimulation simulation, int start, int end);

    protected abstract int ReadUsedLength();

    protected bool IsTeleport(int slot, uint generation, in Transform2D transform) =>
        _lastGenerations[slot] == generation && (_lastPositions[slot] != transform.Position || _lastAngles[slot] != transform.Rotation);

    protected void Remember(int slot, uint generation, Vector2 position, float angle)
    {
        _lastGenerations[slot] = generation;
        _lastPositions[slot] = position;
        _lastAngles[slot] = angle;
    }

    protected void Report(GatherErrors errors, int slot, string problem) => errors.Report($"{Archetype.Name} entity in slot {slot}: {problem}.");

    protected static void MarkInactive(PhysicsSimulation simulation, int index)
    {
        simulation.Bodies[index] = new() { IsStatic = true };
        simulation.Infos[index] = default;
    }

    /// <summary>Writes a moved entity's end-of-step pose and velocity back to its components and remembers the written pose.</summary>
    protected void WriteBack(int slot, in SolverBody body, uint generation, ref Transform2D transform, ref Velocity2D velocity)
    {
        var angle = Rotation.NormalizeAngle(body.StartAngle);
        transform.Position = body.StartCenter - Rotation.FromAngle(angle).Rotate(body.LocalCenter);
        transform.Rotation = angle;
        velocity.Linear = body.LinearVelocity;
        velocity.Angular = body.AngularVelocity;
        Remember(slot, generation, transform.Position, angle);
    }

    protected static string? CheckTransform(in Transform2D transform) => IsFinite(transform.Position) && float.IsFinite(transform.Rotation) ? null : "the transform must be finite";

    protected static string? CheckVelocity(in Velocity2D velocity)
    {
        if (!IsFinite(velocity.Linear) || !float.IsFinite(velocity.Angular))
        {
            return "the velocity must be finite";
        }

        return velocity.Drag.Enabled && !(IsNonNegative(velocity.Drag.Linear) && IsNonNegative(velocity.Drag.Angular)) ? "drag overrides must be finite and not negative" : null;
    }

    protected static string? CheckBody(in Body2D body)
    {
        if (!float.IsFinite(body.Mass) || body.Mass <= 0)
        {
            return "the mass must be finite and positive";
        }

        if (!IsNonNegative(body.Inertia))
        {
            return "the inertia must be finite and not negative";
        }

        return IsFinite(body.LocalCenter) && IsFinite(body.Force) && float.IsFinite(body.Torque) ? null : "the center of mass, force and torque must be finite";
    }

    protected static string? CheckCollider(in Collider2D collider)
    {
        if (collider.Shape is null)
        {
            return "the collider has no shape";
        }

        return IsNonNegative(collider.Friction) && IsNonNegative(collider.Restitution) ? null : "friction and restitution must be finite and not negative";
    }

    protected static string? CheckCaster(in Caster2D caster)
    {
        if (!Enum.IsDefined(caster.Mode))
        {
            return "the caster mode is not defined";
        }

        return IsNonNegative(caster.Length) ? null : "the beam length must be finite and not negative";
    }

    protected static SolverBody MovingBody(in Transform2D transform, in Velocity2D velocity, PhysicsSimulation simulation)
    {
        var (linearDrag, angularDrag) = MotionIntegrator.ResolveDrag(velocity.Drag, simulation.Settings.DefaultLinearDrag, simulation.Settings.DefaultAngularDrag);
        return new()
        {
            StartCenter = transform.Position,
            StartAngle = transform.Rotation,
            LinearVelocity = velocity.Linear,
            AngularVelocity = velocity.Angular,
            LinearDrag = linearDrag,
            AngularDrag = angularDrag,
        };
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static bool IsNonNegative(float value) => float.IsFinite(value) && value >= 0;
}

internal sealed class DynamicRegistration<TWorld, TArchetype, TTransform, TVelocity, TBody, TCollider>(int index)
    : Registration(index, typeof(TArchetype), BodyKind.Dynamic)
    where TArchetype : struct, IArchetypeSchema<TArchetype>
    where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
    where TVelocity : struct, IPhysicsComponent<TVelocity, Velocity2D>
    where TBody : struct, IPhysicsComponent<TBody, Body2D>
    where TCollider : struct, IPhysicsComponent<TCollider, Collider2D>
{
    protected override int ReadUsedLength() => GeneratedQuery.GetUsedLength<TWorld, TArchetype>();

    internal override void Gather(PhysicsSimulation simulation, int start, int end, GatherErrors errors)
    {
        uint[] generations = GeneratedQuery.GetGenerations<TWorld, TArchetype>();
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TVelocity[] velocities = GeneratedQuery.GetComponents<TWorld, TArchetype, TVelocity>();
        TBody[] bodies = GeneratedQuery.GetComponents<TWorld, TArchetype, TBody>();
        TCollider[] colliders = GeneratedQuery.GetComponents<TWorld, TArchetype, TCollider>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            var generation = Volatile.Read(ref generations[slot]);
            if (generation == 0)
            {
                MarkInactive(simulation, index);
                continue;
            }

            ref Transform2D transform = ref TTransform.Data(ref transforms[slot]);
            ref Velocity2D velocity = ref TVelocity.Data(ref velocities[slot]);
            ref Body2D body = ref TBody.Data(ref bodies[slot]);
            ref Collider2D collider = ref TCollider.Data(ref colliders[slot]);
            if ((CheckTransform(transform) ?? CheckVelocity(velocity) ?? CheckBody(body) ?? CheckCollider(collider)) is { } problem)
            {
                Report(errors, slot, problem);
                MarkInactive(simulation, index);
                continue;
            }

            SolverBody solverBody = MovingBody(transform, velocity, simulation);
            solverBody.StartCenter = transform.Position + Rotation.FromAngle(transform.Rotation).Rotate(body.LocalCenter);
            solverBody.LocalCenter = body.LocalCenter;
            solverBody.InverseMass = 1 / body.Mass;
            solverBody.InverseInertia = body.Inertia > 0 ? 1 / body.Inertia : 0;
            solverBody.Force = body.Force;
            solverBody.Torque = body.Torque;
            simulation.Bodies[index] = solverBody;
            simulation.Infos[index] = new()
            {
                Key = new(Index, slot, generation),
                Kind = BodyKind.Dynamic,
                Shape = collider.Shape,
                Filter = collider.Filter,
                Friction = collider.Friction,
                Restitution = collider.Restitution,
                IsSensor = collider.IsSensor,
                CollisionsDisabled = collider.CollisionsDisabled,
                Teleported = IsTeleport(slot, generation, transform),
            };
        }
    }

    internal override void Scatter(PhysicsSimulation simulation, int start, int end)
    {
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TVelocity[] velocities = GeneratedQuery.GetComponents<TWorld, TArchetype, TVelocity>();
        TBody[] bodies = GeneratedQuery.GetComponents<TWorld, TArchetype, TBody>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            if (simulation.Infos[index].Kind != BodyKind.Dynamic)
            {
                continue;
            }

            WriteBack(slot, simulation.Bodies[index], simulation.Infos[index].Key.Generation, ref TTransform.Data(ref transforms[slot]), ref TVelocity.Data(ref velocities[slot]));
            ref Body2D body = ref TBody.Data(ref bodies[slot]);
            body.Force = Vector2.Zero;
            body.Torque = 0;
        }
    }
}

internal sealed class StaticRegistration<TWorld, TArchetype, TTransform, TCollider>(int index) : Registration(index, typeof(TArchetype), BodyKind.Static)
    where TArchetype : struct, IArchetypeSchema<TArchetype>
    where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
    where TCollider : struct, IPhysicsComponent<TCollider, Collider2D>
{
    protected override int ReadUsedLength() => GeneratedQuery.GetUsedLength<TWorld, TArchetype>();

    internal override void Gather(PhysicsSimulation simulation, int start, int end, GatherErrors errors)
    {
        uint[] generations = GeneratedQuery.GetGenerations<TWorld, TArchetype>();
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TCollider[] colliders = GeneratedQuery.GetComponents<TWorld, TArchetype, TCollider>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            var generation = Volatile.Read(ref generations[slot]);
            if (generation == 0)
            {
                MarkInactive(simulation, index);
                continue;
            }

            ref Transform2D transform = ref TTransform.Data(ref transforms[slot]);
            ref Collider2D collider = ref TCollider.Data(ref colliders[slot]);
            if ((CheckTransform(transform) ?? CheckCollider(collider)) is { } problem)
            {
                Report(errors, slot, problem);
                MarkInactive(simulation, index);
                continue;
            }

            simulation.Bodies[index] = new() { StartCenter = transform.Position, StartAngle = transform.Rotation, IsStatic = true };
            simulation.Infos[index] = new()
            {
                Key = new(Index, slot, generation),
                Kind = BodyKind.Static,
                Shape = collider.Shape,
                Filter = collider.Filter,
                Friction = collider.Friction,
                Restitution = collider.Restitution,
                IsSensor = collider.IsSensor,
                CollisionsDisabled = collider.CollisionsDisabled,
                Teleported = IsTeleport(slot, generation, transform),
            };

            // Static bodies are never written back, so the gathered pose is the one to compare against next step.
            Remember(slot, generation, transform.Position, transform.Rotation);
        }
    }

    internal override void Scatter(PhysicsSimulation simulation, int start, int end)
    {
    }
}

internal sealed class MovingRegistration<TWorld, TArchetype, TTransform, TVelocity>(int index) : Registration(index, typeof(TArchetype), BodyKind.Moving)
    where TArchetype : struct, IArchetypeSchema<TArchetype>
    where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
    where TVelocity : struct, IPhysicsComponent<TVelocity, Velocity2D>
{
    protected override int ReadUsedLength() => GeneratedQuery.GetUsedLength<TWorld, TArchetype>();

    internal override void Gather(PhysicsSimulation simulation, int start, int end, GatherErrors errors)
    {
        uint[] generations = GeneratedQuery.GetGenerations<TWorld, TArchetype>();
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TVelocity[] velocities = GeneratedQuery.GetComponents<TWorld, TArchetype, TVelocity>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            var generation = Volatile.Read(ref generations[slot]);
            if (generation == 0)
            {
                MarkInactive(simulation, index);
                continue;
            }

            ref Transform2D transform = ref TTransform.Data(ref transforms[slot]);
            ref Velocity2D velocity = ref TVelocity.Data(ref velocities[slot]);
            if ((CheckTransform(transform) ?? CheckVelocity(velocity)) is { } problem)
            {
                Report(errors, slot, problem);
                MarkInactive(simulation, index);
                continue;
            }

            simulation.Bodies[index] = MovingBody(transform, velocity, simulation);
            simulation.Infos[index] = new() { Key = new(Index, slot, generation), Kind = BodyKind.Moving };
        }
    }

    internal override void Scatter(PhysicsSimulation simulation, int start, int end)
    {
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TVelocity[] velocities = GeneratedQuery.GetComponents<TWorld, TArchetype, TVelocity>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            if (simulation.Infos[index].Kind == BodyKind.Moving)
            {
                WriteBack(slot, simulation.Bodies[index], simulation.Infos[index].Key.Generation, ref TTransform.Data(ref transforms[slot]), ref TVelocity.Data(ref velocities[slot]));
            }
        }
    }
}

internal sealed class CasterRegistration<TWorld, TArchetype, TTransform, TVelocity, TCaster>(int index) : Registration(index, typeof(TArchetype), BodyKind.Caster)
    where TArchetype : struct, IArchetypeSchema<TArchetype>
    where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
    where TVelocity : struct, IPhysicsComponent<TVelocity, Velocity2D>
    where TCaster : struct, IPhysicsComponent<TCaster, Caster2D>
{
    protected override int ReadUsedLength() => GeneratedQuery.GetUsedLength<TWorld, TArchetype>();

    internal override void Gather(PhysicsSimulation simulation, int start, int end, GatherErrors errors)
    {
        uint[] generations = GeneratedQuery.GetGenerations<TWorld, TArchetype>();
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TVelocity[] velocities = GeneratedQuery.GetComponents<TWorld, TArchetype, TVelocity>();
        TCaster[] casters = GeneratedQuery.GetComponents<TWorld, TArchetype, TCaster>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            var generation = Volatile.Read(ref generations[slot]);
            if (generation == 0)
            {
                MarkInactive(simulation, index);
                continue;
            }

            ref Transform2D transform = ref TTransform.Data(ref transforms[slot]);
            ref Velocity2D velocity = ref TVelocity.Data(ref velocities[slot]);
            ref Caster2D caster = ref TCaster.Data(ref casters[slot]);
            if ((CheckTransform(transform) ?? CheckVelocity(velocity) ?? CheckCaster(caster)) is { } problem)
            {
                Report(errors, slot, problem);
                MarkInactive(simulation, index);
                continue;
            }

            simulation.Bodies[index] = MovingBody(transform, velocity, simulation);
            simulation.Infos[index] = new()
            {
                Key = new(Index, slot, generation),
                Kind = BodyKind.Caster,
                Filter = caster.Filter,
                CastMode = caster.Mode,
                CastLength = caster.Length,
                CastDisabled = caster.Disabled,
            };
        }
    }

    internal override void Scatter(PhysicsSimulation simulation, int start, int end)
    {
        TTransform[] transforms = GeneratedQuery.GetComponents<TWorld, TArchetype, TTransform>();
        TVelocity[] velocities = GeneratedQuery.GetComponents<TWorld, TArchetype, TVelocity>();
        for (var slot = start; slot < end; slot++)
        {
            var index = BaseIndex + slot;
            if (simulation.Infos[index].Kind == BodyKind.Caster)
            {
                WriteBack(slot, simulation.Bodies[index], simulation.Infos[index].Key.Generation, ref TTransform.Data(ref transforms[slot]), ref TVelocity.Data(ref velocities[slot]));
            }
        }
    }
}
