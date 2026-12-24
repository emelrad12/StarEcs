using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Public ray casts.</summary>
public partial class PhysicsSpaceTest
{
    private static Ray RayAlong(Vector3D origin, Vector3 direction, float length, float radius = 0, uint mask = TestBodies.AllLayers, uint group = 0) =>
        new(origin.X, origin.Y, origin.Z, direction, length, radius, mask, group);

    [TestClass]
    public class RayCasts
    {
        [TestMethod]
        public void RayCast_EachPrimitiveKindWithAndWithoutRadius_ReturnsTheDistancePointAndNormalOfTheHit()
        {
            foreach (string kind in new[] { "sphere", "capsule", "box", "hull" })
            foreach (float radius in new[] { 0f, 0.5f })
            {
                string what = $"{kind}, radius {radius}";
                using WorldLifetime<KindsWorld> world = Ecs.CreateWorld<KindsWorld>();
                var space = new PhysicsSpace();
                Entity<KindsWorld> rock = TestBodies.Rock<KindsWorld>(kind switch
                {
                    "sphere" => space.Shapes.Sphere(2),
                    "capsule" => space.Shapes.Capsule(Vector3.UnitZ, 3, 2),
                    "hull" => space.Shapes.Hull(TestHulls.BoxCorners(new Vector3(2))),
                    _ => space.Shapes.Box(new Vector3(2)),
                });
                space.StepBodies<KindsWorld>(0.1);

                Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(-10, 0.3, 0.2), Vector3.UnitX, 20, radius), out RayHit hit), what);

