using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// Packed per-step state of a moving entity or body. Positions stay at their start-of-step values while substeps accumulate deltas, which keeps
/// contact anchors fixed relative to each center of mass during the step.
/// </summary>
internal struct SolverBody
{
    public SolverBody() => DeltaRotation = Rotation.Identity;

    internal Vector2 StartCenter;
    internal float StartAngle;
    internal Vector2 LocalCenter;
    internal Vector2 LinearVelocity;
    internal float AngularVelocity;
    internal float InverseMass;
    internal float InverseInertia;
    internal float LinearDrag;
    internal float AngularDrag;
    internal Vector2 Force;
    internal float Torque;
    internal Vector2 DeltaPosition;
    internal float DeltaAngle;
    internal Rotation DeltaRotation;
    internal bool IsStatic;

    internal readonly Vector2 CurrentCenter => StartCenter + DeltaPosition;

    internal readonly float CurrentAngle => StartAngle + DeltaAngle;

    internal readonly Vector2 CurrentOrigin => CurrentCenter - Rotation.FromAngle(CurrentAngle).Rotate(LocalCenter);
}
