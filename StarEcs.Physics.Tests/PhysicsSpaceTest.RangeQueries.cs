using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Public range queries over bodies and over the particles the interceptor phase indexed.</summary>
public partial class PhysicsSpaceTest
{
    private static RangeQuery RangeAt(Vector3D centre, float radius, uint mask = TestBodies.AllLayers, uint group = 0) => new(centre.X, centre.Y, centre.Z, radius, mask, group);

    /// <summary>The entities and distances of a query's hits, keyed by entity: hits come in index order, which tests do not depend on.</summary>
    private static Dictionary<Entity, float> Found(ReadOnlySpan<RangeHit> hits, int count)
    {
        Assert.IsLessThanOrEqualTo(hits.Length, count, "the buffer held every hit");
        var found = new Dictionary<Entity, float>();
        foreach (RangeHit hit in hits[..count]) found.Add(hit.Entity, hit.Distance);
        return found;
    }

    [TestClass]
    public class RangeQueries
    {
        [TestMethod]
        public void QueryRange_EachPrimitiveKind_FindsTheBodyAtItsDistanceAndNotBeyondIt()
        {
            using WorldLifetime<RangeKindsWorld> world = Ecs.CreateWorld<RangeKindsWorld>();
            var space = new PhysicsSpace();
            Entity<RangeKindsWorld> sphere = TestBodies.Rock<RangeKindsWorld>(space.Shapes.Sphere(2), layers: 1);
            Entity<RangeKindsWorld> capsule = TestBodies.Rock<RangeKindsWorld>(space.Shapes.Capsule(Vector3.UnitZ, 3, 1), new Vector3D(100, 0, 0), layers: 2);
            Entity<RangeKindsWorld> box = TestBodies.Rock<RangeKindsWorld>(space.Shapes.Box(Vector3.One), new Vector3D(200, 0, 0), layers: 4);
            Entity<RangeKindsWorld> hull = TestBodies.Rock<RangeKindsWorld>(space.Shapes.Hull(TestHulls.BoxCorners(Vector3.One)), new Vector3D(300, 0, 0), layers: 8);
            Entity<RangeKindsWorld> tube = TestBodies.Rock<RangeKindsWorld>(space.Shapes.Register(new ShapeDefinition(TestHulls.Tube(4, 5, 10, 12, 30), 0, 0)), new Vector3D(400, 0, 0),
                layers: 16);
            space.StepBodies<RangeKindsWorld>(0.1);
            var cases = new (Entity Body, uint Layer, Vector3D Centre, float Distance)[]
            {
                (sphere, 1, new Vector3D(5, 0, 0), 3), (capsule, 2, new Vector3D(100, 4, 2), 3), (box, 4, new Vector3D(203, 3, 0), MathF.Sqrt(8)),
                (hull, 8, new Vector3D(303, 3, 0), MathF.Sqrt(8)), (tube, 16, new Vector3D(400, 0, 3), 10 / MathF.Sqrt(2)),
            };

            Span<RangeHit> hits = stackalloc RangeHit[4];
            foreach ((Entity body, uint layer, Vector3D centre, float distance) in cases)
            {
                Assert.AreEqual(1, space.QueryRange(RangeAt(centre, distance + 0.01f, layer), hits), $"{body}");
                Assert.AreEqual(body, hits[0].Entity);
                Assert.AreEqual(distance, hits[0].Distance, 1e-4f, $"{body}");
                Assert.AreEqual(0, space.QueryRange(RangeAt(centre, distance - 0.01f, layer), hits), $"{body} just out of range");
            }
        }

