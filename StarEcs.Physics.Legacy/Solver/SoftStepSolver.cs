using System.Numerics;
using System.Runtime.CompilerServices;
using StarEcs.Scheduling;

namespace StarEcs.Physics.Legacy;

internal struct ConstraintPoint
{
    /// <summary>Contact point relative to each body's center of mass, fixed for the whole step.</summary>
    internal Vector2 AnchorA;
    internal Vector2 AnchorB;

    /// <summary>Separation with the anchor offset removed, so the current separation is this plus the bodies' relative displacement.</summary>
    internal float BaseSeparation;

    /// <summary>Normal velocity before the step; negative when approaching. Used for restitution and hit events.</summary>
    internal float RelativeVelocity;
    internal float NormalImpulse;
    internal float TangentImpulse;
    internal float MaxNormalImpulse;
    internal float NormalMass;
    internal float TangentMass;

    /// <summary>Normal impulse actually delivered over the whole step, summed across substeps and restitution.</summary>
    internal float TotalNormalImpulse;
}

[InlineArray(2)]
internal struct ConstraintPoints
{
    private ConstraintPoint _element;
}

internal struct ContactConstraint
{
    internal int BodyA;
    internal int BodyB;
    internal Vector2 Normal;
    internal float Friction;
    internal float Restitution;
    internal Softness Softness;
    internal int PointCount;
    internal ConstraintPoints Points;
}

/// <summary>
/// Box2D v3-style soft step: every substep integrates velocities, warm starts, solves with soft position bias, integrates positions and relaxes
/// without bias; restitution runs once after the substeps. Each color of the constraint graph is solved in parallel, the overflow set on one thread.
/// </summary>
internal sealed class SoftStepSolver
{
    internal static void Prepare(in Contact contact, ReadOnlySpan<SolverBody> bodies, in SolverContext context, out ContactConstraint constraint)
    {
        ref readonly SolverBody a = ref bodies[contact.BodyA];
        ref readonly SolverBody b = ref bodies[contact.BodyB];
        Vector2 normal = contact.Manifold.Normal;
        Vector2 tangent = new(normal.Y, -normal.X);
        constraint = new()
        {
            BodyA = contact.BodyA,
            BodyB = contact.BodyB,
            Normal = normal,
            Friction = contact.Friction,
            Restitution = contact.Restitution,
            Softness = a.IsStatic || b.IsStatic ? context.StaticSoftness : context.ContactSoftness,
            PointCount = contact.Manifold.PointCount,
        };

        // Manifold anchors are relative to A's origin; constraint anchors are relative to each center of mass.
        Vector2 originToCenterA = Rotation.FromAngle(a.StartAngle).Rotate(a.LocalCenter);
        for (var index = 0; index < constraint.PointCount; index++)
        {
            ref readonly ManifoldPoint source = ref contact.Manifold.Points[index];
            ref ConstraintPoint point = ref constraint.Points[index];
            Vector2 anchorA = source.AnchorA - originToCenterA;
            Vector2 anchorB = anchorA + (a.StartCenter - b.StartCenter);
            point.AnchorA = anchorA;
            point.AnchorB = anchorB;
            point.BaseSeparation = source.Separation - Vector2.Dot(anchorB - anchorA, normal);
            point.NormalImpulse = source.NormalImpulse;
            point.TangentImpulse = source.TangentImpulse;
            point.NormalMass = InverseOrZero(EffectiveMass(a, b, anchorA, anchorB, normal));
            point.TangentMass = InverseOrZero(EffectiveMass(a, b, anchorA, anchorB, tangent));
            point.RelativeVelocity = Vector2.Dot(normal, b.LinearVelocity + Cross(b.AngularVelocity, anchorB) - a.LinearVelocity - Cross(a.AngularVelocity, anchorA));
        }
    }

    internal static void StoreImpulses(in ContactConstraint constraint, ref Manifold manifold)
    {
        for (var index = 0; index < constraint.PointCount; index++)
        {
            manifold.Points[index].NormalImpulse = constraint.Points[index].NormalImpulse;
            manifold.Points[index].TangentImpulse = constraint.Points[index].TangentImpulse;
        }
    }

    internal void Solve(SolverBody[] bodies, int bodyCount, ContactConstraint[] constraints, GraphColoring coloring, in SolverContext context, IPhaseRunner runner)
    {
        var order = coloring.Order;
        for (var substep = 0; substep < context.SubstepCount; substep++)
        {
            runner.Run(new IntegrateVelocitiesJob(bodies, context.Substep, context.MaxLinearSpeed), bodyCount);
            RunColored(new ConstraintJob(bodies, constraints, order, 0, ConstraintPass.WarmStart, context), coloring, runner);
            RunColored(new ConstraintJob(bodies, constraints, order, 0, ConstraintPass.Solve, context), coloring, runner);
            runner.Run(new IntegratePositionsJob(bodies, context.Substep), bodyCount);
            RunColored(new ConstraintJob(bodies, constraints, order, 0, ConstraintPass.Relax, context), coloring, runner);
        }

        RunColored(new ConstraintJob(bodies, constraints, order, 0, ConstraintPass.Restitution, context), coloring, runner);
    }

