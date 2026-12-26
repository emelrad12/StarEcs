using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Rays without a radius against hulls of many boxes, spheres and capsules, checked against a reference in doubles.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class ExactRays
    {
        [TestMethod]
        public void RayCast_EveryKindOfRayAtHullsOfManyPieces_MatchesTheReference()
        {
            foreach ((int seed, double far) in new[] { (1, 0.0), (2, 0.0), (3, 1e9) })
            {
                using WorldLifetime<HullWorld> world = Ecs.CreateWorld<HullWorld>();
                var space = new PhysicsSpace();
                HullScene scene = HullScene.Build<HullWorld>(space, seed, far);

                foreach (HullRay kind in Enum.GetValues<HullRay>())
                {
                    int found = 0;
                    foreach (Ray ray in scene.Rays(kind, 400))
                    {
                        bool hits = space.RayCast(ray, out RayHit hit);
                        if (hits) found++;
                        // On an edge, a ray may go into one face and out of the other. Whether that counts as going in is not defined.
                        if (kind == HullRay.StartingOnAnEdge && hits && hit.Distance == 0 && RayReference.StartsAtTheSurface(space, ray, hit.Entity)) continue;
                        RayReference.AssertMatches(space, ray, hits, hit, $"seed {seed}, {kind} {ray}");
                    }

                    Assert.IsGreaterThan(kind == HullRay.WithoutLength ? 40 : 200, found, $"seed {seed}, {kind}: rays that hit something");
                }
            }
        }

        /// <summary>A ray that enters a box well away from its edges is not held up by the touching tolerance: it hits where the face is.</summary>
        [TestMethod]
        public void RayCast_ThroughTheFaceOfABox_HitsOnTheSurface()
        {
            foreach ((int seed, double far) in new[] { (1, 0.0), (2, 1e9) })
            {
                using WorldLifetime<SurfaceWorld> world = Ecs.CreateWorld<SurfaceWorld>();
                var space = new PhysicsSpace();
                HullScene scene = HullScene.Build<SurfaceWorld>(space, seed, far, onlyBoxes: true);

                int clear = 0;
                foreach (Ray ray in scene.Rays(HullRay.Aimed, 1500))
                {
                    if (RayReference.ClearSurface(space, ray) is not { } surface) continue;
                    clear++;
                    Assert.IsTrue(space.RayCast(ray, out RayHit hit), $"seed {seed}, {ray}");
                    Assert.AreEqual(surface, hit.Distance, 1e-3, $"seed {seed}, {ray}");
                    Assert.AreEqual(0, RayReference.FromSurface(space, hit), 1e-3, $"seed {seed}, {ray}: the point is on the surface");
                }

                Assert.IsGreaterThan(700, clear, $"seed {seed}: rays with a clear hit");
            }
        }

        [TestMethod]
        public void RayCast_FromInsideABox_GivesTheNearestFaceAndHalfTheDepth()
        {
            using WorldLifetime<InsideWorld> world = Ecs.CreateWorld<InsideWorld>();
            var space = new PhysicsSpace();
            Entity<InsideWorld> rock = TestBodies.Rock<InsideWorld>(space.Shapes.Box(new Vector3(4, 5, 6)), new Vector3D(100, 0, 0));
            space.StepBodies<InsideWorld>(0.1);

            Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(103, 0, 0), Vector3.UnitY, 50), out RayHit hit));

            Assert.AreEqual((Entity)rock, hit.Entity);
            Assert.AreEqual(0f, hit.Distance);
            TestPrimitives.AreNear(Vector3.UnitX, new Vector3(hit.NormalX, hit.NormalY, hit.NormalZ), 1e-6f, "out of the nearest face");
            Assert.AreEqual(103.5, hit.PointX, 1e-5, "halfway from the ray's start to the nearest face");
        }

        private readonly struct HullWorld : IWorld;

        private readonly struct SurfaceWorld : IWorld;

        private readonly struct InsideWorld : IWorld;
    }
}
