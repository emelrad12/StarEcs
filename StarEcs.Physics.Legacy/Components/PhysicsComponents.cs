using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>World pose of an entity's origin. Rotation is in radians, counter-clockwise.</summary>
public struct Transform2D
{
    public Vector2 Position;
    public float Rotation;
}

/// <summary>
/// Linear velocity is the center-of-mass velocity for dynamic bodies and the origin velocity for every other moving entity.
/// </summary>
public struct Velocity2D
{
    public Vector2 Linear;
    public float Angular;
    public DragOverride Drag;
}

/// <summary>Replaces the world-default drag coefficients when enabled. Zero coefficients disable drag.</summary>
public struct DragOverride
{
    public bool Enabled;
    public float Linear;
    public float Angular;
}

/// <summary>
/// Game-supplied mass properties of a dynamic body. Inertia is about the center of mass; zero means fixed rotation.
/// Force and torque accumulate until the next step applies and clears them.
/// </summary>
public struct Body2D
{
    public float Mass;
    public float Inertia;
    public Vector2 LocalCenter;
    public Vector2 Force;
    public float Torque;
}

public struct Collider2D
{
    public Shape2D? Shape;
    public CollisionFilter Filter;
    public float Friction;
    public float Restitution;
    public bool IsSensor;
    public bool CollisionsDisabled;
}

public enum CasterMode
{
    Projectile,
    Beam,
}

/// <summary>
/// A projectile sweeps the motion it travelled this step; a beam casts <see cref="Length"/> along its facing from its end-of-step pose.
/// </summary>
public struct Caster2D
{
    public CasterMode Mode;
    public float Length;
    public CollisionFilter Filter;
    public bool Disabled;
}
