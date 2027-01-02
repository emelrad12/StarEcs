using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Batches big enough for the graphics card. Without a card these tests are inconclusive.</summary>
public partial class PhysicsSpaceTest
{
    private static void NeedCard()
    {
        if (Ecs.Accelerator is null) Assert.Inconclusive("This machine has no graphics card that traces rays.");
    }

    /// <summary>
    /// Checks that every hit of a batch is the one of a single cast, or, where they differ, one that the reference in doubles accepts: of two bodies at the same
    /// distance either may be hit. It uses all cores because the reference is slow.
    /// </summary>
    private static void AssertAllMatch(PhysicsSpace space, Ray[] rays, RayHit[] hits, string what) => Parallel.For(0, rays.Length, index =>
    {
        RayHit hit = hits[index];
        space.RayCast(rays[index], out RayHit alone);
        if (hit.Entity == alone.Entity && AreNear(hit, alone)) return;
        RayReference.AssertMatches(space, rays[index], !hit.Entity.IsNone, hit, $"{what}, ray {index}: {rays[index]}");
    });

    private static bool AreNear(in RayHit a, in RayHit b)
    {
        Vector3 apart = new Vector3D(a.PointX, a.PointY, a.PointZ) - new Vector3D(b.PointX, b.PointY, b.PointZ);
        var normals = new Vector3(a.NormalX - b.NormalX, a.NormalY - b.NormalY, a.NormalZ - b.NormalZ);
        return apart.Length() < 0.01f && normals.Length() < 1e-3f && MathF.Abs(a.Distance - b.Distance) <= 0.01f + 2 * (MathF.BitIncrement(b.Distance) - b.Distance);
    }

    [TestClass]
    public class RaysOnTheCard
    {
        [TestMethod]
        [DataRow(11, 0.0, 500f, 3000f, DisplayName = "at the origin")]
        [DataRow(12, 1e11, 500f, 3000f, DisplayName = "100 million kilometres from it")]
        [DataRow(13, 0.0, 1_900_000f, 1_500_000f, DisplayName = "over all that the card covers")]
        [DataRow(14, 0.0, 500f, 3000f, true, DisplayName = "at convex hulls")]
        [DataRow(15, 0.0, 1_900_000f, 1_500_000f, true, DisplayName = "at convex hulls over all that the card covers")]
        [DoNotParallelize]
        public void RayCast_BigBatchOfEveryKindOfRay_MatchesTheReference(int seed, double far, float spread, float reach, bool convex = false)
        {
            NeedCard();
            using WorldLifetime<CardWorld> world = Ecs.CreateWorld<CardWorld>();
            var space = new PhysicsSpace();
            HullScene scene = HullScene.Build<CardWorld>(space, seed, far, spread: spread, reach: reach, convex: convex);
            // The middle ray says where the card works from.
            Ray[] rays = [.. Enum.GetValues<HullRay>().SelectMany(kind => scene.Rays(kind, 3000))];
            rays[rays.Length / 2] = RayAlong(new Vector3D(far, 0, 0), Vector3.UnitX, 1);
            var hits = new RayHit[rays.Length];

            space.RayCast(rays, hits);

            Assert.IsNotNull(space.OnCard);
            Assert.IsGreaterThan(rays.Length / 2, rays.Count(ray => IsCovered(ray, far)), "rays that the card can cast");
            Assert.IsGreaterThan(rays.Length / 3, hits.Count(hit => !hit.Entity.IsNone), "rays that hit something");
            AssertAllMatch(space, rays, hits, $"seed {seed}");
        }

        private static bool IsCovered(Ray ray, double far)
        {
            Vector3 way = ray.Direction * ray.Length, from = new((float)(ray.OriginX - far), (float)ray.OriginY, (float)ray.OriginZ), most = Vector3.Max(Vector3.Abs(from), Vector3.Abs(from + way));
            return MathF.Max(most.X, MathF.Max(most.Y, most.Z)) < CardRays.Cover;
        }