    private static void RunColored(ConstraintJob job, GraphColoring coloring, IPhaseRunner runner)
    {
        for (var color = 0; color < GraphColoring.MaxColors; color++)
        {
            var (start, count) = coloring.GetColorRange(color);
            runner.Run(job.At(start), count);
        }

        // Overflow constraints may share bodies, so they run in order on this thread.
        var (overflowStart, overflowCount) = coloring.OverflowRange;
        job.At(overflowStart).ExecuteRange(0, overflowCount);
    }

    private static float EffectiveMass(in SolverBody a, in SolverBody b, Vector2 anchorA, Vector2 anchorB, Vector2 direction)
    {
        var armA = Cross(anchorA, direction);
        var armB = Cross(anchorB, direction);
        return a.InverseMass + b.InverseMass + a.InverseInertia * armA * armA + b.InverseInertia * armB * armB;
    }

    private static float InverseOrZero(float value) => value > 0 ? 1 / value : 0;

    private static float Cross(Vector2 first, Vector2 second) => first.X * second.Y - first.Y * second.X;

    private static Vector2 Cross(float angular, Vector2 arm) => new(-angular * arm.Y, angular * arm.X);

    private enum ConstraintPass
    {
        WarmStart,
        Solve,
        Relax,
        Restitution,
    }

