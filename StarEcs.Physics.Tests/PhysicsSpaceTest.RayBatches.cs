using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;

namespace StarEcs.Physics.Tests;

/// <summary>Many rays in one call.</summary>
public partial class PhysicsSpaceTest
{
    /// <summary>What each ray gets in a cast of its own.</summary>
    private static RayHit[] OneByOne(PhysicsSpace space, Ray[] rays)
    {
        var hits = new RayHit[rays.Length];
        for (int index = 0; index < rays.Length; index++) space.RayCast(rays[index], out hits[index]);
        return hits;
    }

    /// <summary>Rays of every kind at hulls, some with a radius, some that see only part of the hulls.</summary>
    private static Ray[] MixedRays(HullScene scene, int count)
    {
        HullRay[] kinds = Enum.GetValues<HullRay>();
        Ray[] rays = [.. kinds.SelectMany(kind => scene.Rays(kind, count / kinds.Length + 1)).Take(count)];
        for (int index = 0; index < count; index++)
            rays[index] = rays[index] with { Radius = index % 5 == 0 ? 0.5f : 0, Mask = index % 3 == 0 ? 2u : TestBodies.AllLayers, Group = index % 7 == 0 ? 1u : 0 };
        return rays;
    }

    [TestClass]
    public class RayBatches
    {
        [TestMethod]
        public void RayCast_BatchesOfManySizes_GiveEachRayWhatItGetsAlone()
        {
            using WorldLifetime<BatchWorld> world = Ecs.CreateWorld<BatchWorld>();
            var space = new PhysicsSpace();
            HullScene scene = HullScene.Build<BatchWorld>(space, seed: 5, far: 0, filters: true);
            for (int entry = 0; entry < space.BodyCount; entry += 9) Ecs.Destroy(space.Bodies[entry].Entity.As<BatchWorld>());
            Ray[] rays = MixedRays(scene, 5000);
            RayHit[] expected = OneByOne(space, rays);
            Assert.IsGreaterThan(1000, expected.Count(hit => hit.Entity.IsNone), "rays that hit nothing");
            Assert.IsGreaterThan(1000, expected.Count(hit => !hit.Entity.IsNone), "rays that hit something");

            foreach (int count in new[] { 1, 2, 9, 10, 99, 100, 999, 1000, 5000 })
            {
                // Filled with something else first, so a miss has to be written too.
                RayHit[] hits = [.. Enumerable.Repeat(new RayHit { Distance = -1 }, count)];
                space.RayCast(rays.AsSpan(0, count), hits);
                Assert.AreSequenceEqual(expected.Take(count), hits, $"{count} rays");
            }
        }

        [TestMethod]
        public void RayCast_EmptyBatchOrMoreRoomThanRays_LeavesTheOtherHitsAsTheyAre()
        {
            using WorldLifetime<RoomWorld> world = Ecs.CreateWorld<RoomWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<RoomWorld>(space.Shapes.Sphere(1), new Vector3D(5, 0, 0));
            space.StepBodies<RoomWorld>(0.1);
            RayHit[] hits = [new RayHit { Distance = -1 }, new RayHit { Distance = -2 }];

            space.RayCast([], hits);
            Assert.AreSequenceEqual(new[] { -1f, -2f }, hits.Select(hit => hit.Distance));

            space.RayCast([RayAlong(default, Vector3.UnitX, 10)], hits);
            Assert.AreEqual(4, hits[0].Distance, 0.011f);
            Assert.AreEqual(-2f, hits[1].Distance);
        }

        [TestMethod]
        public void RayCast_BatchBeforeTheFirstStepBodiesOrWithTooLittleRoom_Throws()
        {
            using WorldLifetime<RefusedWorld> world = Ecs.CreateWorld<RefusedWorld>();
            var space = new PhysicsSpace();
            Ray[] rays = [RayAlong(default, Vector3.UnitX, 10), RayAlong(default, Vector3.UnitY, 10)];
            Assert.Contains("StepBodies", Assert.ThrowsExactly<InvalidOperationException>(() => space.RayCast(rays, new RayHit[2])).Message);

            space.StepBodies<RefusedWorld>(0.1);
            Assert.Contains("room for 1", Assert.ThrowsExactly<ArgumentException>(() => space.RayCast(rays, new RayHit[1])).Message);
        }