        [TestMethod]
        public void RayCast_BatchesAroundTheSmallestForTheCard_ReachItOnlyFromThereOn()
        {
            NeedCard();
            using WorldLifetime<LimitWorld> world = Ecs.CreateWorld<LimitWorld>();
            var space = new PhysicsSpace();
            Entity<LimitWorld> rock = TestBodies.Rock<LimitWorld>(space.Shapes.Box(Vector3.One), new Vector3D(5, 0, 0));
            space.StepBodies<LimitWorld>(0.1);
            Ray[] rays = [.. Enumerable.Repeat(RayAlong(default, Vector3.UnitX, 10), CardRays.SmallestBatch)];
            var hits = new RayHit[rays.Length];

            space.RayCast(rays.AsSpan(1), hits);
            Assert.IsNull(space.OnCard);

            space.RayCast(rays, hits);
            Assert.IsNotNull(space.OnCard);
            Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)rock && hit is { Distance: 4, PointX: 4, NormalX: -1 }), hits[0].ToString());
        }

        [TestMethod]
        public void RayCast_BigBatchWithRaysForTheProcessorAmongThem_AnswersEveryRay()
        {
            NeedCard();
            using WorldLifetime<MixedWorld> world = Ecs.CreateWorld<MixedWorld>();
            var space = new PhysicsSpace();
            HullScene scene = HullScene.Build<MixedWorld>(space, seed: 14, far: 0, filters: true);
            for (int entry = 0; entry < space.BodyCount; entry += 9) Ecs.Destroy(space.Bodies[entry].Entity.As<MixedWorld>());
            Ray[] rays = MixedRays(scene, 24_000);
            // Rays that end, or start and end, where the card does not reach.
            for (int index = 0; index < rays.Length; index += 11) rays[index] = rays[index] with { Length = 5e6f };
            for (int index = 1; index < rays.Length; index += 11) rays[index] = rays[index] with { OriginX = rays[index].OriginX + 1e9 };
            rays[rays.Length / 2] = RayAlong(default, Vector3.UnitX, 1);
            RayHit[] hits = [.. Enumerable.Repeat(new RayHit { Distance = -1 }, rays.Length + 1)];

            space.RayCast(rays, hits);

            Assert.IsNotNull(space.OnCard);
            Assert.AreEqual(-1f, hits[^1].Distance, "there is no such ray");
            RayHit[] expected = OneByOne(space, rays);
            for (int index = 0; index < rays.Length; index++)
                if (rays[index].Radius > 0 || index % 11 < 2) Assert.AreEqual(expected[index], hits[index], $"ray {index}, which the processor casts");
            AssertAllMatch(space, rays, hits, "mixed");
        }

        [TestMethod]
        public void RayCast_BigBatchesBeforeAndAfterBodiesMoveAndShapesAreAdded_SeeWhatIsThereNow()
        {
            NeedCard();
            using WorldLifetime<MovedWorld> world = Ecs.CreateWorld<MovedWorld>();
            var space = new PhysicsSpace();
            Entity<MovedWorld> first = TestBodies.Rock<MovedWorld>(space.Shapes.Box(Vector3.One), new Vector3D(5, 0, 0));
            space.StepBodies<MovedWorld>(0.1);
            Ray[] rays = [.. Enumerable.Repeat(RayAlong(default, Vector3.UnitX, 1000), CardRays.SmallestBatch)];
            var hits = new RayHit[rays.Length];
            space.RayCast(rays, hits);
            Assert.IsTrue(hits.All(hit => hit.Distance == 4));

            first.Set(new PositionComponent { X = 50 });
            RunRest();
            space.StepBodies<MovedWorld>(0.1);
            space.RayCast(rays, hits);
            Assert.IsTrue(hits.All(hit => hit.Distance == 49), "after a move");

            Entity<MovedWorld> second = TestBodies.Rock<MovedWorld>(space.Shapes.Sphere(2), new Vector3D(20, 0, 0));
            RunRest();
            space.StepBodies<MovedWorld>(0.1);
            space.RayCast(rays, hits);
            Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)second && MathF.Abs(hit.Distance - 18) < 1e-3f), "a body with a new shape");

            Ecs.Destroy(second);
            space.RayCast(rays, hits);
            Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)first && hit.Distance == 49), "behind a body that is gone since the step");

            void RunRest()
            {
                space.StepInterceptors<MovedWorld>();
                space.StepParticles<MovedWorld>();
            }
        }

        [TestMethod]
        [DataRow(true, DisplayName = "held before the step")]
        [DataRow(false, DisplayName = "held after the step that indexed it")]
        [DoNotParallelize]
        public void RayCast_BigBatchAtAHeldBody_FindsWhatIsBehindItUntilItIsLetGo(bool beforeTheStep)
        {
            NeedCard();
            using WorldLifetime<HeldCardWorld> world = Ecs.CreateWorld<HeldCardWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Box(Vector3.One);
            Entity<HeldCardWorld, TestShip> held = TestBodies.Ship<HeldCardWorld>(shape, new Vector3D(5, 0, 0));
            Entity<HeldCardWorld> behind = TestBodies.Rock<HeldCardWorld>(shape, new Vector3D(20, 0, 0));
            Ray[] rays = [.. Enumerable.Repeat(RayAlong(default, Vector3.UnitX, 1000), CardRays.SmallestBatch)];
            var hits = new RayHit[rays.Length];
            if (beforeTheStep) held.SetTag<Held>();
            space.StepBodies<HeldCardWorld>(0.1);
            if (!beforeTheStep)
            {
                // The card has the body from this batch on.
                space.RayCast(rays, hits);
                Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)held && hit.Distance == 4), "before it is held");
                held.SetTag<Held>();
            }

            space.RayCast(rays, hits);
            Assert.IsNotNull(space.OnCard);
            Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)behind && hit.Distance == 19), $"while it is held: {hits[0]}");

            held.ClearTag<Held>();
            space.StepInterceptors<HeldCardWorld>();
            space.StepParticles<HeldCardWorld>();
            space.StepBodies<HeldCardWorld>(0.1);
            space.RayCast(rays, hits);
            Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)held && hit.Distance == 4), $"once it is let go: {hits[0]}");
        }

        [TestMethod]
        public void RayCast_BigBatchesFarFromEachOtherInOneTick_BothFindTheirBodies()
        {
            NeedCard();
            using WorldLifetime<ApartWorld> world = Ecs.CreateWorld<ApartWorld>();
            var space = new PhysicsSpace();
            int box = space.Shapes.Box(Vector3.One);
            double[] places = [0, 5e9, 90_000, 150_000];
            Entity[] rocks = [.. places.Select(place => (Entity)TestBodies.Rock<ApartWorld>(box, new Vector3D(place + 5, 0, 0)))];
            space.StepBodies<ApartWorld>(0.1);
            var hits = new RayHit[CardRays.SmallestBatch];

            for (int place = 0; place < places.Length; place++)
            {
                space.RayCast([.. Enumerable.Repeat(RayAlong(new Vector3D(places[place], 0, 0), Vector3.UnitX, 100), hits.Length)], hits);
                Assert.IsTrue(hits.All(hit => hit.Entity == rocks[place] && hit.Distance == 4), $"at {places[place]}");
            }
        }

        [TestMethod]
        public void RayCast_BigBatchBesideABodyTooFarToPlaceThatReachesIn_StillFindsIt()
        {
            NeedCard();
            using WorldLifetime<GiantWorld> world = Ecs.CreateWorld<GiantWorld>();
            var space = new PhysicsSpace();
            Entity<GiantWorld> giant = TestBodies.Rock<GiantWorld>(space.Shapes.Sphere(1_000_000), new Vector3D(2_500_000, 0, 0));
            space.StepBodies<GiantWorld>(0.1);
            Ray[] rays = [.. Enumerable.Repeat(RayAlong(default, Vector3.UnitX, 1_900_000), CardRays.SmallestBatch)];
            var hits = new RayHit[rays.Length];

            space.RayCast(rays, hits);

            Assert.IsTrue(hits.All(hit => hit.Entity == (Entity)giant && MathF.Abs(hit.Distance - 1_500_000) < 3), hits[0].ToString());
        }

        [TestMethod]
        public void RayCast_BigBatchWithInvalidRays_ThrowsForTheFirstAndTheNextBatchWorks()
        {
            NeedCard();
            using WorldLifetime<InvalidCardWorld> world = Ecs.CreateWorld<InvalidCardWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<InvalidCardWorld>(space.Shapes.Sphere(1), new Vector3D(5, 0, 0));
            space.StepBodies<InvalidCardWorld>(0.1);
            Ray[] good = [.. Enumerable.Repeat(RayAlong(default, Vector3.UnitX, 10), CardRays.Portion + 30_000)];
            var hits = new RayHit[good.Length];
            // One is the ray that the card's middle comes from, and others are in the second portion, which is written while the card casts the first.
            foreach (int place in new[] { 7, good.Length / 2, CardRays.Portion + 7, good.Length - 1 })
            {
                Ray[] bad = [.. good];
                bad[^1] = bad[^1] with { Length = float.NaN };
                bad[place] = bad[place] with { Length = float.NaN };
                Assert.Contains($"Ray {place}'s", Assert.ThrowsExactly<ArgumentException>(() => space.RayCast(bad, hits)).Message);

                space.RayCast(good, hits);
                Assert.IsTrue(hits.All(hit => !hit.Entity.IsNone));
                hits.AsSpan().Clear();
            }
        }

        private readonly struct CardWorld : IWorld;

        private readonly struct LimitWorld : IWorld;

        private readonly struct MixedWorld : IWorld;

        private readonly struct MovedWorld : IWorld;

        private readonly struct HeldCardWorld : IWorld;

        private readonly struct ApartWorld : IWorld;

        private readonly struct GiantWorld : IWorld;

        private readonly struct InvalidCardWorld : IWorld;
    }

    [TestClass]
    [DoNotParallelize]
    public class RaysOnTheCardWithoutOtherTests
    {
        [TestMethod]
        public void RayCast_BatchOfSeveralPortions_AnswersEveryRay()
        {
            NeedCard();
            using WorldLifetime<PortionWorld> world = Ecs.CreateWorld<PortionWorld>();
            var space = new PhysicsSpace();
            HullScene scene = HullScene.Build<PortionWorld>(space, seed: 15, far: 0);
            Ray[] some = scene.Rays(HullRay.Aimed, 24_001);
            var expected = new RayHit[some.Length];
            space.RayCast(some, expected);
            Ray[] rays = [.. Enumerable.Range(0, 3 * CardRays.Portion + 30_000).Select(index => some[index % some.Length])];
            var hits = new RayHit[rays.Length];

            space.RayCast(rays, hits);

            for (int index = 0; index < hits.Length; index++)
                if (hits[index].Entity != expected[index % some.Length].Entity || MathF.Abs(hits[index].Distance - expected[index % some.Length].Distance) > 0.01f) Assert.Fail($"ray {index}");
        }

        [TestMethod]
        [DataRow(true, true, true, DisplayName = "none")]
        [DataRow(true, false, true, DisplayName = "only the second")]
        [DataRow(false, true, false, DisplayName = "all but the second")]
        public void RayCast_PortionsWithAndWithoutRaysForTheCard_AnswersEveryRay(params bool[] portionsWithRadius)
        {
            NeedCard();
            using WorldLifetime<PartWorld> world = Ecs.CreateWorld<PartWorld>();
            var space = new PhysicsSpace();
            Ray[] some = HullScene.Build<PartWorld>(space, seed: 17, far: 0).Rays(HullRay.Aimed, 5003);
            // Rays with a radius are for the processor.
            Ray[] thick = [.. some.Select(ray => ray with { Radius = 0.5f })];
            RayHit[] expected = OneByOne(space, thick);
            int last = portionsWithRadius.Length - 1;
            Ray[] rays =
            [
                .. portionsWithRadius.SelectMany((radius, portion) =>
                    Enumerable.Range(0, portion == last ? 30_000 : CardRays.Portion).Select(index => (radius ? thick : some)[index % some.Length])),
            ];
            var hits = new RayHit[rays.Length];

            space.RayCast(rays, hits);

            Assert.IsNotNull(space.OnCard);
            for (int portion = 0; portion <= last; portion++)
            {
                int from = portion * CardRays.Portion, to = Math.Min(from + CardRays.Portion, rays.Length);
                if (portionsWithRadius[portion])
                    for (int index = from; index < to; index++) Assert.AreEqual(expected[(index - from) % some.Length], hits[index], $"ray {index}, which has a radius");
                else AssertAllMatch(space, rays[from..to], hits[from..to], $"portion {portion}");
            }
        }

        [TestMethod]
        public void RayCast_BigBatchAfterWarmUp_AllocatesNothing()
        {
            NeedCard();
            using WorldLifetime<QuietCardWorld> world = Ecs.CreateWorld<QuietCardWorld>();
            var space = new PhysicsSpace();
            Ray[] rays = HullScene.Build<QuietCardWorld>(space, seed: 16, far: 0).Rays(HullRay.Aimed, 25_000);
            var hits = new RayHit[rays.Length];

            // Many rounds, because the scheduler creates the slots of a job type in blocks until it has them all.
            long allocated = long.MaxValue;
            for (int round = 0; round < 500 && allocated != 0; round++)
            {
                space.StepInterceptors<QuietCardWorld>();
                space.StepParticles<QuietCardWorld>();
                space.StepBodies<QuietCardWorld>(0.1);
                long before = GC.GetAllocatedBytesForCurrentThread();
                space.RayCast(rays, hits);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }

            Assert.AreEqual(0, allocated);
        }

        private readonly struct PortionWorld : IWorld;

        private readonly struct PartWorld : IWorld;

        private readonly struct QuietCardWorld : IWorld;
    }
}
