using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Which query forms a schema can run: StarEcs throws exactly when a filter names something no archetype has. And which colliders are incomplete.</summary>
[TestClass]
public class SchemaSupportTest
{
    private static (Type Archetype, IReadOnlyList<Type> Components, IReadOnlyList<Type> Tags) Archetype(Type[] components, params Type[] tags) =>
        (typeof(TestArchetype), components, tags);

    [TestClass]
    public class Of
    {
        [TestMethod]
        public void Of_NoArchetypes_SupportsNoFilter() => Assert.AreEqual(new SchemaSupport(false, false, false), SchemaSupport.Of([]));

        [TestMethod]
        public void Of_OnlyImmovableBodies_HasNoLinearVelocityAndNoInterceptor()
        {
            SchemaSupport support = SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(RotationComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent)])]);

            Assert.AreEqual(new SchemaSupport(AnyLinearVelocity: false, AnyInterceptor: false, AnyCollisionFilter: true), support);
        }

        [TestMethod]
        public void Of_RigidBodiesWithoutParticles_HasLinearVelocityAndNoInterceptor()
        {
            SchemaSupport support =
                SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent)])]);

            Assert.AreEqual(new SchemaSupport(AnyLinearVelocity: true, AnyInterceptor: false, AnyCollisionFilter: true), support);
        }

        [TestMethod]
        public void Of_ParticlesDeclaredWithoutTheTag_HasLinearVelocityAndNoInterceptor()
        {
            SchemaSupport support =
                SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(ParticleComponent), typeof(CollisionFilterComponent)])]);

            Assert.AreEqual(new SchemaSupport(AnyLinearVelocity: true, AnyInterceptor: false, AnyCollisionFilter: true), support);
        }

        [TestMethod]
        public void Of_BodiesWithoutColliders_HasLinearVelocityOnly()
        {
            SchemaSupport support =
                SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(LinearVelocityComponent)]), Archetype([typeof(LinearVelocityComponent), typeof(ParticleComponent)])]);

            Assert.AreEqual(new SchemaSupport(AnyLinearVelocity: true, AnyInterceptor: false, AnyCollisionFilter: false), support);
        }

        [TestMethod]
        public void Of_InterceptorTagOnOneOfSeveralArchetypes_HasInterceptor()
        {
            SchemaSupport support = SchemaSupport.Of(
            [
                Archetype([typeof(ShapeComponent), typeof(CollisionFilterComponent)]),
                Archetype([typeof(ParticleComponent), typeof(CollisionFilterComponent)], typeof(TestOtherTag), typeof(Interceptor)),
            ]);

            Assert.AreEqual(new SchemaSupport(AnyLinearVelocity: false, AnyInterceptor: true, AnyCollisionFilter: true), support);
        }

        [TestMethod]
        public void Of_InterceptorListedAsAComponent_DoesNotCountAsTheTag() =>
            Assert.IsFalse(SchemaSupport.Of([Archetype([typeof(Interceptor)])]).AnyInterceptor);

        [TestMethod]
        [DataRow(new[] { typeof(PositionComponent), typeof(ShapeComponent) }, nameof(CollisionFilterComponent), DisplayName = "a shape without a filter")]
        [DataRow(new[] { typeof(PositionComponent), typeof(CollisionFilterComponent) }, nameof(ShapeComponent), DisplayName = "a filter without a shape")]
        [DataRow(new[] { typeof(PositionComponent), typeof(ParticleComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent) }, nameof(ParticleComponent), DisplayName = "a solid particle")]
        public void Of_IncompleteCollider_ThrowsNamingTheArchetypeAndTheComponent(Type[] components, string named)
        {
            InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => SchemaSupport.Of([Archetype(components)]));

            StringAssert.Contains(failure.Message, typeof(TestArchetype).FullName!);
            StringAssert.Contains(failure.Message, named);
        }

        [TestMethod]
        [DataRow(typeof(CollisionFilterComponent), true, DisplayName = "a filter")]
        [DataRow(typeof(ShapeComponent), false, DisplayName = "a shape")]
        public void Of_PartOfAColliderWithoutAPosition_IsNoBodyAndNoProblem(Type part, bool isFilter)
        {
            SchemaSupport support = SchemaSupport.Of([Archetype([part])]);

            Assert.AreEqual(new SchemaSupport(AnyLinearVelocity: false, AnyInterceptor: false, AnyCollisionFilter: isFilter), support);
        }

        [TestMethod]
        public void Of_SeveralIncompleteColliders_ListsEveryOne()
        {
            InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => SchemaSupport.Of(
            [
                (typeof(TestArchetype), [typeof(PositionComponent), typeof(ShapeComponent)], []),
                (typeof(TestShip), [typeof(PositionComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent)], []),
                (typeof(TestOtherArchetype), [typeof(PositionComponent), typeof(CollisionFilterComponent)], []),
            ]));

            StringAssert.Contains(failure.Message, typeof(TestArchetype).FullName!);
            StringAssert.Contains(failure.Message, typeof(TestOtherArchetype).FullName!);
            Assert.DoesNotContain(typeof(TestShip).FullName!, failure.Message);
        }

        [TestMethod]
        public void OfSchema_TestSchema_HasAll() => Assert.AreEqual(new SchemaSupport(true, true, true), SchemaSupport.OfSchema());
    }

    private struct TestOtherTag;

    // Not archetypes to StarEcs, which would add them to the test schema: only names for the failures.
    private struct TestArchetype;

    private struct TestOtherArchetype;
}