        [TestMethod]
        public void RayCast_BatchWithInvalidRays_ThrowsForTheFirstAndTheNextBatchWorks()
        {
            using WorldLifetime<InvalidBatchWorld> world = Ecs.CreateWorld<InvalidBatchWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<InvalidBatchWorld>(space.Shapes.Sphere(1), new Vector3D(5, 0, 0));
            space.StepBodies<InvalidBatchWorld>(0.1);
            Ray[] good = [.. Enumerable.Repeat(RayAlong(default, Vector3.UnitX, 10), 3000)];
            var hits = new RayHit[good.Length];
            Ray[] bad = [.. good];
            bad[1700] = bad[1700] with { Direction = new Vector3(1, 1, 0) };
            bad[2900] = bad[2900] with { Length = float.NaN };
            Ray[] tooLong = [.. good];
            tooLong[2] = tooLong[2] with { Length = PhysicsSpace.MaxRayLength * 1.001f };

            string message = Assert.ThrowsExactly<ArgumentException>(() => space.RayCast(bad, hits)).Message;
            Assert.Contains("Ray 1700", message);
            Assert.Contains("unit vector", message);
            Assert.Contains("Ray 2", Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => space.RayCast(tooLong, hits)).Message);

            space.RayCast(good, hits);
            Assert.IsTrue(hits.All(hit => !hit.Entity.IsNone));
        }

        [TestMethod]
        public void RayCast_BatchFromAWorkerThread_Works()
        {
            using WorldLifetime<WorkerBatchWorld> world = Ecs.CreateWorld<WorkerBatchWorld>();
            var space = new PhysicsSpace();
            Ray[] rays = MixedRays(HullScene.Build<WorkerBatchWorld>(space, seed: 6, far: 0), 3000);
            RayHit[] expected = OneByOne(space, rays);
            var hits = new RayHit[rays.Length];

            Scheduler.ParallelFor(0, 64, index =>
            {
                if (index == 40) space.RayCast(rays, hits);
            });

            Assert.AreSequenceEqual(expected, hits);
        }

        [TestMethod]
        public void RayCast_BatchesFromTwoThreadsAtOnce_RefusesOneAndAnswersTheOtherRight()
        {
            using WorldLifetime<TwoBatchWorld> world = Ecs.CreateWorld<TwoBatchWorld>();
            var space = new PhysicsSpace();
            Ray[] rays = MixedRays(HullScene.Build<TwoBatchWorld>(space, seed: 7, far: 0), 3000);
            RayHit[] expected = OneByOne(space, rays);
            int refused = 0, wrong = 0;
            long end = Environment.TickCount64 + 20_000;
            void CastOverAndOver()
            {
                var hits = new RayHit[rays.Length];
                while (Volatile.Read(ref refused) < 3 && Environment.TickCount64 < end)
                {
                    try
                    {
                        space.RayCast(rays, hits);
                        if (!expected.AsSpan().SequenceEqual(hits)) Interlocked.Increment(ref wrong);
                    }
                    catch (InvalidOperationException exception) when (exception.Message.Contains("another batch", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref refused);
                    }
                }
            }

            Thread[] threads = [new Thread(CastOverAndOver), new Thread(CastOverAndOver)];
            foreach (Thread thread in threads) thread.Start();
            foreach (Thread thread in threads) thread.Join();

            Assert.IsGreaterThan(0, refused, "batches refused because another was running");
            Assert.AreEqual(0, wrong, "batches with a wrong hit");
        }

        private readonly struct BatchWorld : IWorld;

        private readonly struct RoomWorld : IWorld;

        private readonly struct RefusedWorld : IWorld;

        private readonly struct InvalidBatchWorld : IWorld;

        private readonly struct WorkerBatchWorld : IWorld;

        private readonly struct TwoBatchWorld : IWorld;
    }

    [TestClass]
    [DoNotParallelize]
    public class RayBatchesWithoutOtherTests
    {
        [TestMethod]
        public void RayCast_BatchAfterWarmUp_AllocatesNothing()
        {
            long allocated = -1;
            SingleThreaded(() =>
            {
                using WorldLifetime<QuietWorld> world = Ecs.CreateWorld<QuietWorld>();
                var space = new PhysicsSpace();
                Ray[] rays = MixedRays(HullScene.Build<QuietWorld>(space, seed: 8, far: 0), 2000);
                var hits = new RayHit[rays.Length];
                // The scheduler creates the slots of a job type in blocks, the first time that it reaches each, until it has all 4,096.
                for (int batch = 0; batch < 4096; batch++) space.RayCast(rays.AsSpan(0, 1), hits);
                space.RayCast(rays, hits);

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int batch = 0; batch < 20; batch++) space.RayCast(rays, hits);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            });

            Assert.AreEqual(0, allocated);
        }

        private readonly struct QuietWorld : IWorld;
    }
}