    private readonly struct IntegrateVelocitiesJob(SolverBody[] bodies, float substep, float maxLinearSpeed) : IRangeJob
    {
        private readonly SolverBody[] _bodies = bodies;
        private readonly float _substep = substep;
        private readonly float _maxLinearSpeed = maxLinearSpeed;

        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                MotionIntegrator.IntegrateVelocity(ref _bodies[index], _substep, _maxLinearSpeed);
            }
        }
    }

    private readonly struct IntegratePositionsJob(SolverBody[] bodies, float substep) : IRangeJob
    {
        private readonly SolverBody[] _bodies = bodies;
        private readonly float _substep = substep;

        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                MotionIntegrator.IntegratePosition(ref _bodies[index], _substep);
            }
        }
    }

    private readonly struct ConstraintJob(SolverBody[] bodies, ContactConstraint[] constraints, int[] order, int offset, ConstraintPass pass, SolverContext context)
        : IRangeJob
    {
        private readonly SolverBody[] _bodies = bodies;
        private readonly ContactConstraint[] _constraints = constraints;
        private readonly int[] _order = order;
        private readonly int _offset = offset;
        private readonly ConstraintPass _pass = pass;
        private readonly SolverContext _context = context;

        internal ConstraintJob At(int offset) => new(_bodies, _constraints, _order, offset, _pass, _context);

        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                ref ContactConstraint constraint = ref _constraints[_order[_offset + index]];
                switch (_pass)
                {
                    case ConstraintPass.WarmStart:
                        WarmStart(ref constraint);
                        break;
                    case ConstraintPass.Solve:
                        SolveContact(ref constraint, useBias: true);
                        break;
                    case ConstraintPass.Relax:
                        SolveContact(ref constraint, useBias: false);
                        break;
                    default:
                        ApplyRestitution(ref constraint);
                        break;
                }
            }
        }

        private void WarmStart(ref ContactConstraint constraint)
        {
            ref SolverBody a = ref _bodies[constraint.BodyA];
            ref SolverBody b = ref _bodies[constraint.BodyB];
            Vector2 tangent = new(constraint.Normal.Y, -constraint.Normal.X);
            Velocities velocities = new(a, b);
            for (var index = 0; index < constraint.PointCount; index++)
            {
                ref ConstraintPoint point = ref constraint.Points[index];
                point.TotalNormalImpulse += point.NormalImpulse;
                velocities.Apply(a, b, point.AnchorA, point.AnchorB, point.NormalImpulse * constraint.Normal + point.TangentImpulse * tangent);
            }

            velocities.Store(ref a, ref b);
        }

        private void SolveContact(ref ContactConstraint constraint, bool useBias)
        {
            ref SolverBody a = ref _bodies[constraint.BodyA];
            ref SolverBody b = ref _bodies[constraint.BodyB];
            Vector2 normal = constraint.Normal;
            Vector2 tangent = new(normal.Y, -normal.X);
            Vector2 relativeDisplacement = b.DeltaPosition - a.DeltaPosition;
            Velocities velocities = new(a, b);

            for (var index = 0; index < constraint.PointCount; index++)
            {
                ref ConstraintPoint point = ref constraint.Points[index];
                var separation = point.BaseSeparation +
                                 Vector2.Dot(relativeDisplacement + b.DeltaRotation.Rotate(point.AnchorB) - a.DeltaRotation.Rotate(point.AnchorA), normal);
                var velocityBias = 0f;
                var massScale = 1f;
                var impulseScale = 0f;
                if (separation > 0)
                {
                    // Speculative: allow closing exactly the remaining gap this substep.
                    velocityBias = separation * _context.InverseSubstep;
                }
                else if (useBias)
                {
                    velocityBias = MathF.Max(constraint.Softness.BiasRate * separation, -_context.MaxContactPushSpeed);
                    massScale = constraint.Softness.MassScale;
                    impulseScale = constraint.Softness.ImpulseScale;
                }

                var normalSpeed = Vector2.Dot(velocities.Relative(point.AnchorA, point.AnchorB), normal);
                var impulse = -point.NormalMass * massScale * (normalSpeed + velocityBias) - impulseScale * point.NormalImpulse;
                var accumulated = MathF.Max(point.NormalImpulse + impulse, 0);
                impulse = accumulated - point.NormalImpulse;
                point.NormalImpulse = accumulated;
                point.MaxNormalImpulse = MathF.Max(point.MaxNormalImpulse, impulse);
                point.TotalNormalImpulse += impulse;
                velocities.Apply(a, b, point.AnchorA, point.AnchorB, impulse * normal);
            }

            for (var index = 0; index < constraint.PointCount; index++)
            {
                ref ConstraintPoint point = ref constraint.Points[index];
                var tangentSpeed = Vector2.Dot(velocities.Relative(point.AnchorA, point.AnchorB), tangent);
                var maxFriction = constraint.Friction * point.NormalImpulse;
                var accumulated = Math.Clamp(point.TangentImpulse - point.TangentMass * tangentSpeed, -maxFriction, maxFriction);
                var impulse = accumulated - point.TangentImpulse;
                point.TangentImpulse = accumulated;
                velocities.Apply(a, b, point.AnchorA, point.AnchorB, impulse * tangent);
            }

            velocities.Store(ref a, ref b);
        }

        private void ApplyRestitution(ref ContactConstraint constraint)
        {
            if (constraint.Restitution == 0)
            {
                return;
            }

            ref SolverBody a = ref _bodies[constraint.BodyA];
            ref SolverBody b = ref _bodies[constraint.BodyB];
            Velocities velocities = new(a, b);
            for (var index = 0; index < constraint.PointCount; index++)
            {
                // Skip slow approaches and speculative points that never pushed.
                ref ConstraintPoint point = ref constraint.Points[index];
                if (point.RelativeVelocity > -_context.RestitutionThreshold || point.MaxNormalImpulse == 0)
                {
                    continue;
                }

                var normalSpeed = Vector2.Dot(velocities.Relative(point.AnchorA, point.AnchorB), constraint.Normal);
                var impulse = -point.NormalMass * (normalSpeed + constraint.Restitution * point.RelativeVelocity);
                var accumulated = MathF.Max(point.NormalImpulse + impulse, 0);
                impulse = accumulated - point.NormalImpulse;
                point.NormalImpulse = accumulated;
                point.MaxNormalImpulse = MathF.Max(point.MaxNormalImpulse, impulse);
                point.TotalNormalImpulse += impulse;
                velocities.Apply(a, b, point.AnchorA, point.AnchorB, impulse * constraint.Normal);
            }

            velocities.Store(ref a, ref b);
        }
    }

    // Working copy of both bodies' velocities. Static bodies are never written back, so several colors' jobs may share them safely.
    private struct Velocities(in SolverBody a, in SolverBody b)
    {
        private Vector2 _linearA = a.LinearVelocity;
        private float _angularA = a.AngularVelocity;
        private Vector2 _linearB = b.LinearVelocity;
        private float _angularB = b.AngularVelocity;

        internal readonly Vector2 Relative(Vector2 anchorA, Vector2 anchorB) => _linearB + Cross(_angularB, anchorB) - _linearA - Cross(_angularA, anchorA);

        internal void Apply(in SolverBody a, in SolverBody b, Vector2 anchorA, Vector2 anchorB, Vector2 impulse)
        {
            _linearA -= a.InverseMass * impulse;
            _angularA -= a.InverseInertia * Cross(anchorA, impulse);
            _linearB += b.InverseMass * impulse;
            _angularB += b.InverseInertia * Cross(anchorB, impulse);
        }

        internal readonly void Store(ref SolverBody a, ref SolverBody b)
        {
            if (!a.IsStatic)
            {
                a.LinearVelocity = _linearA;
                a.AngularVelocity = _angularA;
            }

            if (!b.IsStatic)
            {
                b.LinearVelocity = _linearB;
                b.AngularVelocity = _angularB;
            }
        }
    }
}
