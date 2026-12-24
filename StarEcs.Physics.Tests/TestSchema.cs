namespace StarEcs.Physics.Tests;

/// <summary>A rigid body that collides: a ship, a crate, anything forces move.</summary>
[WithGroup(typeof(RigidBody), typeof(Collider))]
public struct TestShip : IArchetype;

/// <summary>A second rigid-body archetype with a component of its own, so the step's queries are seen to span archetypes.</summary>
[WithGroup(typeof(RigidBody), typeof(Collider)), WithComponent(typeof(TestCargo))]
public struct TestCrate : IArchetype;

/// <summary>A rigid body without a collider: forces move it, and it passes through everything.</summary>
[WithGroup(typeof(RigidBody))]
public struct TestDrifter : IArchetype;

[Component]
public struct TestCargo
{
    public int Units;
}

/// <summary>An immovable body: an asteroid or a station that nothing moves.</summary>
[WithGroup(typeof(ImmovableBody))]
public struct TestRock : IArchetype;

/// <summary>A particle that collides: a projectile, or with the <see cref="Interceptor"/> tag an interceptor.</summary>
[WithGroup(typeof(Particle), typeof(ParticleCollider))]
public struct TestBullet : IArchetype;

/// <summary>A particle without a collider: it flies straight through everything.</summary>
[WithGroup(typeof(Particle))]
public struct TestSpark : IArchetype;

/// <summary>No body: it only keeps a filter, as a sensor may for its ray casts. The step must leave it alone.</summary>
[WithComponent(typeof(CollisionFilterComponent))]
public struct TestSensor : IArchetype;

/// <summary>No body: it only keeps a shape id, as a blueprint may for the bodies it stands for. It has no position, so the step must leave it alone.</summary>
[WithComponent(typeof(ShapeComponent))]
public struct TestBlueprint : IArchetype;
