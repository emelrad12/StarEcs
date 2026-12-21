namespace StarEcs.Physics;

/// <summary>Where a body's origin is in the world, in metres. The origin is the body's centre of mass.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct PositionComponent
{
    /// <summary>Along the world X axis, in metres.</summary>
    public double X;

    /// <summary>Along the world Y axis, in metres.</summary>
    public double Y;

    /// <summary>Along the world Z axis, in metres.</summary>
    public double Z;
}

/// <summary>How a body is turned: a unit quaternion from the body frame to the world frame.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct RotationComponent
{
    /// <summary>The quaternion's X component.</summary>
    public float X;

    /// <summary>The quaternion's Y component.</summary>
    public float Y;

    /// <summary>The quaternion's Z component.</summary>
    public float Z;

    /// <summary>The quaternion's scalar component.</summary>
    public float W;
}

/// <summary>How fast a body moves, in world metres per second.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct LinearVelocityComponent
{
    /// <summary>Along the world X axis, in metres per second.</summary>
    public float X;

    /// <summary>Along the world Y axis, in metres per second.</summary>
    public float Y;

    /// <summary>Along the world Z axis, in metres per second.</summary>
    public float Z;
}

/// <summary>How fast a rigid body spins, in body-frame radians per second.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct AngularVelocityComponent
{
    /// <summary>About the body X axis, in radians per second.</summary>
    public float X;

    /// <summary>About the body Y axis, in radians per second.</summary>
    public float Y;

    /// <summary>About the body Z axis, in radians per second.</summary>
    public float Z;
}

/// <summary>How heavy a body is, in kilograms. Must be finite and greater than zero.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct MassComponent
{
    /// <summary>The mass, in kilograms.</summary>
    public double Kilograms;
}

/// <summary>The principal moments of inertia about the body axes, in kilogram square metres. Each must be finite and greater than zero.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct InertiaComponent
{
    /// <summary>About the body X axis, in kg·m².</summary>
    public float X;

    /// <summary>About the body Y axis, in kg·m².</summary>
    public float Y;

    /// <summary>About the body Z axis, in kg·m².</summary>
    public float Z;
}

/// <summary>
/// The quadratic drag that limits a rigid body's speed and spin: along each body axis F = −c·v·|v|, and about each body axis the same against the angular
/// velocity. Linear coefficients are in N·s²/m², angular ones in N·m·s².
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct DragComponent
{
    /// <summary>Against motion along the body X axis, in N·s²/m².</summary>
    public float LinearX;

    /// <summary>Against motion along the body Y axis, in N·s²/m².</summary>
    public float LinearY;

    /// <summary>Against motion along the body Z axis, in N·s²/m².</summary>
    public float LinearZ;

    /// <summary>Against spin about the body X axis, in N·m·s².</summary>
    public float AngularX;

    /// <summary>Against spin about the body Y axis, in N·m·s².</summary>
    public float AngularY;

    /// <summary>Against spin about the body Z axis, in N·m·s².</summary>
    public float AngularZ;
}

/// <summary>
/// The force and torque applied to a rigid body for the current tick, in the body frame, about its centre of mass. Game code adds to it before
/// <see cref="PhysicsSpace.StepBodies{TWorld}"/>, which integrates it and then clears it.
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct WrenchComponent
{
    /// <summary>Along the body X axis, in newtons.</summary>
    public float ForceX;

    /// <summary>Along the body Y axis, in newtons.</summary>
    public float ForceY;

    /// <summary>Along the body Z axis, in newtons.</summary>
    public float ForceZ;

    /// <summary>About the body X axis, in newton metres.</summary>
    public float TorqueX;

    /// <summary>About the body Y axis, in newton metres.</summary>
    public float TorqueY;

    /// <summary>About the body Z axis, in newton metres.</summary>
    public float TorqueZ;
}

/// <summary>The shape of a rigid or immovable body: an id from <see cref="ShapeRegistry.Register"/>. Zero is not a shape.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ShapeComponent
{
    /// <summary>The id <see cref="ShapeRegistry.Register"/> returned.</summary>
    public int Id;
}

/// <summary>
/// Which bodies a body collides with. <see cref="Layers"/> holds the body's own layer bits and <see cref="Mask"/> the layers it collides with. Two bodies are
/// tested only when each one's mask meets the other's layers, and they do not share a nonzero <see cref="Group"/>.
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct CollisionFilterComponent
{
    /// <summary>The layers the body is on, one bit each.</summary>
    public uint Layers;

    /// <summary>The layers the body collides with.</summary>
    public uint Mask;

    /// <summary>Bodies that share a nonzero group never collide; zero is no group.</summary>
    public uint Group;
}

/// <summary>The filter rule of <see cref="CollisionFilterComponent"/>.</summary>
internal static class CollisionFilter
{
    /// <summary>Whether two filters let their bodies collide: each mask meets the other's layers, and they share no nonzero group.</summary>
    internal static bool Allows(uint layersA, uint maskA, uint groupA, uint layersB, uint maskB, uint groupB) =>
        (maskA & layersB) != 0 && (maskB & layersA) != 0 && (groupA == 0 || groupA != groupB);

    /// <summary>
    /// Whether a ray or range query with <paramref name="mask"/> and <paramref name="group"/> sees a body: its mask meets the body's layers, and the body is
    /// not in its nonzero group.
    /// </summary>
    internal static bool Sees(uint mask, uint group, uint bodyLayers, uint bodyGroup) => (mask & bodyLayers) != 0 && (group == 0 || group != bodyGroup);
}

/// <summary>A particle's sphere and surface: its radius in metres, how much it bounces (0 to 1) and its friction coefficient.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ParticleComponent
{
    /// <summary>The radius of the sphere around the particle, in metres; zero for a point.</summary>
    public float Radius;

    /// <summary>How much it bounces, from 0 to 1.</summary>
    public float Restitution;

    /// <summary>Its friction coefficient, at least zero.</summary>
    public float Friction;
}

/// <summary>
/// Marks a particle that moves in <see cref="PhysicsSpace.StepInterceptors{TWorld}"/>, before the other particles, and can hit them where they stand.
/// </summary>
[Tag]
public struct Interceptor;

/// <summary>
/// A body that forces, torques and collisions move and turn. An archetype includes exactly one of <see cref="RigidBody"/>, <see cref="Particle"/> and
/// <see cref="ImmovableBody"/>.
/// </summary>
[ComponentGroup]
[WithComponent(typeof(PositionComponent), typeof(RotationComponent), typeof(LinearVelocityComponent), typeof(AngularVelocityComponent), typeof(MassComponent),
    typeof(InertiaComponent), typeof(DragComponent), typeof(WrenchComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent))]
public struct RigidBody;

/// <summary>
/// A point mass with a sphere around it and no rotation, moved as a ray cast along its velocity each tick. It coasts: only a collision or game code changes
/// its velocity.
/// </summary>
[ComponentGroup]
[WithComponent(typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(MassComponent), typeof(ParticleComponent), typeof(CollisionFilterComponent))]
[WithTag(typeof(Interceptor))]
public struct Particle;

/// <summary>A body that never moves: it collides as an infinite mass, and the step never writes it.</summary>
[ComponentGroup]
[WithComponent(typeof(PositionComponent), typeof(RotationComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent))]
public struct ImmovableBody;