        [TestMethod]
        public void QueryRange_PointQueryAndCentreInsideACompound_FindTheBodyAtDistanceZero()
        {
            using WorldLifetime<PointWorld> world = Ecs.CreateWorld<PointWorld>();
            var space = new PhysicsSpace();
            int compound = space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1), Primitive.Box(new Vector3(0, 5, 0), Quaternion.Identity, Vector3.One) }, 0, 0));
            Entity<PointWorld> body = TestBodies.Rock<PointWorld>(compound);
            space.StepBodies<PointWorld>(0.1);
            Span<RangeHit> hits = stackalloc RangeHit[4];

            Assert.AreEqual(1, space.QueryRange(RangeAt(new Vector3D(0.3, 5.5, 0.2), 0), hits), "a point inside the far primitive");
            Assert.AreEqual((Entity)body, hits[0].Entity);
            Assert.AreEqual(0f, hits[0].Distance);
            Assert.AreEqual(1, space.QueryRange(RangeAt(new Vector3D(0.3, 5.5, 0.2), 10), hits), "a centre inside, with a radius");
            Assert.AreEqual(0f, hits[0].Distance);
            Assert.AreEqual(0, space.QueryRange(RangeAt(new Vector3D(0, 2.5, 0), 0), hits), "a point between the primitives");
        }

        [TestMethod]
        public void QueryRange_LongCapsuleAndLongBox_AreFoundByTheirHullNotTheirBoundingSphere()
        {
            using WorldLifetime<LongBodyWorld> world = Ecs.CreateWorld<LongBodyWorld>();
            var space = new PhysicsSpace();
            Entity<LongBodyWorld>[] bodies =
            [
                TestBodies.Rock<LongBodyWorld>(space.Shapes.Capsule(Vector3.UnitX, 50, 1)),
                TestBodies.Rock<LongBodyWorld>(space.Shapes.Box(new Vector3(51, 1, 1)), new Vector3D(0, 0, 1000)),
            ];
            space.StepBodies<LongBodyWorld>(0.1);
            Span<RangeHit> hits = stackalloc RangeHit[4];

            foreach (Entity<LongBodyWorld> body in bodies)
            {
                Vector3D at = body.Position();
                Assert.AreEqual(1, space.QueryRange(RangeAt(at + new Vector3(45, 3, 0), 5), hits), "the hull 2 m away, the origin 45 m away");
                Assert.AreEqual(2f, hits[0].Distance, 1e-3f);
                Assert.AreEqual(0, space.QueryRange(RangeAt(at + new Vector3(0, 30, 0), 25), hits), "inside the bounding sphere, 29 m from the hull");
            }
        }

        [TestMethod]
        public void QueryRange_BodiesOutsideItsMaskInItsGroupAndDestroyed_AreNotFound()
        {
            using WorldLifetime<RangeFilterWorld> world = Ecs.CreateWorld<RangeFilterWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            TestBodies.Rock<RangeFilterWorld>(shape, new Vector3D(2, 0, 0), layers: 2);
            TestBodies.Rock<RangeFilterWorld>(shape, new Vector3D(-2, 0, 0), layers: 1, group: 7);
            Entity<RangeFilterWorld> gone = TestBodies.Rock<RangeFilterWorld>(shape, new Vector3D(0, 2, 0), layers: 1);
            Entity<RangeFilterWorld> kept = TestBodies.Rock<RangeFilterWorld>(shape, new Vector3D(0, -2, 0), layers: 1);
            TestBodies.Bullet<RangeFilterWorld>(new Vector3D(0, 0, 2), radius: 1, layers: 1);
            space.StepBodies<RangeFilterWorld>(0.1);
            Ecs.Destroy(gone);
            Span<RangeHit> hits = stackalloc RangeHit[8];

            int count = space.QueryRange(RangeAt(default, 5, mask: 1, group: 7), hits);

            Assert.AreSequenceEqual(new[] { (Entity)kept }, Found(hits, count).Keys.ToArray(), SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void QueryRange_BufferSmallerThanTheHits_FillsItWritesNothingPastItAndReturnsTheFullCount()
        {
            using WorldLifetime<SmallBufferWorld> world = Ecs.CreateWorld<SmallBufferWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            var bodies = new HashSet<Entity>();
            for (int index = 0; index < 5; index++) bodies.Add(TestBodies.Rock<SmallBufferWorld>(shape, new Vector3D(index * 3, 0, 0)));
            space.StepBodies<SmallBufferWorld>(0.1);
            var sentinel = new RangeHit { Distance = -1 };
            RangeHit[] buffer = [.. Enumerable.Repeat(sentinel, 6)];

            Assert.AreEqual(5, space.QueryRange(RangeAt(new Vector3D(6, 0, 0), 20), buffer.AsSpan(0, 2)));
            Assert.IsTrue(bodies.Contains(buffer[0].Entity) && bodies.Contains(buffer[1].Entity) && buffer[0].Entity != buffer[1].Entity);
            Assert.AreSequenceEqual(Enumerable.Repeat(sentinel, 4).ToArray(), buffer[2..], "nothing past the span");
            Assert.AreEqual(5, space.QueryRange(RangeAt(new Vector3D(6, 0, 0), 20), Span<RangeHit>.Empty), "an empty buffer still counts");
        }

        [TestMethod]
        public void QueryRange_TheSameQueryTwice_GivesTheSameOrder()
        {
            using WorldLifetime<OrderWorld> world = Ecs.CreateWorld<OrderWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            for (int index = 0; index < 40; index++) TestBodies.Rock<OrderWorld>(shape, new Vector3D(index % 7 * 3, index / 7 * 3, 0));
            space.StepBodies<OrderWorld>(0.1);
            var first = new RangeHit[64];
            var second = new RangeHit[64];

            int count = space.QueryRange(RangeAt(new Vector3D(9, 9, 0), 12), first);

            Assert.AreEqual(count, space.QueryRange(RangeAt(new Vector3D(9, 9, 0), 12), second));
            Assert.AreSequenceEqual(first, second);
        }

        [TestMethod]
        public void QueryRange_BeforeTheFirstStepBodiesOrWithAnInvalidQuery_Throws()
        {
            using WorldLifetime<InvalidRangeWorld> world = Ecs.CreateWorld<InvalidRangeWorld>();
            var space = new PhysicsSpace();
            Entity<InvalidRangeWorld> far = TestBodies.Rock<InvalidRangeWorld>(space.Shapes.Sphere(1), new Vector3D(1e9, -1e9, 1e9));
            RangeQuery good = RangeAt(default, 1);
            Assert.Contains("StepBodies", Assert.ThrowsExactly<InvalidOperationException>(() => space.QueryRange(good, Span<RangeHit>.Empty)).Message);

            space.StepBodies<InvalidRangeWorld>(0.1);
            RangeQuery[] invalid =
            [
                good with { CentreX = double.NaN },
                good with { CentreZ = double.NegativeInfinity },
                good with { Radius = -0.1f },
                good with { Radius = float.NaN },
                good with { Radius = float.PositiveInfinity },
            ];
            foreach (RangeQuery query in invalid) Assert.ThrowsExactly<ArgumentException>(() => space.QueryRange(query, Span<RangeHit>.Empty), $"{query}");

            var hits = new RangeHit[2];
            Assert.AreEqual(1, space.QueryRange(good with { Radius = float.MaxValue }, hits), "the largest radius finds a body 1.7e9 m away");
            Assert.AreEqual((Entity)far, hits[0].Entity);
        }

        [TestMethod]
        public void QueryRange_BodiesPastSquaredFloatLimit_StillFindsThem()
        {
            using WorldLifetime<ExtremeRangeWorld> world = Ecs.CreateWorld<ExtremeRangeWorld>();
            var space = new PhysicsSpace();
            int sphere = space.Shapes.Sphere(1);
            Entity<ExtremeRangeWorld> mid = TestBodies.Rock<ExtremeRangeWorld>(sphere, new Vector3D(1.5e19, 1.5e19, 0), layers: 1);
            Entity<ExtremeRangeWorld> max = TestBodies.Rock<ExtremeRangeWorld>(sphere, new Vector3D(1.5e38, 1.5e38, 1.5e38), layers: 2);
            space.StepBodies<ExtremeRangeWorld>(0.1);
            var hits = new RangeHit[2];

            Assert.AreEqual(1, space.QueryRange(RangeAt(default, 3e19f, mask: 1), hits));
            Assert.AreEqual((Entity)mid, hits[0].Entity);
            Assert.AreEqual(MathF.Sqrt(2) * 1.5e19f, hits[0].Distance, 1e13f);

            Assert.AreEqual(1, space.QueryRange(RangeAt(default, float.MaxValue, mask: 2), hits));
            Assert.AreEqual((Entity)max, hits[0].Entity);
            Assert.AreEqual(MathF.Sqrt(3) * 1.5e38f, hits[0].Distance, 1e32f);
        }

        private readonly struct RangeKindsWorld : IWorld;

        private readonly struct PointWorld : IWorld;

        private readonly struct LongBodyWorld : IWorld;

        private readonly struct RangeFilterWorld : IWorld;

        private readonly struct SmallBufferWorld : IWorld;

        private readonly struct OrderWorld : IWorld;

        private readonly struct InvalidRangeWorld : IWorld;

        private readonly struct ExtremeRangeWorld : IWorld;
    }

    [TestClass]
    public class ParticleRangeQueries
    {
        [TestMethod]
        public void QueryParticleRange_OutsideTheInterceptorWindow_ThrowsSayingWhenItMayBeCalled()
        {
            using WorldLifetime<WindowWorld> world = Ecs.CreateWorld<WindowWorld>();
            var space = new PhysicsSpace();
            TestBodies.Bullet<WindowWorld>(radius: 1);
            TestBodies.Bullet<WindowWorld>(new Vector3D(-10, 0, 0), interceptor: true);
            RangeQuery query = RangeAt(default, 5);

            AssertOutsideWindow(space, query, "before any step");
            space.StepBodies<WindowWorld>(0.1);
            AssertOutsideWindow(space, query, "after StepBodies");
            space.StepInterceptors<WindowWorld>();
            Assert.AreEqual(1, space.QueryParticleRange(query, Span<RangeHit>.Empty));
            space.StepParticles<WindowWorld>();
            AssertOutsideWindow(space, query, "after StepParticles");
        }

        private static void AssertOutsideWindow(PhysicsSpace space, RangeQuery query, string what) =>
            Assert.Contains("between StepInterceptors and StepParticles",
Assert.ThrowsExactly<InvalidOperationException>(() => space.QueryParticleRange(query, Span<RangeHit>.Empty), what).Message, what);

        [TestMethod]
        public void QueryParticleRange_InTheWindow_SeesExactlyTheIndexedTargetsWhereTheyStood()
        {
            using WorldLifetime<IndexedTargetsWorld> world = Ecs.CreateWorld<IndexedTargetsWorld>();
            var space = new PhysicsSpace();
            Entity<IndexedTargetsWorld> reachable = TestBodies.Bullet<IndexedTargetsWorld>(velocity: new Vector3(0, 1000, 0), radius: 0.5f, layers: 2);
            TestBodies.Bullet<IndexedTargetsWorld>(new Vector3D(2, 0, 0), radius: 0.5f, layers: 4);
            TestBodies.Bullet<IndexedTargetsWorld>(new Vector3D(-2, 0, 0), mask: 2, interceptor: true);
            TestBodies.Rock<IndexedTargetsWorld>(space.Shapes.Sphere(1), new Vector3D(0, 0, 3));
            space.StepBodies<IndexedTargetsWorld>(0.1);
            space.StepInterceptors<IndexedTargetsWorld>();
            Span<RangeHit> hits = stackalloc RangeHit[8];

            int count = space.QueryParticleRange(RangeAt(default, 10), hits);

            Dictionary<Entity, float> found = Found(hits, count);
            Assert.AreSequenceEqual(new[] { (Entity)reachable }, found.Keys.ToArray(), SequenceOrder.InAnyOrder,
                "not the particle on a layer no interceptor's mask covers, not the interceptor, not the rock");
            Assert.AreEqual(0f, found[reachable], "where it stood when the phase began, not where it is going");
        }

        [TestMethod]
        public void QueryParticleRange_MaskGroupAndATargetDestroyedSinceThePhase_LeaveThemOut()
        {
            using WorldLifetime<TargetFilterQueryWorld> world = Ecs.CreateWorld<TargetFilterQueryWorld>();
            var space = new PhysicsSpace();
            TestBodies.Bullet<TargetFilterQueryWorld>(new Vector3D(2, 0, 0), radius: 0.5f, layers: 2);
            TestBodies.Bullet<TargetFilterQueryWorld>(new Vector3D(-2, 0, 0), radius: 0.5f, layers: 1, group: 7);
            Entity<TargetFilterQueryWorld> gone = TestBodies.Bullet<TargetFilterQueryWorld>(new Vector3D(0, 2, 0), radius: 0.5f, layers: 1);
            Entity<TargetFilterQueryWorld> kept = TestBodies.Bullet<TargetFilterQueryWorld>(new Vector3D(0, -2, 0), radius: 0.5f, layers: 1);
            TestBodies.Bullet<TargetFilterQueryWorld>(new Vector3D(0, 0, 100), interceptor: true);
            space.StepBodies<TargetFilterQueryWorld>(0.1);
            space.StepInterceptors<TargetFilterQueryWorld>();
            Ecs.Destroy(gone);
            Span<RangeHit> hits = stackalloc RangeHit[8];

            int count = space.QueryParticleRange(RangeAt(default, 5, mask: 1, group: 7), hits);

            Assert.AreSequenceEqual(new[] { (Entity)kept }, Found(hits, count).Keys.ToArray(), SequenceOrder.InAnyOrder);
            Assert.AreEqual(1, count);
            Assert.AreEqual(3, space.QueryParticleRange(RangeAt(default, 5), hits[..1]), "unfiltered, into a buffer too small, it still counts every live hit");
        }

        [TestMethod]
        public void QueryParticleRange_NoInterceptorInTheWorld_FindsNothingWithoutThrowing()
        {
            using WorldLifetime<NoInterceptorWorld> world = Ecs.CreateWorld<NoInterceptorWorld>();
            var space = new PhysicsSpace();
            TestBodies.Bullet<NoInterceptorWorld>(radius: 1);
            space.StepBodies<NoInterceptorWorld>(0.1);
            space.StepInterceptors<NoInterceptorWorld>();

            Assert.AreEqual(0, space.QueryParticleRange(RangeAt(default, 5), stackalloc RangeHit[4]));
        }

        private readonly struct WindowWorld : IWorld;

        private readonly struct IndexedTargetsWorld : IWorld;

        private readonly struct TargetFilterQueryWorld : IWorld;

        private readonly struct NoInterceptorWorld : IWorld;
    }
}
