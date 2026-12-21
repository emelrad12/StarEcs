using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Physics.SchemaFixtures;

namespace StarEcs.Physics.Tests;

/// <summary>An archetype includes exactly one body group (physics spec C2, criterion 2). <see cref="PhysicsTestHost"/> tries the schema fixtures.</summary>
[TestClass]
public class BodyGroupsTest
{
    [TestMethod]
    [DataRow(typeof(RigidParticle))]
    [DataRow(typeof(RigidImmovable))]
    [DataRow(typeof(ParticleImmovable))]
    public void Initialize_ArchetypeWithTwoBodyGroups_ThrowsNamingIt(Type archetype)
    {
        Exception? failure = PhysicsTestHost.TwoBodyGroupsFailure;

        Assert.IsNotNull(failure, "StarEcs accepted archetypes that include two body groups.");
        StringAssert.Contains(failure.ToString(), archetype.FullName!);
    }

    [TestMethod]
    [DataRow(typeof(TestShip), typeof(WrenchComponent))]
    [DataRow(typeof(TestCrate), typeof(TestCargo))]
    [DataRow(typeof(TestRock), typeof(ShapeComponent))]
    [DataRow(typeof(TestBullet), typeof(ParticleComponent))]
    public void GetComponents_ArchetypeWithOneBodyGroup_HasTheGroupsComponents(Type archetype, Type component) =>
        CollectionAssert.Contains(Ecs.GetComponents(archetype).ToArray(), component);
}
