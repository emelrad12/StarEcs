using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>The response to contacts between bodies.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class Conservation
    {
        [TestMethod]
        public void StepBodies_HeadOnSpheres_ConserveMomentumAndSeparateAtRestitutionTimesClosingSpeed()
        {
            foreach (float restitution in new[] { 0f, 0.5f, 1f })
            {
                using WorldLifetime<HeadOnWorld> world = Ecs.CreateWorld<HeadOnWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1, restitution);
                Entity<HeadOnWorld> a = TestBodies.Ship<HeadOnWorld>(shape, new Vector3D(-5, 0, 0), new Vector3(100, 0, 0), mass: 2);
                Entity<HeadOnWorld> b = TestBodies.Ship<HeadOnWorld>(shape, new Vector3D(5, 0, 0), new Vector3(-50, 0, 0), mass: 3);

                space.StepBodies<HeadOnWorld>(0.1);

                Contact contact = space.Contacts.All().Single();
                Assert.AreEqual(150f, contact.ClosingSpeed, 1e-3f, $"e = {restitution}");
                Vector3 momentum = 2 * a.Linear() + 3 * b.Linear();
                TestPrimitives.AreNear(new Vector3(50, 0, 0), momentum, 1e-3f, $"e = {restitution}: momentum");
                Assert.AreEqual(restitution * 150f, b.Linear().X - a.Linear().X, 1e-3f, $"e = {restitution}: separation speed");
                Assert.IsLessThanOrEqualTo(0.5f * (2 * 100 * 100 + 3 * 50 * 50) * (1 + 1e-6f), Energy(a, 2, 0) + Energy(b, 3, 0), $"e = {restitution}: kinetic energy");
            }
        }

        [TestMethod]
        public void StepBodies_ObliqueHitOfASpinningSphereWithFriction_ConservesMomentumAndAngularMomentumAboutTheOrigin()
        {
            using WorldLifetime<SpinWorld> world = Ecs.CreateWorld<SpinWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1, restitution: 0.5f, friction: 0.5f);
            Vector3D startA = new(-5, 0.8, 2), startB = new(5, 0, 2);
            Vector3 velocityA = new(100, 0, 10), velocityB = new(-50, 5, 0), spin = new(3, 0, 0);
            Entity<SpinWorld> a = TestBodies.Ship<SpinWorld>(shape, startA, velocityA, mass: 2, inertia: 0.8f);
            Entity<SpinWorld> b = TestBodies.Ship<SpinWorld>(shape, startB, velocityB, mass: 3, inertia: 1.2f);
            a.Set(new AngularVelocityComponent { X = spin.X, Y = spin.Y, Z = spin.Z });
            Vector3 linearBefore = 2 * velocityA + 3 * velocityB;
            Vector3 angularBefore = Orbit(startA, velocityA, 2) + Orbit(startB, velocityB, 3) + 0.8f * spin;
            float energyBefore = 0.5f * (2 * velocityA.LengthSquared() + 3 * velocityB.LengthSquared() + 0.8f * spin.LengthSquared());

            space.StepBodies<SpinWorld>(0.1);

            Assert.AreEqual(1, space.Contacts.Count);
            Assert.AreNotEqual(Vector3.Zero, b.Angular(), "friction turned B");
            TestPrimitives.AreNear(linearBefore, 2 * a.Linear() + 3 * b.Linear(), 1e-3f, "linear momentum");
            Vector3 angularAfter = Orbit(a.Position(), a.Linear(), 2) + Orbit(b.Position(), b.Linear(), 3) + 0.8f * World(a) + 1.2f * World(b);
            TestPrimitives.AreNear(angularBefore, angularAfter, 0.05f, "angular momentum about the origin");
            Assert.IsLessThanOrEqualTo(energyBefore * (1 + 1e-6f), Energy(a, 2, 0.8f) + Energy(b, 3, 1.2f), "kinetic energy");
        }

        [TestMethod]
        public void StepBodies_HeavyShipsTurnedAnyWayMeeting_KeepTheirMomentumAndGainNoEnergy()
        {
            const float mass = 1.8e7f, inertia = 1.5e10f;
            using WorldLifetime<HeavyWorld> world = Ecs.CreateWorld<HeavyWorld>();
            var space = new PhysicsSpace();
            int hull = space.Shapes.Box(new Vector3(30, 70, 10), restitution: 0.1f, friction: 0.4f);
            var random = new Random(1);
            var pairs = new List<(Entity<HeavyWorld> A, Entity<HeavyWorld> B)>();
            for (int pair = 0; pair < 200; pair++)
            {
                Vector3 toOther = TestBodies.Direction(random), aside = TestBodies.Direction(random) * 30;
                pairs.Add((Heavy(new Vector3D(pair * 1000, 0, 0), toOther * 100), Heavy(new Vector3D(pair * 1000, 0, 0) + toOther * 170 + aside, toOther * -100)));
            }

            int hits = 0;
            for (int tick = 0; tick < 10; tick++)
            {
                (Vector3 Momentum, float Energy)[] before = [.. pairs.Select(Measure)];
                hits += RunTick<HeavyWorld>(space, 0.1).Count;
                for (int pair = 0; pair < pairs.Count; pair++)
                {
                    (Vector3 momentum, float energy) = Measure(pairs[pair]);
                    TestPrimitives.AreNear(before[pair].Momentum, momentum, mass * 0.01f, $"tick {tick}, pair {pair}: momentum");
                    Assert.IsLessThanOrEqualTo(before[pair].Energy * 1.02f, energy, $"tick {tick}, pair {pair}: kinetic energy");
                }
            }

            Assert.IsGreaterThan(100, hits, "most pairs meet");

            Entity<HeavyWorld> Heavy(Vector3D at, Vector3 velocity)
            {
                Entity<HeavyWorld> ship = TestBodies.Ship<HeavyWorld>(hull, at, velocity, mass, inertia: inertia);
                Quaternion turned = TestBodies.Turn(random);
                ship.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
                return ship;
            }

            static (Vector3 Momentum, float Energy) Measure((Entity<HeavyWorld> A, Entity<HeavyWorld> B) pair) =>
                (mass * (pair.A.Linear() + pair.B.Linear()), Energy(pair.A, mass, inertia) + Energy(pair.B, mass, inertia));
        }

        [TestMethod]
        public void StepBodies_GlancingHit_TurnsTheBodiesOnlyWithFriction()
        {
            foreach (float friction in new[] { 0f, 0.5f })
            {
                using WorldLifetime<GlanceWorld> world = Ecs.CreateWorld<GlanceWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1, friction: friction);
                Entity<GlanceWorld> a = TestBodies.Ship<GlanceWorld>(shape, new Vector3D(-5, 1.5, 0), new Vector3(100, 0, 0));
                Entity<GlanceWorld> b = TestBodies.Ship<GlanceWorld>(shape, new Vector3D(5, 0, 0));

                space.StepBodies<GlanceWorld>(0.1);

                Assert.AreEqual(1, space.Contacts.Count, $"friction {friction}");
                if (friction == 0)
                {
                    Assert.AreEqual(Vector3.Zero, a.Angular());
                    Assert.AreEqual(Vector3.Zero, b.Angular());
                }
                else
                {
                    Assert.AreNotEqual(0f, a.Angular().Z);
                    Assert.AreNotEqual(0f, b.Angular().Z);
                }
            }
        }

        private static Vector3 Orbit(Vector3D position, Vector3 velocity, float mass) =>
            Vector3.Cross(new Vector3((float)position.X, (float)position.Y, (float)position.Z), velocity * mass);

        private static Vector3 World<TEntity>(TEntity body) where TEntity : struct, IEntity => Vector3.Transform(body.Angular(), body.Rotation());

        private static float Energy<TEntity>(TEntity body, float mass, float inertia) where TEntity : struct, IEntity =>
            0.5f * (mass * body.Linear().LengthSquared() + inertia * body.Angular().LengthSquared());

        private readonly struct HeadOnWorld : IWorld;

        private readonly struct SpinWorld : IWorld;

        private readonly struct GlanceWorld : IWorld;

        private readonly struct HeavyWorld : IWorld;
    }

    [TestClass]
    public class SquareHits
    {
        [TestMethod]
        public void StepBodies_FlatSideHittingAFaceSquare_TurnsNeitherBodyOnItsOwnAxis()
        {
            foreach (string targetKind in new[] { "box", "capsule", "hull" })
            foreach (string moverKind in new[] { "box", "capsule", "hull" })
            foreach (float offset in new[] { 0f, 1.5f })
            {
                string what = $"{moverKind} square onto {targetKind}, {offset} m off centre";
                using WorldLifetime<SquareWorld> world = Ecs.CreateWorld<SquareWorld>();
                var space = new PhysicsSpace();
                Entity<SquareWorld> target = TestBodies.Ship<SquareWorld>(Target(space, targetKind, 0.5f), mass: 1e3, inertia: 1e4f);
                Entity<SquareWorld> mover = TestBodies.Ship<SquareWorld>(Mover(space, moverKind, 0.5f), new Vector3D(-10, 0, offset), new Vector3(100, 0, 0));

                space.StepBodies<SquareWorld>(0.1);

                Assert.AreEqual(1, space.Contacts.Count, what);
                Assert.AreEqual(0f, mover.Angular().Length(), 1e-3f, $"{what}: the mover");
                if (offset == 0) Assert.AreEqual(0f, target.Angular().Length(), 1e-3f, $"{what}: the target");
                Assert.IsLessThan(0f, mover.Linear().X, $"{what}: the mover bounced");
            }
        }

        private readonly struct SquareWorld : IWorld;
    }

    [TestClass]
    public class AfterAContact
    {
        [TestMethod]
        public void StepBodies_BodyHitInMotion_GoesOnWithItsNewVelocityForTheRestOfTheTick()
        {
            using WorldLifetime<GoOnWorld> world = Ecs.CreateWorld<GoOnWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<GoOnWorld>(space.Shapes.Box(new Vector3(1), restitution: 0.5f));
            Entity<GoOnWorld> ball = TestBodies.Ship<GoOnWorld>(space.Shapes.Sphere(1), new Vector3D(-5, 0, 0), new Vector3(100, 0, 0));

            space.StepBodies<GoOnWorld>(0.1);

            Contact contact = space.Contacts.All().Single();
            Assert.AreEqual(0.3f, contact.Time, 2e-3f);
            Assert.AreEqual(-50f, ball.Linear().X, 1e-3f);
            Assert.AreEqual(-5 + 10 * contact.Time + ball.Linear().X * 0.1 * (1 - contact.Time), ball.Position().X, 1e-4);
        }

        [TestMethod]
        public void StepBodies_ThrustSquareIntoAWall_StaysAgainstItWithoutSinkingIn()
        {
            using WorldLifetime<ThrustWorld> world = Ecs.CreateWorld<ThrustWorld>();
            var space = new PhysicsSpace();
            Entity<ThrustWorld> wall = TestBodies.Rock<ThrustWorld>(space.Shapes.Box(new Vector3(1, 1000, 1000)));
            Entity<ThrustWorld> ship = TestBodies.Ship<ThrustWorld>(space.Shapes.Sphere(1), new Vector3D(-2, 0, 0), mass: 10);

            for (int tick = 0; tick < 200; tick++)
            {
                ship.Set(new WrenchComponent { ForceX = 1000 });
                RunTick<ThrustWorld>(space, 0.05);

                float gap = space.Gap(wall, ship);
                Assert.IsTrue(gap is >= -0.01f and <= 0.01f, $"tick {tick}: gap {gap}");
                Assert.AreEqual(0f, ship.Linear().X, 1e-3f, $"tick {tick}");
            }
        }

        [TestMethod]
        public void StepBodies_ThrustObliquelyIntoAWall_SlidesAlongIt()
        {
            using WorldLifetime<SlideWorld> world = Ecs.CreateWorld<SlideWorld>();
            var space = new PhysicsSpace();
            Entity<SlideWorld> wall = TestBodies.Rock<SlideWorld>(space.Shapes.Box(new Vector3(1, 1000, 1000)));
            Entity<SlideWorld> ship = TestBodies.Ship<SlideWorld>(space.Shapes.Sphere(1), new Vector3D(-2, 0, 0), mass: 10);

            double previousY = 0;
            for (int tick = 0; tick < 100; tick++)
            {
                ship.Set(new WrenchComponent { ForceX = 1000, ForceY = 500 });
                RunTick<SlideWorld>(space, 0.05);

                float gap = space.Gap(wall, ship);
                Assert.IsTrue(gap is >= -0.01f and <= 0.01f, $"tick {tick}: gap {gap}");
                Assert.IsGreaterThan(previousY, ship.Position().Y, $"tick {tick}: the ship slides");
                previousY = ship.Position().Y;
            }

            // 50 m/s² along the wall for 5 s. A body that touches another goes on at the velocity each of the tick's twelve substeps ends with, so the ship runs
            // a twelfth of a percent ahead of ½at².
            Assert.AreEqual(625 * (1 + 0.01 / 12), previousY, 0.1);
            Assert.AreEqual(250f, ship.Linear().Y, 0.05f);
        }

        private readonly struct GoOnWorld : IWorld;

        private readonly struct ThrustWorld : IWorld;

        private readonly struct SlideWorld : IWorld;
    }

    [TestClass]
    public class Touching
    {
        [TestMethod]
        public void StepBodies_PairThatHasJustBounced_SeparatesNextTickWithoutASecondContact()
        {
            using WorldLifetime<BounceWorld> world = Ecs.CreateWorld<BounceWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1, restitution: 1);
            Entity<BounceWorld> a = TestBodies.Ship<BounceWorld>(shape, new Vector3D(-1.099, 0, 0), new Vector3(1, 0, 0));
            Entity<BounceWorld> b = TestBodies.Ship<BounceWorld>(shape, new Vector3D(1.099, 0, 0), new Vector3(-1, 0, 0));

            Assert.HasCount(1, RunTick<BounceWorld>(space, 0.1));
            float gapAfterBounce = space.Gap(a, b);
            Assert.IsLessThan(0.01f, gapAfterBounce, "still touching within the tolerance");

            List<Contact> next = RunTick<BounceWorld>(space, 0.1);

            Assert.IsEmpty(next);
            Assert.AreEqual(-1f, a.Linear().X, 1e-4f);
            Assert.AreEqual(1f, b.Linear().X, 1e-4f);
            Assert.IsGreaterThan(gapAfterBounce, space.Gap(a, b));
        }

        [TestMethod]
        public void StepBodies_BodiesRestingInContactWithACommonVelocity_ProduceNoContactAndKeepMoving()
        {
            using WorldLifetime<RestingWorld> world = Ecs.CreateWorld<RestingWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            Vector3 velocity = new(10, 5, 0);
            Entity<RestingWorld> a = TestBodies.Ship<RestingWorld>(shape, new Vector3D(0, 0, 0), velocity);
            Entity<RestingWorld> b = TestBodies.Ship<RestingWorld>(shape, new Vector3D(2, 0, 0), velocity);

            for (int tick = 1; tick <= 3; tick++)
            {
                Assert.IsEmpty(RunTick<RestingWorld>(space, 0.1), $"tick {tick}");

                Assert.AreEqual(velocity, a.Linear());
                Assert.AreEqual(velocity, b.Linear());
                Assert.AreEqual(tick, a.Position().X, 1e-5);
                Assert.AreEqual(2 + tick, b.Position().X, 1e-5);
                Assert.AreEqual(0.5 * tick, b.Position().Y, 1e-5);
            }
        }

        private readonly struct BounceWorld : IWorld;

        private readonly struct RestingWorld : IWorld;
    }

    [TestClass]
    public class Overlaps
    {
        [TestMethod]
        public void StepBodies_RigidBodiesOverlappingAtTheStart_AreSeparatedInOneTickSharedByInverseMass()
        {
            foreach (string kindA in Kinds)
            foreach (string kindB in Kinds)
            {
                string what = $"{kindA} into {kindB}";
                using WorldLifetime<SharedWorld> world = Ecs.CreateWorld<SharedWorld>();
                var space = new PhysicsSpace();
                Entity<SharedWorld> a = TestBodies.Ship<SharedWorld>(Unit(space, kindA), mass: 1);
                Entity<SharedWorld> b = TestBodies.Ship<SharedWorld>(Unit(space, kindB), new Vector3D(1.7, 0, 0), mass: 3);

                Contact contact = RunTick<SharedWorld>(space, 0.1).Single();
                Assert.AreEqual(0f, contact.Time, what);
                Assert.AreEqual(0.3f, contact.Depth, 1e-4f, what);
                TestPrimitives.AreNear(Vector3.UnitX, new Vector3(contact.NormalX, contact.NormalY, contact.NormalZ), 1e-4f, what);
                Assert.AreEqual(-0.225, a.Position().X, 1e-4, $"{what}: A takes three quarters");
                Assert.AreEqual(1.775, b.Position().X, 1e-4, $"{what}: B takes a quarter");
                Assert.AreEqual(Vector3.Zero, a.Linear(), what);
                Assert.AreEqual(Vector3.Zero, b.Linear(), what);
                Assert.IsGreaterThanOrEqualTo(-1e-4f, space.Gap(a, b), what);
            }
        }

        [TestMethod]
        public void StepBodies_RigidBodyOverlappingAnImmovableOne_TakesTheWholePush()
        {
            foreach (string kindA in Kinds)
            foreach (string kindB in Kinds)
            {
                string what = $"{kindA} into {kindB}";
                using WorldLifetime<WallWorld> world = Ecs.CreateWorld<WallWorld>();
                var space = new PhysicsSpace();
                Entity<WallWorld> a = TestBodies.Ship<WallWorld>(Unit(space, kindA));
                Entity<WallWorld> b = TestBodies.Rock<WallWorld>(Unit(space, kindB), new Vector3D(1.7, 0, 0));

                Assert.HasCount(1, RunTick<WallWorld>(space, 0.1), what);
                Assert.AreEqual(-0.3, a.Position().X, 1e-4, what);
                Assert.AreEqual(new Vector3D(1.7, 0, 0), b.Position(), what);
                Assert.IsGreaterThanOrEqualTo(-1e-4f, space.Gap(a, b), what);
            }
        }

        [TestMethod]
        public void StepBodies_ThreeMutuallyOverlappingBodies_StayFiniteAndSeparateWithinAFewTicks()
        {
            using WorldLifetime<ThreeWorld> world = Ecs.CreateWorld<ThreeWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            Entity<ThreeWorld>[] bodies =
            [
                TestBodies.Ship<ThreeWorld>(shape, new Vector3D(0, 0, 0)),
                TestBodies.Ship<ThreeWorld>(shape, new Vector3D(1.5, 0, 0)),
                TestBodies.Ship<ThreeWorld>(shape, new Vector3D(0.75, 1.3, 0)),
            ];

            SeparateWithinAFewTicks<ThreeWorld>(space, bodies);
        }

        [TestMethod]
        public void StepBodies_CollinearOverlappingCapsules_StayFiniteAndSeparateWithinAFewTicks()
        {
            using WorldLifetime<CollinearWorld> world = Ecs.CreateWorld<CollinearWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Capsule(Vector3.UnitZ, 1, 0.5f);
            Entity<CollinearWorld>[] bodies = [TestBodies.Ship<CollinearWorld>(shape), TestBodies.Ship<CollinearWorld>(shape, new Vector3D(0, 0, 1))];

            SeparateWithinAFewTicks<CollinearWorld>(space, bodies);
        }

        [TestMethod]
        public void StepBodies_CapsuleOverlappingTheEndOfALongCollinearOne_IsPushedOutSidewaysInOneTick()
        {
            foreach (Vector3 direction in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1, -2, 3)) })
            foreach (float along in new[] { 0.5f, -20.5f })
            {
                string what = $"along {direction}, mover at {along}";
                using WorldLifetime<LongCapsuleWorld> world = Ecs.CreateWorld<LongCapsuleWorld>();
                var space = new PhysicsSpace();
                Entity<LongCapsuleWorld> rod = TestBodies.Rock<LongCapsuleWorld>(space.Shapes.Capsule(direction, 10, 0.5f), new Vector3D(0, 0, 0) + direction * -10);
                Entity<LongCapsuleWorld> mover = TestBodies.Ship<LongCapsuleWorld>(space.Shapes.Capsule(direction, 1, 0.5f), new Vector3D(0, 0, 0) + direction * along);

                Assert.HasCount(1, RunTick<LongCapsuleWorld>(space, 0.1), what);

                Assert.IsGreaterThanOrEqualTo(-0.01f, space.Gap(rod, mover), what);
            }
        }

        /// <summary>A sphere, a capsule square to the X axis or a box, each reaching 1 m along X from its origin.</summary>
        private static int Unit(PhysicsSpace space, string kind) => kind switch
        {
            "sphere" => space.Shapes.Sphere(1),
            "capsule" => space.Shapes.Capsule(Vector3.UnitZ, 1, 1),
            _ => space.Shapes.Box(new Vector3(1)),
        };

        private static void SeparateWithinAFewTicks<TWorld>(PhysicsSpace space, Entity<TWorld>[] bodies) where TWorld : struct, IWorld
        {
            for (int tick = 1; tick <= 5; tick++)
            {
                RunTick<TWorld>(space, 0.1);
                foreach (Entity<TWorld> body in bodies)
                {
                    Vector3D position = body.Position();
                    Assert.IsTrue(double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z), $"tick {tick}: position {position}");
                    Assert.IsTrue(float.IsFinite(body.Linear().Length()), $"tick {tick}: velocity {body.Linear()}");
                }
            }

            for (int first = 0; first < bodies.Length; first++)
                for (int second = first + 1; second < bodies.Length; second++)
                    Assert.IsGreaterThanOrEqualTo(-0.01f, space.Gap(bodies[first], bodies[second]), $"bodies {first} and {second}");
        }

        private readonly struct SharedWorld : IWorld;

        private readonly struct WallWorld : IWorld;

        private readonly struct ThreeWorld : IWorld;

        private readonly struct CollinearWorld : IWorld;

        private readonly struct LongCapsuleWorld : IWorld;
    }

    [TestClass]
    public class Writes
    {
        [TestMethod]
        public void StepBodies_ImmovableBodyHit_IsUnchangedByteForByte()
        {
            using WorldLifetime<StillWorld> world = Ecs.CreateWorld<StillWorld>();
            var space = new PhysicsSpace();
            Entity<StillWorld> rock = TestBodies.Rock<StillWorld>(space.Shapes.Box(new Vector3(1, 2, 3), restitution: 1, friction: 1), new Vector3D(0.1, 0.2, 0.3), 5, 7);
            Quaternion turned = Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.1f);
            rock.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
            int ball = space.Shapes.Sphere(1, friction: 1);
            TestBodies.Ship<StillWorld>(ball, new Vector3D(-6, 0.5, 0), new Vector3(100, 0, 0));
            TestBodies.Ship<StillWorld>(ball, new Vector3D(0.3, 0.2, 0.3));
            byte[][] before = Components(rock);

            Assert.IsGreaterThanOrEqualTo(2, RunTick<StillWorld>(space, 0.1).Count);
            byte[][] after = Components(rock);
            for (int index = 0; index < before.Length; index++) Assert.AreSequenceEqual(before[index], after[index], $"component {index}");
        }

        [TestMethod]
        public void StepBodies_BodyAwayFromTheContacts_IsBitIdenticalToARunWithoutTheOthers()
        {
            byte[][] alone, withOthers;
            using (WorldLifetime<AloneWorld> world = Ecs.CreateWorld<AloneWorld>())
            {
                var space = new PhysicsSpace();
                Entity<AloneWorld> body = Lonely<AloneWorld>(space);
                for (int tick = 0; tick < 3; tick++) RunTick<AloneWorld>(space, 0.1);
                alone = Motion(body);
            }

            using (WorldLifetime<CrowdWorld> world = Ecs.CreateWorld<CrowdWorld>())
            {
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1, restitution: 0.5f);
                TestBodies.Ship<CrowdWorld>(shape, new Vector3D(-5, 0, 0), new Vector3(100, 0, 0));
                TestBodies.Ship<CrowdWorld>(shape, new Vector3D(5, 0, 0), new Vector3(-100, 0, 0));
                TestBodies.Rock<CrowdWorld>(shape, new Vector3D(0, 20, 0));
                TestBodies.Ship<CrowdWorld>(shape, new Vector3D(0, 10, 0), new Vector3(0, 100, 0));
                Entity<CrowdWorld> body = Lonely<CrowdWorld>(space);
                for (int tick = 0; tick < 3; tick++) RunTick<CrowdWorld>(space, 0.1);
                withOthers = Motion(body);
            }

            for (int index = 0; index < alone.Length; index++) Assert.AreSequenceEqual(alone[index], withOthers[index], $"component {index}");
        }

        private static Entity<TWorld> Lonely<TWorld>(PhysicsSpace space) where TWorld : struct, IWorld
        {
            Entity<TWorld> body = TestBodies.Ship<TWorld>(space.Shapes.Box(new Vector3(1, 2, 3)), new Vector3D(500, -300, 200), new Vector3(3, -4, 5), mass: 7, inertia: 2);
            body.Set(new AngularVelocityComponent { X = 0.5f, Y = -1, Z = 2 });
            return body;
        }

        private static byte[][] Components<TEntity>(TEntity body) where TEntity : struct, IEntity =>
            [Bytes(body.Read<PositionComponent>()), Bytes(body.Read<RotationComponent>()), Bytes(body.Read<ShapeComponent>()), Bytes(body.Read<CollisionFilterComponent>())];

        private static byte[][] Motion<TEntity>(TEntity body) where TEntity : struct, IEntity =>
            [Bytes(body.Read<PositionComponent>()), Bytes(body.Read<RotationComponent>()), Bytes(body.Read<LinearVelocityComponent>()), Bytes(body.Read<AngularVelocityComponent>())];

        private static byte[] Bytes<T>(T value) where T : struct => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref value)).ToArray();

        private readonly struct StillWorld : IWorld;

        private readonly struct AloneWorld : IWorld;

        private readonly struct CrowdWorld : IWorld;
    }

    [TestClass]
    public class IndexOfATurningBody
    {
        [TestMethod]
        public void StepBodies_LongBodyTurnsAQuarterInATick_BulletsMeetItAsItWasAndRaysAsItIs()
        {
            using WorldLifetime<TurningWorld> world = Ecs.CreateWorld<TurningWorld>();
            var space = new PhysicsSpace();
            Entity<TurningWorld> bar = TestBodies.Ship<TurningWorld>(space.Shapes.Box(new Vector3(10, 1, 1)), mass: 1e6, inertia: 1e8f);
            AngularVelocityComponent.Of(bar).Z = MathF.PI / 2 / 0.1f;
            Entity<TurningWorld> bullet = TestBodies.Bullet<TurningWorld>(new Vector3D(8, -20, 0), new Vector3(0, 400, 0));

            space.StepBodies<TurningWorld>(0.1);

            Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(-20, 8, 0), Vector3.UnitX, 40), out RayHit hit), "a ray past the middle, where the end of the bar is now");
            Assert.AreEqual((Entity)bar, hit.Entity);
            space.StepInterceptors<TurningWorld>();
            space.StepParticles<TurningWorld>();
            Contact contact = space.Contacts.All().Single();
            Assert.AreEqual((Entity)bullet, contact.A, "a bullet through where the end of the bar was");
            Assert.AreEqual(-1, contact.PointY, 0.02);
        }

        private readonly struct TurningWorld : IWorld;
    }

    [TestClass]
    public class IndexAfterResponse
    {
        [TestMethod]
        public void StepBodies_BodyPushedBeyondItsSweptBounds_IsStillFoundInTheIndex()
        {
            using WorldLifetime<PushedWorld> world = Ecs.CreateWorld<PushedWorld>();
            var space = new PhysicsSpace();
            Entity<PushedWorld> ball = TestBodies.Ship<PushedWorld>(space.Shapes.Sphere(1));
            TestBodies.Rock<PushedWorld>(space.Shapes.Box(new Vector3(1)), new Vector3D(1.1, 0, 0));

            space.StepBodies<PushedWorld>(0.1);

            Assert.AreEqual(-0.9, ball.Position().X, 1e-4);
            var found = new Collect([]);
            space.BodyTree.QueryBox(new Bounds(new Double3(-1.8, -0.1, -0.1), new Double3(-1.5, 0.1, 0.1)), ref found);
            Assert.Contains(EntryOf(space, ball), found.Items, "the pushed ball reaches past the bounds it was swept with, [-1, 1]");
        }

        private struct Collect(List<int> items) : IBoxVisitor
        {
            public readonly List<int> Items = items;

            public readonly void Visit(int item) => Items.Add(item);
        }

        private readonly struct PushedWorld : IWorld;
    }

    [TestClass]
    public class Scale
    {
        [TestMethod]
        public void StepBodies_PairFarFromTheOrigin_BehavesAsTheSamePairAtTheOrigin()
        {
            var near = Oblique<NearWorld>(new Vector3D(0, 0, 0));
            var far = Oblique<FarWorld>(new Vector3D(1e9, -1e9, 1e9));

            Assert.AreEqual(near.Contact.Time, far.Contact.Time, 1e-5f);
            var nearNormal = new Vector3(near.Contact.NormalX, near.Contact.NormalY, near.Contact.NormalZ);
            TestPrimitives.AreNear(nearNormal, new Vector3(far.Contact.NormalX, far.Contact.NormalY, far.Contact.NormalZ), 1e-5f, "normal");
            TestPrimitives.AreNear(near.LinearA, far.LinearA, 1e-3f, "A's velocity");
            TestPrimitives.AreNear(near.AngularB, far.AngularB, 1e-3f, "B's spin");
            TestPrimitives.AreNear(near.OffsetA, far.OffsetA, 1e-3f, "A's end position");
            TestPrimitives.AreNear(near.OffsetB, far.OffsetB, 1e-3f, "B's end position");
        }

        [TestMethod]
        public void StepBodies_HundredKilometreSphereHitByAOneMetreBody_ReportsTheContactAtItsSurface()
        {
            using WorldLifetime<HugeWorld> world = Ecs.CreateWorld<HugeWorld>();
            var space = new PhysicsSpace();
            Entity<HugeWorld> moon = TestBodies.Rock<HugeWorld>(space.Shapes.Sphere(1e5f));
            Entity<HugeWorld> ship = TestBodies.Ship<HugeWorld>(space.Shapes.Sphere(0.5f), new Vector3D(1e5 + 50, 0, 0), new Vector3(-1000, 0, 0));

            space.StepBodies<HugeWorld>(0.1);

            // The frame is a 100 km body's size from its origin, so the stop tolerance is 4e-7 of that reach: about 4 cm, not the 8 mm float resolution.
            Contact contact = space.Contacts.All().Single();
            Assert.AreEqual(0.495f, contact.Time, 0.08f / 100);
            Assert.AreEqual(1e5, contact.PointX, 0.08);
            Assert.IsGreaterThanOrEqualTo(-0.08f, space.Gap(moon, ship));
        }

        private static (Contact Contact, Vector3 OffsetA, Vector3 OffsetB, Vector3 LinearA, Vector3 AngularB) Oblique<TWorld>(Vector3D origin) where TWorld : struct, IWorld
        {
            using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1, restitution: 0.5f, friction: 0.5f);
            Entity<TWorld> a = TestBodies.Ship<TWorld>(shape, origin + new Vector3(-5, 0.8f, 0.3f), new Vector3(100, 0, 0), mass: 2);
            Entity<TWorld> b = TestBodies.Ship<TWorld>(space.Shapes.Box(new Vector3(1, 2, 1), friction: 0.5f), origin + new Vector3(5, 0, 0), new Vector3(-50, 0, 0), mass: 3);

            space.StepBodies<TWorld>(0.1);

            return (space.Contacts.All().Single(), a.Position() - origin, b.Position() - origin, a.Linear(), b.Angular());
        }

        private readonly struct NearWorld : IWorld;

        private readonly struct FarWorld : IWorld;

        private readonly struct HugeWorld : IWorld;
    }

    [TestClass]
    public class RotationInSweeps
    {
        [TestMethod]
        public void StepBodies_HitCausedOnlyBySpin_IsFoundOnTheNextTickAsAnOverlap()
        {
            using WorldLifetime<SpinOnlyWorld> world = Ecs.CreateWorld<SpinOnlyWorld>();
            var space = new PhysicsSpace();
            Entity<SpinOnlyWorld> bar = TestBodies.Ship<SpinOnlyWorld>(space.Shapes.Box(new Vector3(5, 0.2f, 0.2f)));
            bar.Set(new AngularVelocityComponent { Z = MathF.PI / 2 / 0.1f });
            TestBodies.Rock<SpinOnlyWorld>(space.Shapes.Sphere(0.5f), new Vector3D(0, 3, 0));

            Assert.IsEmpty(RunTick<SpinOnlyWorld>(space, 0.1), "the sweep keeps the start rotation");

            space.StepBodies<SpinOnlyWorld>(0.1);
            Contact overlap = space.Contacts.All().Single();
            Assert.AreEqual(0f, overlap.Time);
            Assert.IsGreaterThan(0.5f, overlap.Depth);
        }

        private readonly struct SpinOnlyWorld : IWorld;
    }

    [TestClass]
    public class EqualTimes
    {
        [TestMethod]
        public void StepBodies_ContactsAtTheSameTime_AreListedInEntryOrderAndAllResolved()
        {
            using WorldLifetime<TieWorld> world = Ecs.CreateWorld<TieWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            Entity<TieWorld> middle = TestBodies.Ship<TieWorld>(shape, mass: 1e9);
            // Spawned in an order the index does not visit them in, so the list order shows the sort and not the search.
            Vector3[] from = [Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitY];
            Entity<TieWorld>[] ring = [.. from.Select(direction => (Entity<TieWorld>)TestBodies.Ship<TieWorld>(shape, new Vector3D(0, 0, 0) + direction * 5, direction * -100))];

            space.StepBodies<TieWorld>(0.1);

            List<Contact> contacts = space.Contacts.All();
            Assert.HasCount(6, contacts, "a body's contacts at the same time are not later than its first, so none is dropped");
            Assert.IsTrue(contacts.All(contact => contact.Time == contacts[0].Time));
            int[] keys = [.. contacts.Select(contact => EntryOf(space, contact.A) * 1000 + EntryOf(space, contact.B))];
            Assert.AreSequenceEqual(keys.Order().ToArray(), keys, "equal times are ordered by the pair's entries");
            foreach (Entity<TieWorld> body in ring) Assert.AreEqual(0f, body.Linear().Length(), 1e-3f, "each one stopped");
            Assert.IsLessThan(1e-5f, middle.Linear().Length(), "the heavy middle barely moves");
        }

        private readonly struct TieWorld : IWorld;
    }

    /// <summary>The index of <paramref name="body"/>'s entry in the space's body list for the current tick.</summary>
    private static int EntryOf(PhysicsSpace space, Entity body)
    {
        for (int index = 0; index < space.BodyCount; index++)
        {
            if (space.Bodies[index].Entity == body) return index;
        }

        throw new AssertFailedException($"{body} has no entry");
    }
}
