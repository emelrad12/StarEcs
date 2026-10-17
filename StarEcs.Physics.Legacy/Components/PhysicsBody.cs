using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>Helpers that apply game impulses and forces to dynamic-body components. Zero inertia means fixed rotation, so torque has no effect.</summary>
public static class PhysicsBody
{
    public static Vector2 GetWorldCenter(in Body2D body, in Transform2D transform) => transform.Position + Rotation.FromAngle(transform.Rotation).Rotate(body.LocalCenter);

    public static void ApplyLinearImpulse(ref Velocity2D velocity, in Body2D body, in Transform2D transform, Vector2 impulse, Vector2 worldPoint)
    {
        velocity.Linear += impulse / body.Mass;
        if (body.Inertia > 0)
        {
            velocity.Angular += PolygonMath.Cross(worldPoint - GetWorldCenter(body, transform), impulse) / body.Inertia;
        }
    }

    public static void ApplyLinearImpulseToCenter(ref Velocity2D velocity, in Body2D body, Vector2 impulse) => velocity.Linear += impulse / body.Mass;

    public static void ApplyAngularImpulse(ref Velocity2D velocity, in Body2D body, float impulse)
    {
        if (body.Inertia > 0)
        {
            velocity.Angular += impulse / body.Inertia;
        }
    }

    public static void ApplyForce(ref Body2D body, in Transform2D transform, Vector2 force, Vector2 worldPoint)
    {
        body.Force += force;
        body.Torque += PolygonMath.Cross(worldPoint - GetWorldCenter(body, transform), force);
    }

    public static void ApplyForceToCenter(ref Body2D body, Vector2 force) => body.Force += force;

    public static void ApplyTorque(ref Body2D body, float torque) => body.Torque += torque;
}
