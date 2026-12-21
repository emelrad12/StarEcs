namespace StarEcs.Physics;

/// <summary>Where a body's origin is in the world, in metres. The origin is the body's centre of mass.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct PositionComponent
{
    public double X;
    public double Y;
    public double Z;
}

/// <summary>How a body is turned: a unit quaternion from the body frame to the world frame.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct RotationComponent
{
    public float X;
    public float Y;
    public float Z;
    public float W;
}

/// <summary>How fast a body moves, in world metres per second.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct LinearVelocityComponent
{
    public float X;
    public float Y;
    public float Z;
}

/// <summary>How fast a rigid body spins, in body-frame radians per second.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct AngularVelocityComponent
{
    public float X;
    public float Y;
    public float Z;
}

/// <summary>How heavy a body is, in kilograms. Must be finite and greater than zero.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct MassComponent
{
    public double Kilograms;
}

/// <summary>The principal moments of inertia about the body axes, in kilogram square metres. Each must be finite and greater than zero.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct InertiaComponent
{
    public float X;
    public float Y;
    public float Z;
}

/// <summary>
/// The quadratic drag that limits a rigid body's speed and spin: along each body axis F = −c·v·|v|, and about each body axis the same against the angular
/// velocity. Linear coefficients are in N·s²/m², angular ones in N·m·s².
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct DragComponent
{
    public float LinearX;
    public float LinearY;
    public float LinearZ;
    public float AngularX;
    public float AngularY;
    public float AngularZ;
}

/// <summary>
/// The force and torque applied to a rigid body for the current tick, in the body frame, about its centre of mass. Game code adds to it before
/// <see cref="PhysicsSpace.StepBodies{TWorld}"/>, which integrates it and then clears it.
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct WrenchComponent
{
    public float ForceX;
    public float ForceY;
    public float ForceZ;
    public float TorqueX;
    public float TorqueY;
    public float TorqueZ;
}

/// <summary>The shape of a rigid or immovable body: an id from <see cref="ShapeRegistry.Register"/>. Zero is not a shape.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ShapeComponent
{
    public int Id;
}

/// <summary>
/// Which bodies a body collides with. <see cref="Layers"/> holds the body's own layer bits and <see cref="Mask"/> the layers it collides with. Two bodies are
/// tested only when each one's mask meets the other's layers, and they do not share a nonzero <see cref="Group"/>.
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct CollisionFilterComponent
{
    public uint Layers;
    public uint Mask;
    public uint Group;
}

/// <summary>The filter rule of <see cref="CollisionFilterComponent"/>.</summary>
public static class CollisionFilter
{
    /// <summary>Whether two filters let their bodies collide: each mask meets the other's layers, and they share no nonzero group.</summary>
    public static bool Allows(uint layersA, uint maskA, uint groupA, uint layersB, uint maskB, uint groupB) =>
        (maskA & layersB) != 0 && (maskB & layersA) != 0 && (groupA == 0 || groupA != groupB);

    /// <summary>Whether a ray or range query with <paramref name="mask"/> and <paramref name="group"/> sees a body: its mask meets the body's layers, and the body is not in its nonzero group.</summary>
    public static bool Sees(uint mask, uint group, uint bodyLayers, uint bodyGroup) => (mask & bodyLayers) != 0 && (group == 0 || group != bodyGroup);
}

/// <summary>A particle's sphere and surface: its radius in metres, how much it bounces (0 to 1) and its friction coefficient.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ParticleComponent
{
    public float Radius;
    public float Restitution;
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
