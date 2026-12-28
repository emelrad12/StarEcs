using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Which archetypes have only a part of a body or of a collider, or the <see cref="Held"/> tag where it does not belong, or not where it does.</summary>
[TestClass]
public class BodyValidationTest
{
    [TestMethod]
    [DataRow(new[] { typeof(PositionComponent), typeof(ShapeComponent) }, nameof(CollisionFilterComponent), DisplayName = "a shape without a filter")]
    [DataRow(new[] { typeof(PositionComponent), typeof(CollisionFilterComponent) }, nameof(ShapeComponent), DisplayName = "a filter without a shape")]
    [DataRow(new[] { typeof(PositionComponent), typeof(ParticleComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent) }, nameof(ParticleComponent), DisplayName = "a solid particle")]
    public void ThrowIfAnyPartial_PartOfACollider_ThrowsNamingTheArchetypeAndTheComponent(Type[] components, string named)
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]));

        Assert.Contains(typeof(TestArchetype).FullName!, failure.Message);
        Assert.Contains(named, failure.Message);
    }

    [TestMethod]
    [DataRow((object)new[] { typeof(PositionComponent), typeof(LinearVelocityComponent) }, DisplayName = "a position and a velocity of the game's own")]
    [DataRow((object)new[] { typeof(PositionComponent), typeof(RotationComponent), typeof(MassComponent) }, DisplayName = "a place with a mass")]
    [DataRow((object)new[] { typeof(CollisionFilterComponent) }, DisplayName = "a filter without a position")]
    [DataRow((object)new[] { typeof(ShapeComponent) }, DisplayName = "a shape without a position")]
    [DataRow((object)new[] { typeof(DragComponent), typeof(WrenchComponent) }, DisplayName = "drag and a wrench without a position")]
    public void ThrowIfAnyPartial_NoBody_Passes(Type[] components) => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]);

    [TestMethod]
    [DataRow(typeof(TestShip), DisplayName = "a rigid body with a collider")]
    [DataRow(typeof(TestDrifter), DisplayName = "a rigid body without a collider")]
    [DataRow(typeof(TestRock), DisplayName = "an immovable body")]
    [DataRow(typeof(TestBullet), DisplayName = "a particle with a collider")]
    [DataRow(typeof(TestSpark), DisplayName = "a particle without a collider")]
    public void ThrowIfAnyPartial_WholeBody_Passes(Type archetype) => BodyValidation.ThrowIfAnyPartial([(archetype, Declared(archetype))]);

    /// <summary>Taking a component from an archetype whose body has it leaves a body that no query of the step moves, or that nothing hits.</summary>
    [TestMethod]
    [DataRow(typeof(TestShip), typeof(RotationComponent), nameof(RigidBody))]
    [DataRow(typeof(TestShip), typeof(LinearVelocityComponent), nameof(RigidBody))]
    [DataRow(typeof(TestShip), typeof(AngularVelocityComponent), nameof(RigidBody))]
    [DataRow(typeof(TestShip), typeof(MassComponent), nameof(RigidBody))]
    [DataRow(typeof(TestShip), typeof(InertiaComponent), nameof(RigidBody))]
    [DataRow(typeof(TestShip), typeof(DragComponent), nameof(RigidBody))]
    [DataRow(typeof(TestShip), typeof(WrenchComponent), nameof(RigidBody))]
    [DataRow(typeof(TestDrifter), typeof(LinearVelocityComponent), nameof(RigidBody))]
    [DataRow(typeof(TestDrifter), typeof(DragComponent), nameof(RigidBody))]
    [DataRow(typeof(TestRock), typeof(RotationComponent), nameof(ImmovableBody))]
    [DataRow(typeof(TestBullet), typeof(LinearVelocityComponent), nameof(Particle))]
    [DataRow(typeof(TestBullet), typeof(MassComponent), nameof(Particle))]
    [DataRow(typeof(TestSpark), typeof(MassComponent), nameof(Particle))]
    public void ThrowIfAnyPartial_BodyMissingAComponent_ThrowsNamingTheComponentAndTheGroup(Type archetype, Type missing, string group)
    {
        Type[] components = [.. Declared(archetype).Where(component => component != missing)];

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]));

        Assert.Contains(typeof(TestArchetype).FullName!, failure.Message);
        Assert.Contains($"but no {missing.Name}", failure.Message);
        Assert.Contains(group, failure.Message);
    }

    [TestMethod]
    public void ThrowIfAnyPartial_ShapeAndVelocityOnly_ListsEveryMissingComponent()
    {
        Type[] components = [typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent)];

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]));

        foreach (Type missing in new[] { typeof(RotationComponent), typeof(AngularVelocityComponent), typeof(MassComponent), typeof(InertiaComponent), typeof(DragComponent), typeof(WrenchComponent) })
            Assert.Contains(missing.Name, failure.Message);
    }

    /// <summary>The step leaves only rigid bodies out, so it would move a held particle, and miscount held immovable bodies.</summary>
    [TestMethod]
    [DataRow(typeof(TestRock), DisplayName = "an immovable body")]
    [DataRow(typeof(TestBullet), DisplayName = "a particle")]
    public void ThrowIfAnyPartial_BodyThatIsNotRigidWithTheHeldTag_Throws(Type archetype)
    {
        Type[] declared = [.. Ecs.GetComponents(archetype), typeof(Held)];

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), declared)]));

        Assert.Contains(typeof(TestArchetype).FullName!, failure.Message);
        Assert.Contains(nameof(Held), failure.Message);
        Assert.Contains(nameof(RigidBody), failure.Message);
    }

    /// <summary>
    /// An archetype that lists the components of a rigid body one by one lacks the tag. Whatever reaches such a body asks whether it is held, so without this check
    /// it would be found only at the first hit.
    /// </summary>
    [TestMethod]
    [DataRow(typeof(TestShip), DisplayName = "with a collider")]
    [DataRow(typeof(TestDrifter), DisplayName = "without a collider")]
    public void ThrowIfAnyPartial_RigidBodyWithoutTheHeldTag_ThrowsNamingTheTagAndTheGroup(Type archetype)
    {
        Type[] declared = [.. Declared(archetype).Where(part => part != typeof(Held))];

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), declared)]));

        Assert.Contains(typeof(TestArchetype).FullName!, failure.Message);
        Assert.Contains(nameof(Held), failure.Message);
        Assert.Contains(nameof(RigidBody), failure.Message);
    }

    [TestMethod]
    public void ThrowIfAnyPartial_RigidBodyWithTheHeldTagOrSomethingThatIsNoBody_Passes() => BodyValidation.ThrowIfAnyPartial(
    [
        (typeof(TestArchetype), [.. Ecs.GetComponents(typeof(TestShip)), typeof(Held)]),
        (typeof(TestOtherArchetype), [typeof(CollisionFilterComponent), typeof(Held)]),
    ]);

    /// <summary>The step would move such a body twice a tick, once as each.</summary>
    [TestMethod]
    public void ThrowIfAnyPartial_RigidBodyThatIsAlsoAParticle_Throws()
    {
        Type[] components = [.. Ecs.GetComponents(typeof(TestDrifter)), typeof(ParticleComponent)];

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]));

        Assert.Contains(nameof(ParticleComponent), failure.Message);
        Assert.Contains(nameof(RigidBody), failure.Message);
    }

    [TestMethod]
    public void ThrowIfAnyPartial_SeveralPartialBodies_ListsEveryOneAndNoOther()
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => BodyValidation.ThrowIfAnyPartial(
        [
            (typeof(TestArchetype), [typeof(PositionComponent), typeof(ShapeComponent)]),
            (typeof(TestShip), Declared(typeof(TestShip))),
            (typeof(TestOtherArchetype), [typeof(PositionComponent), typeof(CollisionFilterComponent)]),
        ]));

        Assert.Contains(typeof(TestArchetype).FullName!, failure.Message);
        Assert.Contains(typeof(TestOtherArchetype).FullName!, failure.Message);
        Assert.DoesNotContain(typeof(TestShip).FullName!, failure.Message);
    }

    [TestMethod]
    public void ThrowIfSchemaHasPartial_TestSchema_Passes() => BodyValidation.ThrowIfSchemaHasPartial();

    /// <summary>The components and tags of an archetype, which is what the check is given of each.</summary>
    private static Type[] Declared(Type archetype) => [.. Ecs.GetComponents(archetype), .. Ecs.GetTags(archetype)];

    // Not archetypes to StarEcs, which would add them to the test schema: only names for the failures.
    private struct TestArchetype;

    private struct TestOtherArchetype;
}
