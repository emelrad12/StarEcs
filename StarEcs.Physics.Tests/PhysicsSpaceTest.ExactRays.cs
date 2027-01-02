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
            foreach ((int seed, double far, bool convex) in new[] { (1, 0.0, false), (2, 0.0, false), (3, 1e9, false), (1, 0.0, true), (2, 0.0, true), (3, 1e9, true) })
            {
                using WorldLifetime<HullWorld> world = Ecs.CreateWorld<HullWorld>();
                var space = new PhysicsSpace();
                HullScene scene = HullScene.Build<HullWorld>(space, seed, far, convex: convex);

                foreach (HullRay kind in Enum.GetValues<HullRay>())
                {
                    int found = 0;
                    // The reference is slow with convex hulls, so they get fewer rays.
                    int count = convex ? 100 : 400;
                    foreach (Ray ray in scene.Rays(kind, count))
                    {
                        bool hits = space.RayCast(ray, out RayHit hit);
                        if (hits) found++;
                        // On an edge, a ray may go into one face and out of the other. Whether that counts as going in is not defined.
                        if (kind == HullRay.StartingOnAnEdge && hits && hit.Distance == 0 && RayReference.StartsAtTheSurface(space, ray, hit.Entity)) continue;
                        if (kind == HullRay.StartingOnAnEdge && convex && RayReference.OnlyGrazesItsStart(space, ray)) continue;
                        RayReference.AssertMatches(space, ray, hits, hit, $"seed {seed}, convex {convex}, {kind} {ray}");
                    }

                    Assert.IsGreaterThan(kind == HullRay.WithoutLength ? count / 10 : count / 2, found, $"seed {seed}, convex {convex}, {kind}: rays that hit something");
                }
            }
        }

        /// <summary>A ray that enters a box or a convex hull well away from its edges is not held up by the touching tolerance: it hits where the face is.</summary>
        [TestMethod]
        public void RayCast_ThroughAFace_HitsOnTheSurface()
        {
            foreach ((int seed, double far, bool convex) in new[] { (1, 0.0, false), (2, 1e9, false), (1, 0.0, true), (2, 1e9, true) })
            {
                using WorldLifetime<SurfaceWorld> world = Ecs.CreateWorld<SurfaceWorld>();
                var space = new PhysicsSpace();
                HullScene scene = HullScene.Build<SurfaceWorld>(space, seed, far, onlyBoxes: true, convex: convex);

                int clear = 0;
                int count = convex ? 300 : 1500;
                foreach (Ray ray in scene.Rays(HullRay.Aimed, count))
                {
                    if (RayReference.ClearSurface(space, ray) is not { } surface) continue;
                    clear++;
                    Assert.IsTrue(space.RayCast(ray, out RayHit hit), $"seed {seed}, convex {convex}, {ray}");
                    Assert.AreEqual(surface, hit.Distance, 1e-3, $"seed {seed}, convex {convex}, {ray}");
                    Assert.AreEqual(0, RayReference.FromSurface(space, hit), 1e-3, $"seed {seed}, convex {convex}, {ray}: the point is on the surface");
                }

                Assert.IsGreaterThan(count * 7 / 15, clear, $"seed {seed}, convex {convex}: rays with a clear hit");
            }
        }

        [TestMethod]
        public void RayCast_FromInsideAPiece_GivesTheNearestFaceAndHalfTheDepth()
        {
            var half = new Vector3(4, 5, 6);
            foreach (Primitive piece in new[] { Primitive.Box(Vector3.Zero, Quaternion.Identity, half), TestHulls.BoxHull(Vector3.Zero, half) })
            {
                using WorldLifetime<InsideWorld> world = Ecs.CreateWorld<InsideWorld>();
                var space = new PhysicsSpace();
                Entity<InsideWorld> rock = TestBodies.Rock<InsideWorld>(space.Shapes.Register(new ShapeDefinition(new[] { piece }, 0, 0)), new Vector3D(100, 0, 0));
                space.StepBodies<InsideWorld>(0.1);

                Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(103, 0, 0), Vector3.UnitY, 50), out RayHit hit));

                Assert.AreEqual((Entity)rock, hit.Entity);
                Assert.AreEqual(0f, hit.Distance);
                TestPrimitives.AreNear(Vector3.UnitX, new Vector3(hit.NormalX, hit.NormalY, hit.NormalZ), 1e-6f, $"out of the nearest face of a {piece.Kind}");
                Assert.AreEqual(103.5, hit.PointX, 1e-5, $"halfway from the ray's start to the nearest face of a {piece.Kind}");
            }
        }

        private readonly struct HullWorld : IWorld;

        private readonly struct SurfaceWorld : IWorld;

        private readonly struct InsideWorld : IWorld;
    }
}