                // Where the ray's centre line is when the ball touches, and the surface point and outward normal there.
                (float centreX, Vector3 point, Vector3 normal) = kind switch
                {
                    "sphere" => Round(new Vector3(0, 0.3f, 0.2f), 2, radius),
                    "capsule" => Round(new Vector3(0, 0.3f, 0), 2, radius),
                    _ => (-2 - radius, new Vector3(-2, 0.3f, 0.2f), -Vector3.UnitX),
                };
                Assert.AreEqual((Entity)rock, hit.Entity, what);
                Assert.AreEqual(centreX + 10, hit.Distance, 0.011f, $"{what}: distance");
                TestPrimitives.AreNear(point, new Vector3((float)hit.PointX, (float)hit.PointY, (float)hit.PointZ), 0.02f, $"{what}: point");
                TestPrimitives.AreNear(normal, new Vector3(hit.NormalX, hit.NormalY, hit.NormalZ), 2e-3f, $"{what}: normal facing the ray");
            }
        }

        /// <summary>
        /// A ray along X whose centre line passes <paramref name="square"/> (with X zero) from a round surface of <paramref name="surface"/> about the Z axis
        /// or the origin, grown by the ray's <paramref name="radius"/>.
        /// </summary>
        private static (float, Vector3, Vector3) Round(Vector3 square, float surface, float radius)
        {
            float reach = surface + radius;
            float centreX = -MathF.Sqrt(reach * reach - square.LengthSquared());
            Vector3 normal = Vector3.Normalize(new Vector3(centreX, square.Y, square.Z));
            var onRay = new Vector3(centreX, 0.3f, 0.2f);
            return (centreX, onRay - normal * radius, normal);
        }

        [TestMethod]
        public void RayCast_NothingWithinItsLength_ReturnsFalse()
        {
            using WorldLifetime<ShortWorld> world = Ecs.CreateWorld<ShortWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<ShortWorld>(space.Shapes.Sphere(2));
            space.StepBodies<ShortWorld>(0.1);

            Assert.IsFalse(space.RayCast(RayAlong(new Vector3D(-10, 0, 0), Vector3.UnitX, 7.9f), out RayHit hit));
            Assert.AreEqual(default, hit);
            Assert.IsFalse(space.RayCast(RayAlong(new Vector3D(-10, 2.1, 0), Vector3.UnitX, 20), out _), "passing beside it");
            Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(-10, 0, 0), Vector3.UnitX, 8.1f), out _));
        }

        [TestMethod]
        public void RayCast_BodiesOutsideItsMaskInItsGroupParticlesAndDestroyedBodies_AreNotSeen()
        {
            using WorldLifetime<UnseenWorld> world = Ecs.CreateWorld<UnseenWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            TestBodies.Rock<UnseenWorld>(shape, new Vector3D(2, 0, 0), layers: 2);
            TestBodies.Rock<UnseenWorld>(shape, new Vector3D(5, 0, 0), layers: 1, group: 7);
            TestBodies.Bullet<UnseenWorld>(new Vector3D(8, 0, 0), radius: 1);
            Entity<UnseenWorld> gone = TestBodies.Rock<UnseenWorld>(shape, new Vector3D(11, 0, 0), layers: 1);
            Entity<UnseenWorld> last = TestBodies.Rock<UnseenWorld>(shape, new Vector3D(14, 0, 0), layers: 1);
            space.StepBodies<UnseenWorld>(0.1);
            Ecs.Destroy(gone);

            Assert.IsTrue(space.RayCast(RayAlong(default, Vector3.UnitX, 20, mask: 1, group: 7), out RayHit hit));

            Assert.AreEqual((Entity)last, hit.Entity, "past the masked, grouped, particle and destroyed ones");
            Assert.AreEqual(13, hit.Distance, 0.011f);
        }

        [TestMethod]
        public void RayCast_BeforeTheFirstStepBodiesOrWithAnInvalidRay_Throws()
        {
            using WorldLifetime<InvalidRayWorld> world = Ecs.CreateWorld<InvalidRayWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<InvalidRayWorld>(space.Shapes.Sphere(1));
            Ray good = RayAlong(default, Vector3.UnitX, 10);
            Assert.Contains("StepBodies", Assert.ThrowsExactly<InvalidOperationException>(() => space.RayCast(good, out _)).Message);

            space.StepBodies<InvalidRayWorld>(0.1);
            Ray[] invalid =
            [
                good with { Direction = new Vector3(1, 1, 0) },
                good with { Direction = Vector3.Zero },
                good with { OriginX = double.NaN },
                good with { OriginY = double.PositiveInfinity },
                good with { Length = -1 },
                good with { Length = float.NaN },
                good with { Length = float.PositiveInfinity },
                good with { Radius = -0.1f },
                good with { Radius = float.NaN },
                good with { Radius = float.PositiveInfinity },
            ];
            foreach (Ray ray in invalid) Assert.ThrowsExactly<ArgumentException>(() => space.RayCast(ray, out _), $"{ray}");
        }

        [TestMethod]
        public void RayCast_LongerThanTheMaximumLength_ThrowsAndAtTheMaximumStillHits()
        {
            // Past about 1.8e19 m the squared length of a float path is infinite, and the cast would miss a body right in front of it.
            using WorldLifetime<LongRayWorld> world = Ecs.CreateWorld<LongRayWorld>();
            var space = new PhysicsSpace();
            Entity<LongRayWorld> rock = TestBodies.Rock<LongRayWorld>(space.Shapes.Sphere(1e5f), new Vector3D(5e11, 0, 0));
            space.StepBodies<LongRayWorld>(0.1);

            Assert.IsTrue(space.RayCast(RayAlong(default, Vector3.UnitX, PhysicsSpace.MaxRayLength), out RayHit hit));
            Assert.AreEqual((Entity)rock, hit.Entity);
            Assert.AreEqual(5e11f - 1e5f, hit.Distance, 3e5f, "within the stop tolerance at that reach, 4e-7 of it");
            foreach (float length in new[] { PhysicsSpace.MaxRayLength * 1.001f, 2e19f })
                Assert.Contains("MaxRayLength",
Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => space.RayCast(RayAlong(default, Vector3.UnitX, length), out _)).Message);
        }

        [TestMethod]
        public void RayCast_TwoBodiesAtTheSameDistance_AlwaysGivesTheOneWithTheLowerEntry()
        {
            using WorldLifetime<TiedRayWorld> world = Ecs.CreateWorld<TiedRayWorld>();
            var space = new PhysicsSpace();
            int box = space.Shapes.Box(Vector3.One);
            TestBodies.Rock<TiedRayWorld>(box, new Vector3D(5, 1, 0));
            TestBodies.Rock<TiedRayWorld>(box, new Vector3D(5, -1, 0));

            for (int tick = 0; tick < 3; tick++)
            {
                space.StepBodies<TiedRayWorld>(0.1);
                Entity first = space.Bodies[0].Entity;
                for (int cast = 0; cast < 20; cast++)
                {
                    Assert.IsTrue(space.RayCast(RayAlong(default, Vector3.UnitX, 10), out RayHit hit));
                    Assert.AreEqual(4f, hit.Distance, 0.011f);
                    Assert.AreEqual(first, hit.Entity, "the faces meet the ray together at their shared edge");
                }

                space.StepInterceptors<TiedRayWorld>();
                space.StepParticles<TiedRayWorld>();
            }
        }

        private readonly struct KindsWorld : IWorld;

        private readonly struct ShortWorld : IWorld;

        private readonly struct UnseenWorld : IWorld;

        private readonly struct InvalidRayWorld : IWorld;

        private readonly struct LongRayWorld : IWorld;

        private readonly struct TiedRayWorld : IWorld;
    }

    [TestClass]
    public class QueriesAfterTheStep
    {
        [TestMethod]
        public void RayCastAndQueryRange_AfterContactsPushOutsAndStops_SeeEachBodyWhereTheEcsHasIt()
        {
            using WorldLifetime<AfterStepWorld> world = Ecs.CreateWorld<AfterStepWorld>();
            var space = new PhysicsSpace();
            int ball = space.Shapes.Sphere(1, restitution: 1), wall = space.Shapes.Box(new Vector3(1, 10, 10));
            // A ball that bounces off a wall; a ball pushed out of a rock it overlaps; two balls that bounce off their own walls and stop where they meet, one
            // on its own second leg and the other as the body it met. Each scene is a kilometre apart, with its own layer for the probes.
            Entity<AfterStepWorld> rebound = TestBodies.Ship<AfterStepWorld>(ball, new Vector3D(-4, 0, 0), new Vector3(100, 0, 0), layers: 1);
            TestBodies.Rock<AfterStepWorld>(wall, layers: 16);
            Entity<AfterStepWorld> pushed = TestBodies.Ship<AfterStepWorld>(ball, new Vector3D(0.5, 1000, 0), layers: 2);
            Entity<AfterStepWorld> rock = TestBodies.Rock<AfterStepWorld>(ball, new Vector3D(2, 1000, 0), layers: 32);
            TestBodies.Rock<AfterStepWorld>(wall, new Vector3D(-4, 2000, 0), layers: 16);
            TestBodies.Rock<AfterStepWorld>(wall, new Vector3D(4, 2000, 0), layers: 16);
            Entity<AfterStepWorld> left = TestBodies.Ship<AfterStepWorld>(ball, new Vector3D(-1.5, 2000, 0), new Vector3(-100, 0, 0), layers: 4);
            Entity<AfterStepWorld> right = TestBodies.Ship<AfterStepWorld>(ball, new Vector3D(1.5, 2000, 0), new Vector3(100, 0, 0), layers: 8);
            var probes = new (Entity<AfterStepWorld> Body, uint Layer, string What)[]
            {
                (rebound, 1, "bounced"), (pushed, 2, "pushed out"), (rock, 32, "immovable"), (left, 4, "one of two stopped where their second legs met"), (right, 8, "the other of the two"),
            };

            space.StepBodies<AfterStepWorld>(0.1);

            Assert.AreEqual(-10, rebound.Position().X, 0.011, "the bounce happened");
            Assert.AreEqual(0, pushed.Position().X, 1e-4, "the push happened");
            Assert.AreEqual(-1, left.Position().X, 0.011, "the stop happened");
            Assert.AreEqual(1, right.Position().X, 0.011, "the other stop happened");
            float[] afterBodies = Probe(space, probes);
            space.StepInterceptors<AfterStepWorld>();
            Assert.AreSequenceEqual(afterBodies, Probe(space, probes), "the same after the interceptor phase");
            space.StepParticles<AfterStepWorld>();
            Assert.AreSequenceEqual(afterBodies, Probe(space, probes), "the same after the particle phase");
        }

        /// <summary>For each body: a ray straight down onto it from 50 m above where the ECS has it, and a point query at that place.</summary>
        private static float[] Probe(PhysicsSpace space, (Entity<AfterStepWorld> Body, uint Layer, string What)[] probes)
        {
            var distances = new List<float>();
            Span<RangeHit> hits = stackalloc RangeHit[4];
            foreach ((Entity<AfterStepWorld> body, uint layer, string what) in probes)
            {
                Vector3D at = body.Position();
                Assert.IsTrue(space.RayCast(RayAlong(at + new Vector3(0, 50, 0), -Vector3.UnitY, 100, mask: layer), out RayHit hit), what);
                Assert.AreEqual((Entity)body, hit.Entity, what);
                Assert.AreEqual(49f, hit.Distance, 0.011f, $"{what}: the ray finds it where the ECS has it");
                Assert.AreEqual(at.X, hit.PointX, 1e-3, what);
                Assert.AreEqual(1, space.QueryRange(new RangeQuery(at.X, at.Y, at.Z, 0, layer, 0), hits), what);
                Assert.AreEqual((Entity)body, hits[0].Entity, what);
                Assert.AreEqual(0f, hits[0].Distance, what);
                distances.Add(hit.Distance);
            }

            return [.. distances];
        }

        [TestMethod]
        public void RayCast_BodyMovedByTheGameAfterStepBodies_IsSeenWhereTheStepLeftIt()
        {
            using WorldLifetime<MovedByGameWorld> world = Ecs.CreateWorld<MovedByGameWorld>();
            var space = new PhysicsSpace();
            Entity<MovedByGameWorld> ball = TestBodies.Ship<MovedByGameWorld>(space.Shapes.Sphere(1), new Vector3D(10, 0, 0));
            space.StepBodies<MovedByGameWorld>(0.1);
            ball.Set(new PositionComponent { X = 100 });

            Assert.IsTrue(space.RayCast(RayAlong(default, Vector3.UnitX, 50), out RayHit hit));
            Assert.AreEqual(9f, hit.Distance, 0.011f);
        }

        private readonly struct AfterStepWorld : IWorld;

        private readonly struct MovedByGameWorld : IWorld;
    }
}
