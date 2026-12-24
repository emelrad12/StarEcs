namespace StarEcs.Physics.MotionFixtures;

/// <summary>A world of bodies that only move.</summary>
public struct MotionOnlyWorld : IWorld;

/// <summary>A rigid body, in a schema where nothing has a collider.</summary>
[WithGroup(typeof(RigidBody))]
public struct MotionOnlyShip : IArchetype;

/// <summary>A particle, in a schema where nothing has a collider.</summary>
[WithGroup(typeof(Particle))]
public struct MotionOnlyBullet : IArchetype;
