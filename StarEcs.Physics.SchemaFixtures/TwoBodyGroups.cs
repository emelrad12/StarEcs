namespace StarEcs.Physics.SchemaFixtures;

/// <summary>An archetype that is a rigid body and a particle at once, which the schema must reject (physics spec C2, criterion 2).</summary>
[WithGroup(typeof(RigidBody), typeof(Particle))]
public struct RigidParticle : IArchetype;

/// <summary>An archetype that is a rigid body and an immovable body at once, which the schema must reject.</summary>
[WithGroup(typeof(RigidBody), typeof(ImmovableBody))]
public struct RigidImmovable : IArchetype;

/// <summary>An archetype that is a particle and an immovable body at once, which the schema must reject.</summary>
[WithGroup(typeof(Particle), typeof(ImmovableBody))]
public struct ParticleImmovable : IArchetype;
