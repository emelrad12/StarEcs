using static System.FormattableString;

namespace StarEcs.Physics;

/// <summary>Where a body's origin is in the world, in metres. The origin is the body's centre of mass.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct PositionComponent : IColumnarValidator<PositionComponent.ReadOnlyRef>
{
    /// <summary>Along the world X axis, in metres.</summary>
    public double X;

    /// <summary>Along the world Y axis, in metres.</summary>
    public double Y;

    /// <summary>Along the world Z axis, in metres.</summary>
    public double Z;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!PhysicsValidation.IsFinite(component.X, component.Y, component.Z))
            context.Fail(Invariant($"Position ({component.X}, {component.Y}, {component.Z}) must be finite."));
    }
}

/// <summary>How a body is turned: a unit quaternion from the body frame to the world frame.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct RotationComponent : IColumnarValidator<RotationComponent.ReadOnlyRef>
{
    /// <summary>The quaternion's X component.</summary>
    public float X;

    /// <summary>The quaternion's Y component.</summary>
    public float Y;

    /// <summary>The quaternion's Z component.</summary>
    public float Z;

    /// <summary>The quaternion's scalar component.</summary>
    public float W;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!PhysicsValidation.IsUnitQuaternion(component.X, component.Y, component.Z, component.W))
            context.Fail(Invariant($"Rotation ({component.X}, {component.Y}, {component.Z}, {component.W}) must be a finite unit quaternion."));
    }
}

/// <summary>How fast a body moves, in world metres per second.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct LinearVelocityComponent : IColumnarValidator<LinearVelocityComponent.ReadOnlyRef>
{
    /// <summary>Along the world X axis, in metres per second.</summary>
    public float X;

    /// <summary>Along the world Y axis, in metres per second.</summary>
    public float Y;

    /// <summary>Along the world Z axis, in metres per second.</summary>
    public float Z;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!PhysicsValidation.IsFinite(component.X, component.Y, component.Z))
            context.Fail(Invariant($"Linear velocity ({component.X}, {component.Y}, {component.Z}) must be finite."));
    }
}

/// <summary>How fast a rigid body spins, in body-frame radians per second.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct AngularVelocityComponent : IColumnarValidator<AngularVelocityComponent.ReadOnlyRef>
{
    /// <summary>About the body X axis, in radians per second.</summary>
    public float X;

    /// <summary>About the body Y axis, in radians per second.</summary>
    public float Y;

    /// <summary>About the body Z axis, in radians per second.</summary>
    public float Z;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!PhysicsValidation.IsFinite(component.X, component.Y, component.Z))
            context.Fail(Invariant($"Angular velocity ({component.X}, {component.Y}, {component.Z}) must be finite."));
    }
}

/// <summary>How heavy a body is, in kilograms. Must be finite, greater than zero and invertible in <c>float</c>.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct MassComponent : IColumnarValidator<MassComponent.ReadOnlyRef>
{
    /// <summary>The mass, in kilograms.</summary>
    public double Kilograms;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!PhysicsValidation.IsValidMass(component.Kilograms))
            context.Fail(Invariant($"Mass {component.Kilograms} kg must be finite, greater than zero and invertible in float."));
    }
}

/// <summary>The principal moments of inertia about the body axes, in kilogram square metres. Each must be finite, greater than zero and invertible in <c>float</c>.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct InertiaComponent : IColumnarValidator<InertiaComponent.ReadOnlyRef>
{
    /// <summary>About the body X axis, in kg·m².</summary>
    public float X;

    /// <summary>About the body Y axis, in kg·m².</summary>
    public float Y;

    /// <summary>About the body Z axis, in kg·m².</summary>
    public float Z;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!(PhysicsValidation.IsValidInertia(component.X) && PhysicsValidation.IsValidInertia(component.Y) && PhysicsValidation.IsValidInertia(component.Z)))
            context.Fail(Invariant($"Inertia ({component.X}, {component.Y}, {component.Z}) must have finite positive components invertible in float."));
    }
}

/// <summary>
/// The quadratic drag that limits a rigid body's speed and spin: along each body axis F = −c·v·|v|, and about each body axis the same against the angular
/// velocity. Linear coefficients are in N·s²/m², angular ones in N·m·s².
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct DragComponent : IColumnarValidator<DragComponent.ReadOnlyRef>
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

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!(PhysicsValidation.IsNonNegativeFinite(component.LinearX) && PhysicsValidation.IsNonNegativeFinite(component.LinearY)
                && PhysicsValidation.IsNonNegativeFinite(component.LinearZ) && PhysicsValidation.IsNonNegativeFinite(component.AngularX)
                && PhysicsValidation.IsNonNegativeFinite(component.AngularY) && PhysicsValidation.IsNonNegativeFinite(component.AngularZ)))
            context.Fail("Drag coefficients must be finite and at least zero.");
    }
}

/// <summary>
/// The force and torque applied to a rigid body for the current tick, in the body frame, about its centre of mass. Game code adds to it before
/// <see cref="PhysicsSpace.StepBodies{TWorld}"/>, which integrates it and then clears it.
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct WrenchComponent : IColumnarValidator<WrenchComponent.ReadOnlyRef>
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

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!(PhysicsValidation.IsFinite(component.ForceX, component.ForceY, component.ForceZ)
                && PhysicsValidation.IsFinite(component.TorqueX, component.TorqueY, component.TorqueZ)))
            context.Fail("Wrench force and torque components must be finite.");
    }
}

