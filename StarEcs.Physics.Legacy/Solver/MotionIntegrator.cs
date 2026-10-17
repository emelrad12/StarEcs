using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>Substep integration shared by dynamic bodies, plain moving entities and casters.</summary>
internal static class MotionIntegrator
{
    internal static (float Linear, float Angular) ResolveDrag(DragOverride drag, float defaultLinear, float defaultAngular) =>
        drag.Enabled ? (drag.Linear, drag.Angular) : (defaultLinear, defaultAngular);

    /// <summary>Applies drag as <c>v / (1 + h·c)</c>, then the accumulated force and torque, then the speed cap.</summary>
    internal static void IntegrateVelocity(ref SolverBody body, float substep, float maxLinearSpeed)
    {
        if (body.IsStatic)
        {
            return;
        }

        Vector2 linear = body.LinearVelocity / (1 + substep * body.LinearDrag) + substep * body.InverseMass * body.Force;
        var angular = body.AngularVelocity / (1 + substep * body.AngularDrag) + substep * body.InverseInertia * body.Torque;
        if (linear.LengthSquared() > maxLinearSpeed * maxLinearSpeed)
        {
            linear *= maxLinearSpeed / linear.Length();
        }

        body.LinearVelocity = linear;
        body.AngularVelocity = angular;
    }

    internal static void IntegratePosition(ref SolverBody body, float substep)
    {
        if (body.IsStatic)
        {
            return;
        }

        body.DeltaPosition += substep * body.LinearVelocity;
        body.DeltaAngle += substep * body.AngularVelocity;
        body.DeltaRotation = Rotation.FromAngle(body.DeltaAngle);
    }

    /// <summary>Folds the step's deltas into the start pose so the body is ready for the next step.</summary>
    internal static void FinishStep(ref SolverBody body)
    {
        body.StartCenter += body.DeltaPosition;
        body.StartAngle += body.DeltaAngle;
        body.DeltaPosition = Vector2.Zero;
        body.DeltaAngle = 0;
        body.DeltaRotation = Rotation.Identity;
    }
}
