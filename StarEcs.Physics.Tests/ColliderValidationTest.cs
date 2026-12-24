using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Which archetypes have only a part of a collider.</summary>
[TestClass]
public class ColliderValidationTest
{
    [TestMethod]
    [DataRow(new[] { typeof(PositionComponent), typeof(ShapeComponent) }, nameof(CollisionFilterComponent), DisplayName = "a shape without a filter")]
    [DataRow(new[] { typeof(PositionComponent), typeof(CollisionFilterComponent) }, nameof(ShapeComponent), DisplayName = "a filter without a shape")]
    [DataRow(new[] { typeof(PositionComponent), typeof(ParticleComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent) }, nameof(ParticleComponent), DisplayName = "a solid particle")]
    public void ThrowIfAnyPartial_PartOfACollider_ThrowsNamingTheArchetypeAndTheComponent(Type[] components, string named)
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => ColliderValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]));

        StringAssert.Contains(failure.Message, typeof(TestArchetype).FullName!);
        StringAssert.Contains(failure.Message, named);
    }

    [TestMethod]
    [DataRow((object)new[] { typeof(PositionComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent) }, DisplayName = "a whole collider")]
    [DataRow((object)new[] { typeof(PositionComponent), typeof(ParticleComponent), typeof(CollisionFilterComponent) }, DisplayName = "a whole particle collider")]
    [DataRow((object)new[] { typeof(PositionComponent), typeof(LinearVelocityComponent) }, DisplayName = "a body without a collider")]
    [DataRow((object)new[] { typeof(PositionComponent), typeof(ParticleComponent) }, DisplayName = "a particle without a collider")]
    [DataRow((object)new[] { typeof(CollisionFilterComponent) }, DisplayName = "a filter on what is no body")]
    [DataRow((object)new[] { typeof(ShapeComponent) }, DisplayName = "a shape on what is no body")]
    public void ThrowIfAnyPartial_WholeColliderOrNoneOrNoBody_Passes(Type[] components) => ColliderValidation.ThrowIfAnyPartial([(typeof(TestArchetype), components)]);

    [TestMethod]
    public void ThrowIfAnyPartial_SeveralPartialColliders_ListsEveryOneAndNoOther()
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => ColliderValidation.ThrowIfAnyPartial(
        [
            (typeof(TestArchetype), [typeof(PositionComponent), typeof(ShapeComponent)]),
            (typeof(TestShip), [typeof(PositionComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent)]),
            (typeof(TestOtherArchetype), [typeof(PositionComponent), typeof(CollisionFilterComponent)]),
        ]));

        StringAssert.Contains(failure.Message, typeof(TestArchetype).FullName!);
        StringAssert.Contains(failure.Message, typeof(TestOtherArchetype).FullName!);
        Assert.DoesNotContain(typeof(TestShip).FullName!, failure.Message);
    }

    [TestMethod]
    public void ThrowIfSchemaHasPartial_TestSchema_Passes() => ColliderValidation.ThrowIfSchemaHasPartial();

    // Not archetypes to StarEcs, which would add them to the test schema: only names for the failures.
    private struct TestArchetype;

    private struct TestOtherArchetype;
}