/// <summary>The shape of a rigid or immovable body: an id from <see cref="ShapeRegistry.Register"/>. Must be greater than zero.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ShapeComponent : IColumnarValidator<ShapeComponent.ReadOnlyRef>
{
    /// <summary>The id <see cref="ShapeRegistry.Register"/> returned.</summary>
    public int Id;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (component.Id <= 0) context.Fail(Invariant($"Shape id {component.Id} must be greater than zero."));
    }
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

/// <summary>The values of a <see cref="CollisionFilterComponent"/> beside each other, and its filter rule.</summary>
internal readonly record struct CollisionFilter(uint Layers, uint Mask, uint Group)
{
    /// <summary>Whether two filters let their bodies collide: each mask meets the other's layers, and they share no nonzero group.</summary>
    internal static bool Allows(in CollisionFilter a, in CollisionFilter b) => (a.Mask & b.Layers) != 0 && (b.Mask & a.Layers) != 0 && (a.Group == 0 || a.Group != b.Group);

    /// <summary>
    /// Whether a ray or range query with <paramref name="mask"/> and <paramref name="group"/> sees a body: its mask meets the body's layers, and the body is
    /// not in its nonzero group.
    /// </summary>
    internal static bool Sees(uint mask, uint group, uint bodyLayers, uint bodyGroup) => (mask & bodyLayers) != 0 && (group == 0 || group != bodyGroup);
}

/// <summary>A particle's sphere and surface: its radius in metres, how much it bounces (0 to 1) and its friction coefficient.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ParticleComponent : IColumnarValidator<ParticleComponent.ReadOnlyRef>
{
    /// <summary>The radius of the sphere around the particle, in metres; zero for a point.</summary>
    public float Radius;

    /// <summary>How much it bounces, from 0 to 1.</summary>
    public float Restitution;

    /// <summary>Its friction coefficient, at least zero.</summary>
    public float Friction;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (!PhysicsValidation.IsNonNegativeFinite(component.Radius))
            context.Fail(Invariant($"Particle radius {component.Radius} must be finite and at least zero."));
        if (!PhysicsValidation.IsRestitution(component.Restitution))
            context.Fail(Invariant($"Particle restitution {component.Restitution} must be from 0 to 1."));
        if (!PhysicsValidation.IsNonNegativeFinite(component.Friction))
            context.Fail(Invariant($"Particle friction {component.Friction} must be finite and at least zero."));
    }
}

/// <summary>
/// Marks a particle that moves in <see cref="PhysicsSpace.StepInterceptors{TWorld}"/>, before the other particles, and can hit them where they stand. Never set or
/// clear it between that call and <see cref="PhysicsSpace.StepParticles{TWorld}"/>: the particle would move twice in that tick, or not at all, and nothing checks it.
/// </summary>
[Tag]
public struct Interceptor;

/// <summary>
/// Takes a rigid body out of the physics for as long as it is set: the step does not move it, nothing hits it, and no ray cast or range query finds it. Every
/// <see cref="RigidBody"/> can be held. Set and clear it between step calls. Whoever holds a body writes where it is, how it is turned and how it moves; once it is
/// let go, physics goes on from those values. A wrench added to a held body is dropped by the step.
/// </summary>
[Tag]
public struct Held;

/// <summary>
/// A body that forces and torques move and turn, and collisions too when the archetype also includes <see cref="Collider"/>. Without a collider it passes
/// through everything and no ray or range query finds it. An archetype includes exactly one of <see cref="RigidBody"/>, <see cref="Particle"/> and
/// <see cref="ImmovableBody"/>. Each of its entities can be taken out of the physics with the <see cref="Held"/> tag.
/// </summary>
[ComponentGroup]
[WithComponent(typeof(PositionComponent), typeof(RotationComponent), typeof(LinearVelocityComponent), typeof(AngularVelocityComponent), typeof(MassComponent),
    typeof(InertiaComponent), typeof(DragComponent), typeof(WrenchComponent))]
[WithTag(typeof(Held))]
public struct RigidBody;

/// <summary>
/// What a <see cref="RigidBody"/> needs to collide and to be found by ray and range queries: a shape, and which bodies it meets. The step finds the bodies to
/// search by these components, so a body without them costs only its motion.
/// </summary>
[ComponentGroup]
[WithComponent(typeof(ShapeComponent), typeof(CollisionFilterComponent))]
public struct Collider;

/// <summary>
/// A point mass with a sphere around it and no rotation, moved along its velocity each tick. It coasts: only a collision or game code changes its velocity.
/// It collides when the archetype also includes <see cref="ParticleCollider"/>; without that it flies through everything.
/// </summary>
[ComponentGroup]
[WithComponent(typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(MassComponent), typeof(ParticleComponent))]
public struct Particle;

/// <summary>
/// What a <see cref="Particle"/> needs to collide: which bodies it meets. Its sphere and surface are in <see cref="ParticleComponent"/>. The step casts only
/// the particles that have it, as rays along their paths.
/// </summary>
[ComponentGroup]
[WithComponent(typeof(CollisionFilterComponent))]
[WithTag(typeof(Interceptor))]
public struct ParticleCollider;

/// <summary>A body that never moves: it collides as an infinite mass, and the step never writes it. It always has a <see cref="Collider"/>.</summary>
[ComponentGroup]
[WithComponent(typeof(PositionComponent), typeof(RotationComponent))]
[WithGroup(typeof(Collider))]
public struct ImmovableBody;
