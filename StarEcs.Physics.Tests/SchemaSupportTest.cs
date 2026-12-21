using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Which query forms a schema can run: StarEcs throws exactly when a filter names something no archetype has (physics spec C4).</summary>
[TestClass]
public class SchemaSupportTest
{
    private static (IReadOnlyList<Type> Components, IReadOnlyList<Type> Tags) Archetype(Type[] components, params Type[] tags) => (components, tags);

    [TestClass]
    public class Of
    {
        [TestMethod]
        public void Of_NoArchetypes_SupportsNeitherFilter() => Assert.AreEqual(new SchemaSupport(false, false), SchemaSupport.Of([]));

        [TestMethod]
        public void Of_OnlyImmovableBodies_HasNoLinearVelocityAndNoInterceptor()
        {
            SchemaSupport support = SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(RotationComponent), typeof(ShapeComponent), typeof(CollisionFilterComponent)])]);

            Assert.AreEqual(new SchemaSupport(false, false), support);
        }

        [TestMethod]
        public void Of_RigidBodiesWithoutParticles_HasLinearVelocityAndNoInterceptor()
        {
            SchemaSupport support = SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(ShapeComponent)])]);

            Assert.AreEqual(new SchemaSupport(true, false), support);
        }

        [TestMethod]
        public void Of_ParticlesDeclaredWithoutTheGroup_HasLinearVelocityAndNoInterceptor()
        {
            SchemaSupport support = SchemaSupport.Of([Archetype([typeof(PositionComponent), typeof(LinearVelocityComponent), typeof(ParticleComponent)])]);

            Assert.AreEqual(new SchemaSupport(true, false), support);
        }

        [TestMethod]
        public void Of_InterceptorTagOnOneOfSeveralArchetypes_HasInterceptor()
        {
            SchemaSupport support = SchemaSupport.Of([Archetype([typeof(ShapeComponent)]), Archetype([typeof(ParticleComponent)], typeof(TestOtherTag), typeof(Interceptor))]);

            Assert.AreEqual(new SchemaSupport(false, true), support);
        }

        [TestMethod]
        public void Of_InterceptorListedAsAComponent_DoesNotCountAsTheTag() =>
            Assert.IsFalse(SchemaSupport.Of([Archetype([typeof(Interceptor)])]).AnyInterceptor);

        [TestMethod]
        public void OfSchema_TestSchema_HasBoth() => Assert.AreEqual(new SchemaSupport(true, true), SchemaSupport.OfSchema());
    }

    private struct TestOtherTag;
}
