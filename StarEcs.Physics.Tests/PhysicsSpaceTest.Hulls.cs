using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Bodies made of convex hulls, and concave ones made of many, over whole ticks.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class HullBodies
    {
        /// <summary>A hangar: a floor, a ceiling and two side walls in several pieces along Z, open at both ends, 60 m wide, 20 m high and 200 m long inside.</summary>
        private static int Hangar(PhysicsSpace space, float restitution = 0)
        {
            var pieces = new List<Primitive>();
            for (int part = 0; part < 4; part++)
            {
                float z = -75 + 50 * part;
                pieces.Add(TestHulls.BoxHull(new Vector3(0, -11, z), new Vector3(32, 1, 25)));
                pieces.Add(TestHulls.BoxHull(new Vector3(0, 11, z), new Vector3(32, 1, 25)));
                pieces.Add(TestHulls.BoxHull(new Vector3(-31, 0, z), new Vector3(1, 10, 25)));
                pieces.Add(TestHulls.BoxHull(new Vector3(31, 0, z), new Vector3(1, 10, 25)));
            }

            return space.Shapes.Register(new ShapeDefinition(pieces.ToArray(), restitution, 0));
        }

        /// <summary>A craft with a flat belly 2 m below its origin, 10 m long, its nose narrower than its tail, in one hull or in twelve slices.</summary>
        private static int Craft(PhysicsSpace space, bool sliced)
        {
            static Vector3[] Slice(float rear, float front)
            {
                static float Width(float z) => 3 - 0.2f * z;
                return [.. from z in new[] { rear, front } from x in new[] { -1, 1 } from y in new[] { -2f, 1f } select new Vector3(x * Width(z) * (y > 0 ? 0.5f : 1), y, z)];
            }

            const int slices = 12;
            Primitive[] pieces = sliced
                ? [.. Enumerable.Range(0, slices).Select(index => Primitive.Hull(Slice(-5 + 10f * index / slices, -5 + 10f * (index + 1) / slices)))]
                : [Primitive.Hull(Slice(-5, 5))];
            return space.Shapes.Register(new ShapeDefinition(pieces, 0, 0));
        }

        [TestMethod]
        public void Step_CraftFlyingThroughAnOpenHangar_TouchesNothing()
        {
            foreach (bool sliced in new[] { false, true })
            {
                using WorldLifetime<ThroughWorld> world = Ecs.CreateWorld<ThroughWorld>();
                var space = new PhysicsSpace();
                TestBodies.Rock<ThroughWorld>(Hangar(space));
                Entity<ThroughWorld> craft = TestBodies.Ship<ThroughWorld>(Craft(space, sliced), new Vector3D(10, -5, -150), new Vector3(0, 0, 300));

                for (int tick = 0; tick < 20; tick++) Assert.IsEmpty(RunTick<ThroughWorld>(space, 0.05), $"sliced {sliced}, tick {tick}");

                Assert.AreEqual(150, craft.Position().Z, 0.01);
            }
        }

        [TestMethod]
        public void Step_CraftPressedOntoOnePieceOfTheHangarFloor_LiesFlatOnIt()
        {
            using WorldLifetime<LandingWorld> world = Ecs.CreateWorld<LandingWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<LandingWorld>(Hangar(space));
            int belly = space.Shapes.Hull(TestHulls.BoxCorners(new Vector3(0, -0.5f, 0), Quaternion.Identity, new Vector3(3, 1.5f, 5)));
            Entity<LandingWorld> craft = TestBodies.Ship<LandingWorld>(belly, new Vector3D(4, -7, 20), new Vector3(0, -2, 0), mass: 1e4, inertia: 1e5f);

            for (int tick = 0; tick < 200; tick++)
            {
                craft.Set(new WrenchComponent { ForceY = -1e5f });
                List<Contact> contacts = RunTick<LandingWorld>(space, 0.05);
                if (tick < 40) continue;
                Assert.HasCount(1, contacts, $"tick {tick}");
                Assert.AreEqual(-8, craft.Position().Y, 0.011, $"tick {tick}");
                Assert.IsGreaterThan(0.99999f, Vector3.Transform(Vector3.UnitY, craft.Rotation()).Y, $"tick {tick}: it lies flat");
            }
        }

        [TestMethod]
        public void Step_CraftLandingOnADeckOfNearlyLevelFaces_ComesToRestWithoutSpinning()
        {
            foreach (float crown in new[] { 0f, 0.02f, 0.05f, 0.08f })
            foreach (float x in new[] { -60f, 60f })
            {
                string what = $"a crown of {crown} m, landing at {x}";
                using WorldLifetime<CrownedWorld> world = Ecs.CreateWorld<CrownedWorld>();
                var space = new PhysicsSpace();
                TestBodies.Rock<CrownedWorld>(space.Shapes.Hull(TestHulls.CrownedDeck(crown)));
                int box = space.Shapes.Hull(TestHulls.BoxCorners(new Vector3(2, 1, 3)));
                Entity<CrownedWorld> craft = TestBodies.Ship<CrownedWorld>(box, new Vector3D(x, 3, 10), new Vector3(0, -5, 0), mass: 1e4, inertia: 3e4f);

                for (int tick = 0; tick < 20; tick++) RunTick<CrownedWorld>(space, 0.05);

                Assert.IsLessThan(1e-3f, craft.Angular().Length(), $"{what}: spin");
                Assert.IsLessThan(0.01f, craft.Linear().Length(), $"{what}: velocity");
                Assert.AreEqual(1 + crown * 0.4, craft.Position().Y, 0.02, $"{what}: it stands on the deck");
            }
        }

        [TestMethod]
        public void Step_CraftPressedOntoAJointOfTheHangarFloor_RocksButNeverFallsThroughOrTipsOver()
        {
            // One contact a tick lies in the middle of one of the two patches, so the craft tips to and fro between them, as a body of several boxes does. A sweep
            // ignores its turning, so its lower end dips into the floor by what it turns in one tick, and the next tick pushes it out.
            foreach (bool sliced in new[] { false, true })
            {
                using WorldLifetime<JointWorld> world = Ecs.CreateWorld<JointWorld>();
                var space = new PhysicsSpace();
                TestBodies.Rock<JointWorld>(Hangar(space));
                Entity<JointWorld> craft = TestBodies.Ship<JointWorld>(Craft(space, sliced), new Vector3D(4, -7, 1), new Vector3(0, -2, 0), mass: 1e4, inertia: 1e5f);

                for (int tick = 0; tick < 400; tick++)
                {
                    craft.Set(new WrenchComponent { ForceY = -1e5f });
                    RunTick<JointWorld>(space, 0.05);
                    if (tick < 40) continue;
                    Quaternion turn = craft.Rotation();
                    float lowest = TestHulls.BoxCorners(new Vector3(0, -1, 0), Quaternion.Identity, new Vector3(2, 1, 5)).Min(corner => Vector3.Transform(corner, turn).Y);
                    Assert.IsGreaterThan(-10.5, craft.Position().Y + lowest, $"sliced {sliced}, tick {tick}: its lower end is at the floor");
                    Assert.IsLessThan(-7, craft.Position().Y, $"sliced {sliced}, tick {tick}: it stays on the floor");
                    Assert.IsGreaterThan(MathF.Cos(15 * MathF.PI / 180), Vector3.Transform(Vector3.UnitY, turn).Y, $"sliced {sliced}, tick {tick}: it stays upright");
                }
            }
        }

        [TestMethod]
        public void StepBodies_HullsWithTheCornersOfBoxes_MoveAsTheBoxesDo()
        {
            Vector3 half = new(3, 1, 2), otherHalf = new(1, 2, 1.5f);
            (Vector3D Position, Vector3 Linear, Vector3 Angular)[] Run<TWorld>(bool hulls) where TWorld : struct, IWorld
            {
                using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
                var space = new PhysicsSpace();
                int Shape(Vector3 extents) => hulls ? space.Shapes.Hull(TestHulls.BoxCorners(extents), 0.5f, 0.4f) : space.Shapes.Box(extents, 0.5f, 0.4f);
                Entity<TWorld> first = TestBodies.Ship<TWorld>(Shape(half), new Vector3D(-10, 0.4, 0), new Vector3(60, 0, 0), mass: 3, inertia: 5);
                Entity<TWorld> second = TestBodies.Ship<TWorld>(Shape(otherHalf), new Vector3D(10, 0, 0.7), new Vector3(-60, 0, 5), mass: 2, inertia: 4);
                int contacts = 0;
                for (int tick = 0; tick < 6; tick++) contacts += RunTick<TWorld>(space, 0.05).Count;
                Assert.IsGreaterThan(0, contacts, "they met");
                return [(first.Position(), first.Linear(), first.Angular()), (second.Position(), second.Linear(), second.Angular())];
            }

            var boxes = Run<AsBoxesWorld>(hulls: false);
            var hulls = Run<AsHullsWorld>(hulls: true);

            for (int body = 0; body < 2; body++)
            {
                // A hull's hit is reported up to 1 cm early, which moves the contact point by as much and the outcome with it.
                Assert.IsLessThan(0.1f, (hulls[body].Position - boxes[body].Position).Length(), $"body {body}: position");
                TestPrimitives.AreNear(boxes[body].Linear, hulls[body].Linear, 0.5f, $"body {body}: velocity");
                TestPrimitives.AreNear(boxes[body].Angular, hulls[body].Angular, 0.5f, $"body {body}: spin");
            }
        }

        [TestMethod]
        public void StepParticles_ShotsIntoAHangar_PassThroughItsOpeningAndHitItsWalls()
        {
            using WorldLifetime<ShotsWorld> world = Ecs.CreateWorld<ShotsWorld>();
            var space = new PhysicsSpace();
            Entity<ShotsWorld> hangar = TestBodies.Rock<ShotsWorld>(Hangar(space));
            Entity<ShotsWorld> through = TestBodies.Bullet<ShotsWorld>(new Vector3D(20, 5, -500), new Vector3(0, 0, 10_000));
            Entity<ShotsWorld> slanting = TestBodies.Bullet<ShotsWorld>(new Vector3D(0, 0, -200), new Vector3(3000, 0, 10_000));

            TickContacts contacts = RunPhases<ShotsWorld>(space, 0.1);

            Contact contact = contacts.Particles.Single();
            Assert.AreEqual(((Entity)slanting, (Entity)hangar), (contact.A, contact.B));
            TestPrimitives.AreNear(new Vector3(30, 0, -100), PointOf(contact, default), 0.05f, "it meets the side wall from inside");
            TestPrimitives.AreNear(Vector3.UnitX, NormalOf(contact), 1e-3f, "normal, from the particle into the wall");
            Assert.AreEqual(500, through.Position().Z, 1e-3);
        }

        [TestMethod]
        public void RayCastAndQueryRange_InsideAHangar_SeeItsWallsAndNotItsHollow()
        {
            using WorldLifetime<InsideWorld> world = Ecs.CreateWorld<InsideWorld>();
            var space = new PhysicsSpace();
            Entity<InsideWorld> hangar = TestBodies.Rock<InsideWorld>(Hangar(space), new Vector3D(1e6, 0, 0));
            space.StepBodies<InsideWorld>(0.1);

            Assert.IsFalse(space.RayCast(RayAlong(new Vector3D(1e6 + 5, 3, -300), Vector3.UnitZ, 600), out _), "straight through");
            Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(1e6 + 5, 3, 40), -Vector3.UnitY, 600), out RayHit hit), "down onto the floor");
            Assert.AreEqual((Entity)hangar, hit.Entity);
            Assert.AreEqual(13f, hit.Distance, 0.011f);
            TestPrimitives.AreNear(Vector3.UnitY, new Vector3(hit.NormalX, hit.NormalY, hit.NormalZ), 1e-3f, "normal");

            Span<RangeHit> hits = stackalloc RangeHit[2];
            Assert.AreEqual(0, space.QueryRange(RangeAt(new Vector3D(1e6, 0, 0), 9.9f), hits), "the hollow is not the body");
            Assert.AreEqual(1, space.QueryRange(RangeAt(new Vector3D(1e6, 0, 0), 10.1f), hits));
            Assert.AreEqual(10f, hits[0].Distance, 1e-3f);
        }

        private readonly struct ThroughWorld : IWorld;

        private readonly struct LandingWorld : IWorld;

        private readonly struct CrownedWorld : IWorld;

        private readonly struct JointWorld : IWorld;

        private readonly struct AsBoxesWorld : IWorld;

        private readonly struct AsHullsWorld : IWorld;

        private readonly struct ShotsWorld : IWorld;

        private readonly struct InsideWorld : IWorld;
    }
}
