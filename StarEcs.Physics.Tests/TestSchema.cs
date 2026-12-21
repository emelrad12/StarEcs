namespace StarEcs.Physics.Tests;

/// <summary>A rigid body: a ship, a crate, anything forces move.</summary>
[WithGroup(typeof(RigidBody))]
public struct TestShip : IArchetype;

/// <summary>A second rigid-body archetype with a component of its own, so the step's queries are seen to span archetypes.</summary>
[WithGroup(typeof(RigidBody)), WithComponent(typeof(TestCargo))]
public struct TestCrate : IArchetype;

[Component]
public struct TestCargo
{
    public int Units;
}

/// <summary>An immovable body: an asteroid or a station that nothing moves.</summary>
[WithGroup(typeof(ImmovableBody))]
public struct TestRock : IArchetype;

/// <summary>A particle: a projectile, or with the <see cref="Interceptor"/> tag an interceptor.</summary>
[WithGroup(typeof(Particle))]
public struct TestBullet : IArchetype;
