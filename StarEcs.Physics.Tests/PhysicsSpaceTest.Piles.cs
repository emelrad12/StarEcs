using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Bodies that lie against one another. A push on one goes through it to the others in the same tick, so what lies in a hull moves with the hull, however fast
/// the hull goes, and what is stacked stands.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class Piles
    {
        /// <summary>The inertia of a box of 1 kg that is 2 m by 2 m by 10 m.</summary>
        private static readonly Vector3 _longBoxInertia = new Vector3(26, 26, 2) / 3;

        [TestMethod]
        public void StepBodies_BucketOfCubesUnderThrustThenCoasting_HoldsThemStill()
        {
            foreach ((double seconds, float speed) in new[] { (0.02, 0f), (0.05, 0f), (0.1, 0f), (0.2, 0f), (0.1, 300f), (0.2, 300f) })
            {
                string what = $"ticks of {seconds} s at {speed} m/s";
                using WorldLifetime<BucketWorld> world = Ecs.CreateWorld<BucketWorld>();
                var bucket = new Bucket<BucketWorld>(new Vector3(speed, 0, 0), cubesPerSide: 4, layers: 3, spacing: 1.3f);

                bucket.Run(seconds, duration: 8, acceleration: 2);
                (float pushed, float pushedStep) = bucket.Run(seconds, duration: 6, acceleration: 2);
                bucket.AssertHoldsItsCubes(what);
                (float coasted, float coastedStep) = bucket.Run(seconds, duration: 6, acceleration: 0);
                bucket.AssertHoldsItsCubes(what);

                Assert.IsLessThan(0.05f, pushed, $"{what}: how far a cube shifts in the bucket in 6 s of thrust");
                Assert.IsLessThan(0.002f, pushedStep, $"{what}: how far the cubes shift in the bucket in a tick of thrust, on average");
                Assert.IsLessThan(0.1f, coasted, $"{what}: how far a cube shifts in the bucket in 6 s without thrust");
                Assert.IsLessThan(0.002f, coastedStep, $"{what}: how far the cubes shift in the bucket in a tick without thrust, on average");
            }
        }

        [TestMethod]
        public void StepBodies_ColumnOfNineUnderThrustThenCoasting_StandsAndStaysWhole()
        {
            foreach (double seconds in new[] { 0.05, 0.1 })
            {
                string what = $"ticks of {seconds} s";
                using WorldLifetime<ColumnWorld> world = Ecs.CreateWorld<ColumnWorld>();
                var bucket = new Bucket<ColumnWorld>(Vector3.Zero, cubesPerSide: 1, layers: 9, spacing: 1.02f);

                bucket.Run(seconds, duration: 5, acceleration: 2);
                (float pushed, _) = bucket.Run(seconds, duration: 5, acceleration: 2);
                (float coasted, _) = bucket.Run(seconds, duration: 5, acceleration: 0);

                Assert.IsLessThan(0.02f, pushed, $"{what}: under thrust");
                Assert.IsLessThan(0.03f * 5, coasted, $"{what}: after the thrust ended, when nothing holds the column together, it drifts apart at under 3 cm/s");
                bucket.AssertHoldsItsCubes(what);
            }
        }

        [TestMethod]
        public void StepBodies_ColumnOfThirtyUnderThrust_ComesToRest()
        {
            using WorldLifetime<TallColumnWorld> world = Ecs.CreateWorld<TallColumnWorld>();
            var bucket = new Bucket<TallColumnWorld>(Vector3.Zero, cubesPerSide: 1, layers: 30, spacing: 1.02f);

            bucket.Run(0.1, duration: 15, acceleration: 2);
            (float shifted, float perTick) = bucket.Run(0.1, duration: 5, acceleration: 2);

            Assert.IsLessThan(0.4f, shifted, "how far a cube shifts in 5 s");
            Assert.IsLessThan(0.005f, perTick, "how far the cubes shift in a tick, on average");
            bucket.AssertHoldsItsCubes("a column of thirty");
        }

        [TestMethod]
        public void StepBodies_LightBucketOfCubes_GoesAsFastAsTheThrustMovesThemAll()
        {
            using WorldLifetime<LightBucketWorld> world = Ecs.CreateWorld<LightBucketWorld>();
            // The bucket weighs 100 kg and its 48 cubes 1 kg each.
            var bucket = new Bucket<LightBucketWorld>(Vector3.Zero, cubesPerSide: 4, layers: 3, spacing: 1.3f, mass: 100);

            bucket.Run(0.1, duration: 10, acceleration: 2);

            float expected = 2 * 100 * 10f / 148;
            Assert.AreEqual(expected, bucket.Hull.Linear().Z, 0.01f * expected);
            foreach (Entity<LightBucketWorld> cube in bucket.Cubes) Assert.AreEqual(expected, cube.Linear().Z, 0.01f * expected);
        }

        [TestMethod]
        public void StepBodies_TurningBucket_TurnsItsCubesWithIt()
        {
            using WorldLifetime<TurningWorld> world = Ecs.CreateWorld<TurningWorld>();
            var bucket = new Bucket<TurningWorld>(Vector3.Zero, cubesPerSide: 4, layers: 1, spacing: 1.3f);
            bucket.Run(0.1, duration: 5, acceleration: 2);
            bucket.Hull.Set(new AngularVelocityComponent { Z = 0.2f });

            bucket.Run(0.1, duration: 3, acceleration: 2);
            (float shifted, _) = bucket.Run(0.1, duration: 6, acceleration: 2);

            // The floor drags them round by friction, which is ten times what they need to stay in place where they lie.
            Assert.IsLessThan(0.05f, shifted);
            foreach (Entity<TurningWorld> cube in bucket.Cubes) Assert.AreEqual(0.2f, Vector3.Transform(cube.Angular(), cube.Rotation()).Z, 0.005f);
        }

        [TestMethod]
        public void StepBodies_ThrustAgainstAWall_ReportsTheThrustAsTheImpulseOfEveryTick()
        {
            using WorldLifetime<LeanWorld> world = Ecs.CreateWorld<LeanWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<LeanWorld>(space.Shapes.Box(new Vector3(1, 10, 10)));
            Entity<LeanWorld> ship = TestBodies.Ship<LeanWorld>(space.Shapes.Box(new Vector3(1, 2, 3), restitution: 0.5f), new Vector3D(2.005, 0, 0), mass: 10, inertia: 40);

            for (int tick = 0; tick < 50; tick++)
            {
                ship.Set(new WrenchComponent { ForceX = -30 });
                Contact contact = RunTick<LeanWorld>(space, 0.1).Single();
                if (tick < 10) continue;
                Assert.AreEqual(0f, contact.Time, $"tick {tick}");
                Assert.AreEqual(3f, contact.NormalImpulse, 0.01f, $"tick {tick}: 30 N for 0.1 s");
            }

            Assert.AreEqual(2.0, ship.Position().X, 0.01);
            AreNear(Vector3.Zero, ship.Linear(), 1e-3f, "the ship lies still");
            AreNear(Vector3.Zero, ship.Angular(), 1e-3f, "and does not tip");
        }

        [TestMethod]
        public void StepBodies_PushAcrossAFloor_SlidesOnlyWhenItIsMoreThanFrictionHolds()
        {
            // Friction of half the 1 N that presses holds 0.5 N. Of 0.6 N the 0.1 N left moves 1 kg by 1.25 m in 5 s.
            foreach ((float push, double expected) in new[] { (0.3f, 0), (0.6f, 1.25) })
            {
                using WorldLifetime<FrictionWorld> world = Ecs.CreateWorld<FrictionWorld>();
                var space = new PhysicsSpace();
                TestBodies.Rock<FrictionWorld>(space.Shapes.Box(new Vector3(50, 50, 1), friction: 0.5f));
                Entity<FrictionWorld> box = TestBodies.Ship<FrictionWorld>(space.Shapes.Box(new Vector3(1, 1, 0.2f), friction: 0.5f), new Vector3D(0, 0, 1.2), inertia: 0.5f);

                for (int tick = 0; tick < 50; tick++)
                {
                    box.Set(new WrenchComponent { ForceX = push, ForceZ = -1 });
                    RunTick<FrictionWorld>(space, 0.1);
                }

                Assert.AreEqual(expected, box.Position().X, 0.01 + 0.04 * expected, $"{push} N");
            }
        }

        [TestMethod]
        public void StepBodies_BoxSpinningOnAFloorItIsPressedAgainst_IsStoppedByFriction()
        {
            using WorldLifetime<SpinWorld> world = Ecs.CreateWorld<SpinWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<SpinWorld>(space.Shapes.Box(new Vector3(50, 50, 1), friction: 0.5f));
            Entity<SpinWorld> box = TestBodies.Ship<SpinWorld>(space.Shapes.Box(new Vector3(1, 1, 0.2f), friction: 0.5f), new Vector3D(0, 0, 1.2), inertia: 0.5f);
            box.Set(new AngularVelocityComponent { Z = 2 });

            for (int tick = 0; tick < 50; tick++)
            {
                box.Set(new WrenchComponent { ForceZ = -1 });
                RunTick<SpinWorld>(space, 0.1);
            }

            AreNear(Vector3.Zero, box.Angular(), 1e-3f, "the box lies still");
            Assert.AreEqual(1.2, box.Position().Z, 0.01, "flat on the floor");
        }

        [TestMethod]
        public void StepBodies_BodiesNearButNotTouching_GoOnUntouchedWithNoContact()
        {
            using WorldLifetime<NearWorld> world = Ecs.CreateWorld<NearWorld>();
            var space = new PhysicsSpace();
            int box = space.Shapes.Box(Vector3.One);
            Entity<NearWorld> a = TestBodies.Ship<NearWorld>(box, velocity: new Vector3(3, 0, 0)), b = TestBodies.Ship<NearWorld>(box, new Vector3D(2.05, 0, 0), new Vector3(3, 0, 0));

            for (int tick = 0; tick < 10; tick++) Assert.IsEmpty(RunTick<NearWorld>(space, 0.1));

            Assert.AreEqual(3.0, a.Position().X, 1e-5);
            Assert.AreEqual(5.05, b.Position().X, 1e-5);
            Assert.AreEqual(new Vector3(3, 0, 0), a.Linear());
        }

        [TestMethod]
        public void StepBodies_HitOnOneEndOfARow_ReachesTheOtherEndInTheSameTick()
        {
            using WorldLifetime<RowWorld> world = Ecs.CreateWorld<RowWorld>();
            var space = new PhysicsSpace();
            int box = space.Shapes.Box(Vector3.One);
            var row = new List<Entity<RowWorld>>();
            for (int index = 0; index < 4; index++) row.Add(TestBodies.Ship<RowWorld>(box, new Vector3D(index * 2.005, 0, 0)));
            Entity<RowWorld> ram = TestBodies.Ship<RowWorld>(box, new Vector3D(-2.5, 0, 0), new Vector3(10, 0, 0));

            RunTick<RowWorld>(space, 0.1);

            // Five equal bodies that do not bounce share the speed of the first.
            foreach (Entity<RowWorld> body in row) Assert.AreEqual(2f, body.Linear().X, 0.3f);
            Assert.AreEqual(10f, row.Sum(body => body.Linear().X) + ram.Linear().X, 1e-3f, "their momentum");
        }

        [TestMethod]
        public void StepBodies_BodyOfAPileDestroyed_LeavesTheOthersLying()
        {
            using WorldLifetime<DestroyWorld> world = Ecs.CreateWorld<DestroyWorld>();
            var bucket = new Bucket<DestroyWorld>(Vector3.Zero, cubesPerSide: 1, layers: 4, spacing: 1.02f);
            bucket.Run(0.1, duration: 5, acceleration: 2);

            Ecs.Destroy(bucket.Cubes[1]);
            bucket.Cubes.RemoveAt(1);
            bucket.Run(0.1, duration: 5, acceleration: 2);
            (float shifted, _) = bucket.Run(0.1, duration: 3, acceleration: 2);

            Assert.IsLessThan(0.01f, shifted, "the two above came down onto the one below");
            Assert.AreEqual(-3.5f, bucket.At(bucket.Cubes[1]).Z, 0.03f);
            Assert.AreEqual(-2.5f, bucket.At(bucket.Cubes[2]).Z, 0.03f);
        }

        [TestMethod]
        public void StepBodies_BodyKnockedAsideInAHull_StopsAtAWallItWasNotFlyingToward()
        {
            using WorldLifetime<AsideWorld> world = Ecs.CreateWorld<AsideWorld>();
            var space = new PhysicsSpace();
            Entity<AsideWorld> hull = TestBodies.OpenHull<AsideWorld>(space);
            int cube = space.Shapes.Box(new Vector3(0.5f), restitution: 1);
            Entity<AsideWorld> lying = TestBodies.Ship<AsideWorld>(cube, new Vector3D(0, 1.5, -4.49), inertia: 1f / 6);
            // It goes 4 m, so it does not reach the wall itself. The cube that it hits leaves it twice as fast and has 3 m to the wall.
            TestBodies.Ship<AsideWorld>(cube, new Vector3D(0, -0.5, -4.49), new Vector3(0, 40, 0), mass: 100, inertia: 100f / 6);

            RunTick<AsideWorld>(space, 0.1);

            Assert.IsGreaterThan(60f, lying.Linear().Y);
            Assert.AreEqual(4.5f, hull.PlaceOf(lying).Y, 0.02f, "it ends the tick at the wall, not in it or beyond it");
        }

        [TestMethod]
        public void StepBodies_BodyTurnedAwayByAnother_PassesWhatWasOnItsOldPath()
        {
            using WorldLifetime<TurnedWorld> world = Ecs.CreateWorld<TurnedWorld>();
            var space = new PhysicsSpace();
            int ball = space.Shapes.Sphere(0.5f);
            // The rock is 3 cm away. When the ball touches it, it lies in the direction (0.454, 0.891), so the ball flies on along (0.891, -0.454) at 89 m/s.
            Entity<TurnedWorld> flying = TestBodies.Ship<TurnedWorld>(ball, velocity: new Vector3(100, 0, 0));
            TestBodies.Rock<TurnedWorld>(ball, new Vector3D(1.03 * 0.5, 1.03 * 0.866, 0));
            Entity<TurnedWorld> ahead = TestBodies.Ship<TurnedWorld>(space.Shapes.Box(new Vector3(0.5f)), new Vector3D(5, 0, 0));

            List<Contact> contacts = RunTick<TurnedWorld>(space, 0.1);

            Assert.HasCount(1, contacts, "only the one with the rock");
            AreNear(new Vector3(79.4f, -40.4f, 0), flying.Linear(), 0.2f, "it flies on past the other");
            Assert.AreEqual(8, flying.Position().X, 0.1);
            Assert.AreEqual(new Vector3D(5, 0, 0), ahead.Position());
            Assert.AreEqual(Vector3.Zero, ahead.Linear());
        }

        [TestMethod]
        public void StepBodies_BodyTurnedAsideByAnother_HitsAWallWhereItGetsTo()
        {
            using WorldLifetime<ElsewhereWorld> world = Ecs.CreateWorld<ElsewhereWorld>();
            var space = new PhysicsSpace();
            int ball = space.Shapes.Sphere(0.5f);
            Entity<ElsewhereWorld> flying = TestBodies.Ship<ElsewhereWorld>(ball, velocity: new Vector3(100, 0, 0));
            TestBodies.Rock<ElsewhereWorld>(ball, new Vector3D(1.03 * 0.5, 1.03 * 0.866, 0));
            Entity<ElsewhereWorld> wall = TestBodies.Ship<ElsewhereWorld>(space.Shapes.Box(new Vector3(0.5f, 5, 5)), new Vector3D(5, 0, 0), mass: 1e6, inertia: 1e7f);

            Contact contact = RunTick<ElsewhereWorld>(space, 0.1).Single(contact => contact.A == (Entity)wall || contact.B == (Entity)wall);

            Assert.AreEqual(4.5, contact.PointX, 0.02);
            Assert.AreEqual(-3.94 * 40.4 / 79.4, contact.PointY, 0.05, "4 m ahead of the ball's start it is as much lower as the rock turned it");
            Assert.AreEqual(0.5, contact.Time, 0.01);
            Assert.AreEqual(79.4f, contact.ClosingSpeed, 0.2f);
            Assert.AreEqual(79.4f, contact.NormalImpulse, 0.2f);
            Assert.AreEqual(4.0, flying.Position().X, 0.02);
            AreNear(new Vector3(0, -40.4f, 0), flying.Linear(), 0.2f, "it slides along the smooth wall");
        }

        [TestMethod]
        public void StepBodies_HardHitElsewhereInAPile_LeavesAColumnAsItIs()
        {
            float[] without = ShiftsAfterAHit<CalmWorld>(settling: 10, height: 0), with = ShiftsAfterAHit<JoltWorld>(settling: 10, height: 2);

            for (int tick = 0; tick < without.Length; tick++) Assert.AreEqual(without[tick], with[tick], 5e-5f, $"tick {tick}: how far a cube of the column moves in it");
        }

        [TestMethod]
        public void StepBodies_HardHitByABodyThatWasNearThePile_HardlyMovesAColumn()
        {
            // By then the column moves by at most 0.2 mm a tick on its own. If the hit made the pile forget its pushes, it would move by 1.1 mm.
            float[] shifts = ShiftsAfterAHit<NearJoltWorld>(settling: 20, height: 0.04f);

            Assert.IsLessThan(0.8e-3f, shifts.Max());
        }

        /// <summary>The lowest cube carries the column, and is what the thrust presses on. Pushing it out of the floor is no reason to forget what holds the others.</summary>
        [TestMethod]
        public void StepBodies_LowestOfAColumnKnockedIntoTheFloor_HardlyMovesTheOthers()
        {
            using WorldLifetime<SunkWorld> world = Ecs.CreateWorld<SunkWorld>();
            var bucket = new Bucket<SunkWorld>(Vector3.Zero, cubesPerSide: 1, layers: 9, spacing: 1.02f);
            bucket.Run(0.1, duration: 20, acceleration: 20);
            PositionComponent lowest = bucket.Cubes[0].Read<PositionComponent>();
            bucket.Cubes[0].Set(lowest with { Z = lowest.Z - 0.03 });
            Vector3[] before = [.. bucket.Cubes.Skip(1).Select(bucket.At)];

            for (int tick = 0; tick < 10; tick++)
            {
                bucket.Run(0.1, duration: 0.1, acceleration: 20);
                float farthest = bucket.Cubes.Skip(1).Zip(before, (cube, at) => Vector3.Distance(bucket.At(cube), at)).Max();
                Assert.IsLessThan(0.008f, farthest, $"tick {tick}: how far a cube of the column is from where it lay");
            }
        }

        [TestMethod]
        public void StepBodies_BodySpawnedInsideOneOfTwoNearEachOther_PushesAllThreeApart()
        {
            using WorldLifetime<SqueezeWorld> world = Ecs.CreateWorld<SqueezeWorld>();
            var space = new PhysicsSpace();
            int box = space.Shapes.Box(Vector3.One);
            Entity<SqueezeWorld> middle = TestBodies.Ship<SqueezeWorld>(box), beside = TestBodies.Ship<SqueezeWorld>(box, new Vector3D(2.05, 0, 0));
            Entity<SqueezeWorld> spawned = TestBodies.Ship<SqueezeWorld>(box, new Vector3D(-1.6, 0, 0));

            RunTick<SqueezeWorld>(space, 0.1);

            Assert.IsGreaterThan(-0.05f, space.Gap(spawned, middle));
            Assert.IsGreaterThan(-0.05f, space.Gap(middle, beside), "the one in the middle was pushed 20 cm toward it");
        }

        [TestMethod]
        public void StepBodies_NearBodyTurnedIntoAnother_IsPushedOutAtOnce() => AssertIsPushedOutAtOnce<SwingWorld>(haveTouched: false);

        [TestMethod]
        public void StepBodies_TouchingBodyTurnedIntoAnother_IsPushedOutAtOnce() => AssertIsPushedOutAtOnce<TouchingSwingWorld>(haveTouched: true);

        private static void AssertIsPushedOutAtOnce<TWorld>(bool haveTouched) where TWorld : struct, IWorld
        {
            using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
            var space = new PhysicsSpace();
            int cube = space.Shapes.Box(new Vector3(0.5f));
            Entity<TWorld> beam = TestBodies.Ship<TWorld>(space.Shapes.Box(new Vector3(4, 0.5f, 0.5f))), box = TestBodies.Ship<TWorld>(cube, new Vector3D(0, haveTouched ? 1 : 1.04, 0));
            // This one presses on the beam from the other side, so the three are a pile.
            Entity<TWorld> presser = TestBodies.Ship<TWorld>(cube, new Vector3D(3, -1, 0));
            for (int tick = 0; tick < 3; tick++)
            {
                presser.Set(new WrenchComponent { ForceY = 0.01f });
                if (haveTouched) box.Set(new WrenchComponent { ForceY = -0.01f });
                RunTick<TWorld>(space, 0.1);
            }

            beam.Set(new RotationComponent { Z = MathF.Sin(MathF.PI / 4), W = MathF.Cos(MathF.PI / 4) });
            Assert.IsLessThan(-0.9f, space.Gap(beam, box), "the beam now goes through the box");
            RunTick<TWorld>(space, 0.1);

            Assert.IsGreaterThan(-0.05f, space.Gap(beam, box));
        }

        [TestMethod]
        public void StepBodies_ThrustIntoACorner_ReportsTheImpulseAlongTheNormalOnly()
        {
            using WorldLifetime<CornerPushWorld> world = Ecs.CreateWorld<CornerPushWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<CornerPushWorld>(space.Shapes.Register(new ShapeDefinition(new[]
            {
                Primitive.Box(new Vector3(-1, 0, 0), Quaternion.Identity, new Vector3(1, 10, 10)), Primitive.Box(new Vector3(0, 0, -1), Quaternion.Identity, new Vector3(10, 10, 1)),
            }, 0, 0)));
            Entity<CornerPushWorld> ship = TestBodies.Ship<CornerPushWorld>(space.Shapes.Box(Vector3.One), new Vector3D(1.005, 0, 1.005));

            for (int tick = 0; tick < 50; tick++)
            {
                ship.Set(new WrenchComponent { ForceX = -40, ForceZ = -30 });
                Contact contact = RunTick<CornerPushWorld>(space, 0.1).Single();
                if (tick < 10) continue;
                Assert.AreEqual(-1f, contact.NormalX, 1e-3f, "the wall pushes harder than the floor");
                Assert.AreEqual(4f, contact.NormalImpulse, 0.02f, "40 N for 0.1 s");
            }
        }

        [TestMethod]
        public void StepBodies_CloudFallingInOnItself_KeepsItsMomentumAndGainsNoEnergy()
        {
            foreach (float restitution in new[] { 0, 0.5f, 1 })
            {
                using WorldLifetime<CloudWorld> world = Ecs.CreateWorld<CloudWorld>();
                var space = new PhysicsSpace();
                int ball = space.Shapes.Sphere(1, restitution, friction: 0.5f), box = space.Shapes.Box(new Vector3(0.8f), restitution, friction: 0.5f);
                var random = new Random(3);
                var bodies = new List<Entity<CloudWorld>>();
                for (int index = 0; index < 150; index++)
                {
                    // Cells of 3 m, so no two overlap at the start.
                    var at = new Vector3(index % 6 - 2.5f, index / 6 % 5 - 2, index / 30 - 2) * 3;
                    Vector3 velocity = -at * 0.8f + new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
                    bodies.Add(TestBodies.Ship<CloudWorld>(index % 2 == 0 ? ball : box, new Vector3D(at.X, at.Y, at.Z), velocity, inertia: 0.4f));
                }

                Vector3 momentum = Momentum(bodies);
                double energy = Energy(bodies);
                for (int tick = 0; tick < 60; tick++)
                {
                    RunTick<CloudWorld>(space, 0.1);
                    double after = Energy(bodies);
                    Assert.IsLessThanOrEqualTo(energy * 1.02, after, $"restitution {restitution}, tick {tick}");
                    energy = Math.Min(energy, after);
                }

                AreNear(momentum, Momentum(bodies), 0.01f, $"restitution {restitution}: momentum");
            }
        }

        [TestMethod]
        public void StepBodies_LongBoxesTumblingAgainstEachOther_GainNoEnergyInAnyTick()
        {
            // At 10 rad/s a box turns by a radian in a tick, and it is much harder to turn across its length than about it. So the same momentum can mean many
            // times the energy once the box has turned, and a step that mixes up the two rotations makes it spin faster from tick to tick.
            using WorldLifetime<TumbleWorld> world = Ecs.CreateWorld<TumbleWorld>();
            var space = new PhysicsSpace();
            List<Entity<TumbleWorld>> bodies = TumblingPairs<TumbleWorld>(space, spin: 10);

            double energy = Energy();
            for (int tick = 0; tick < 20; tick++)
            {
                RunTick<TumbleWorld>(space, 0.1);
                double after = Energy();
                Assert.IsLessThanOrEqualTo(energy * 1.001, after, $"tick {tick}");
                energy = after;
            }

            double Energy() => bodies.Sum(body => 0.5 * body.Linear().LengthSquared() + 0.5 * Vector3.Dot(body.Angular() * body.Angular(), _longBoxInertia));
        }

        [TestMethod]
        public void StepBodies_LongBoxesTumblingAgainstEachOther_KeepTheirAngularMomentum()
        {
            foreach (float spin in new[] { 5f, 10f, 20f })
            {
                using WorldLifetime<TumbleMomentumWorld> world = Ecs.CreateWorld<TumbleMomentumWorld>();
                var space = new PhysicsSpace();
                List<Entity<TumbleMomentumWorld>> bodies = TumblingPairs<TumbleMomentumWorld>(space, spin);

                var errors = new List<float>();
                for (int tick = 0; tick < 10; tick++)
                {
                    (Vector3 Angular, Vector3 Linear)[] before = [.. bodies.Chunk(2).Select(pair => (AngularMomentum(pair), pair[0].Linear()))];
                    RunTick<TumbleMomentumWorld>(space, 0.1);
                    foreach ((Entity<TumbleMomentumWorld>[] pair, (Vector3 angular, Vector3 linear)) in bodies.Chunk(2).Zip(before))
                    {
                        if (pair[0].Linear() != linear) errors.Add((AngularMomentum(pair) - angular).Length() / angular.Length());
                    }
                }

                // Pushing an overlap apart moves the bodies without a speed, which shifts the momentum of a few pairs by more.
                errors.Sort();
                Assert.IsGreaterThan(200, errors.Count, $"{spin} rad/s: hits");
                Assert.IsLessThan(0.02f, errors[errors.Count / 2], $"{spin} rad/s: the median share of its angular momentum that a hit changed");
            }

            // Of the pair about the first body, whose own path adds nothing because the two have no momentum together.
            static Vector3 AngularMomentum(Entity<TumbleMomentumWorld>[] pair) =>
                Vector3.Cross(pair[1].Position() - pair[0].Position(), pair[1].Linear()) + Spin(pair[0]) + Spin(pair[1]);

            static Vector3 Spin(Entity<TumbleMomentumWorld> body) => Vector3.Transform(body.Angular() * _longBoxInertia, body.Rotation());
        }

        /// <summary>Pairs of boxes five times as long as they are wide, all of 1 kg, which tumble every way and meet at 6 m/s.</summary>
        private static List<Entity<TWorld>> TumblingPairs<TWorld>(PhysicsSpace space, float spin) where TWorld : struct, IWorld
        {
            int box = space.Shapes.Box(new Vector3(1, 1, 5), restitution: 0.1f, friction: 0.4f);
            var random = new Random(1);
            var bodies = new List<Entity<TWorld>>();
            for (int pair = 0; pair < 200; pair++)
            {
                Vector3 toOther = TestBodies.Direction(random);
                bodies.Add(Tumbling(new Vector3D(pair * 100, 0, 0), toOther * 3));
                bodies.Add(Tumbling(new Vector3D(pair * 100, 0, 0) + toOther * 7, toOther * -3));
            }

            return bodies;

            Entity<TWorld> Tumbling(Vector3D at, Vector3 velocity)
            {
                Entity<TWorld> body = TestBodies.Ship<TWorld>(box, at, velocity);
                Quaternion turned = TestBodies.Turn(random);
                Vector3 angular = TestBodies.Direction(random) * spin;
                body.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
                body.Set(new AngularVelocityComponent { X = angular.X, Y = angular.Y, Z = angular.Z });
                body.Set(new InertiaComponent { X = _longBoxInertia.X, Y = _longBoxInertia.Y, Z = _longBoxInertia.Z });
                return body;
            }
        }

        private static Vector3 Momentum(List<Entity<CloudWorld>> bodies) => bodies.Aggregate(Vector3.Zero, (sum, body) => sum + body.Linear());

        private static double Energy(List<Entity<CloudWorld>> bodies) => bodies.Sum(body => 0.5 * body.Linear().LengthSquared() + 0.2 * body.Angular().LengthSquared());

        private static void AreNear(Vector3 expected, Vector3 actual, float tolerance, string what) => TestPrimitives.AreNear(expected, actual, tolerance, what);

        /// <summary>
        /// How far a cube of a column of nine moves in a bucket under thrust, in each of five ticks. As they begin, another cube is thrown at the floor 4 m beside
        /// the column. It starts <paramref name="height"/> above the floor; there is none if that is zero. The bucket is much too heavy to feel it.
        /// </summary>
        private static float[] ShiftsAfterAHit<TWorld>(double settling, float height) where TWorld : struct, IWorld
        {
            using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
            var bucket = new Bucket<TWorld>(Vector3.Zero, cubesPerSide: 1, layers: 9, spacing: 1.02f);
            bucket.Run(0.1, duration: settling, acceleration: 2);
            if (height > 0) bucket.Add(new Vector3(4, 4, height - 4.5f), bucket.Hull.Linear());
            bucket.Run(0.1, duration: 0.1, acceleration: 2);
            if (height > 0) bucket.Cubes[^1].Set(new LinearVelocityComponent { Z = bucket.Hull.Linear().Z - 50 });
            return [.. Enumerable.Range(0, 5).Select(_ => bucket.Run(0.1, duration: 0.1, acceleration: 2, cubes: 9).Farthest)];
        }

        private readonly struct BucketWorld : IWorld;

        private readonly struct ColumnWorld : IWorld;

        private readonly struct TallColumnWorld : IWorld;

        private readonly struct LightBucketWorld : IWorld;

        private readonly struct TurningWorld : IWorld;

        private readonly struct LeanWorld : IWorld;

        private readonly struct FrictionWorld : IWorld;

        private readonly struct SpinWorld : IWorld;

        private readonly struct NearWorld : IWorld;

        private readonly struct RowWorld : IWorld;

        private readonly struct DestroyWorld : IWorld;

        private readonly struct AsideWorld : IWorld;

        private readonly struct TurnedWorld : IWorld;

        private readonly struct ElsewhereWorld : IWorld;

        private readonly struct CalmWorld : IWorld;

        private readonly struct JoltWorld : IWorld;

        private readonly struct NearJoltWorld : IWorld;

        private readonly struct SunkWorld : IWorld;

        private readonly struct SqueezeWorld : IWorld;

        private readonly struct SwingWorld : IWorld;

        private readonly struct TouchingSwingWorld : IWorld;

        private readonly struct CornerPushWorld : IWorld;

        private readonly struct CloudWorld : IWorld;

        private readonly struct TumbleWorld : IWorld;

        private readonly struct TumbleMomentumWorld : IWorld;
    }

    /// <summary>
    /// A square bucket, 10 m wide inside, open at +Z, with cubes of 1 m and 1 kg in it, and what a test asks about them: how they move in the frame of the bucket.
    /// </summary>
    private sealed class Bucket<TWorld> where TWorld : struct, IWorld
    {
        private const float Inside = 5, Wall = 0.5f, Half = 0.5f;

        private readonly PhysicsSpace _space = new();
        private readonly float _mass;
        private readonly int _cube;

        internal Bucket(Vector3 velocity, int cubesPerSide, int layers, float spacing, float mass = 1e6f)
        {
            _mass = mass;
            const float middle = Inside + Wall, whole = Inside + 2 * Wall;
            Vector3 acrossX = new(Wall, whole, whole), acrossY = new(whole, Wall, whole);
            int hull = _space.Shapes.Register(new ShapeDefinition(new[]
            {
                Primitive.Box(new Vector3(0, 0, -middle), Quaternion.Identity, new Vector3(whole, whole, Wall)),
                Primitive.Box(new Vector3(-middle, 0, 0), Quaternion.Identity, acrossX), Primitive.Box(new Vector3(middle, 0, 0), Quaternion.Identity, acrossX),
                Primitive.Box(new Vector3(0, -middle, 0), Quaternion.Identity, acrossY), Primitive.Box(new Vector3(0, middle, 0), Quaternion.Identity, acrossY),
            }, 0.2f, 0.4f));
            _cube = _space.Shapes.Box(new Vector3(Half), restitution: 0.2f, friction: 0.4f);
            Hull = TestBodies.Ship<TWorld>(hull, velocity: velocity, mass: mass, inertia: 30 * mass);

            var random = new Random(5);
            for (int layer = 0; layer < layers; layer++)
            for (int index = 0; index < cubesPerSide * cubesPerSide; index++)
            {
                float middleCube = (cubesPerSide - 1) / 2f;
                var at = new Vector3D((index % cubesPerSide - middleCube) * spacing, (index / cubesPerSide - middleCube) * spacing, -Inside + Half + 0.02 + layer * spacing);
                // Cubes with room around them drift about before they lie down.
                Vector3 drift = spacing > 1.1f ? new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 0.2f : Vector3.Zero;
                Cubes.Add(TestBodies.Ship<TWorld>(_cube, at, velocity + drift, inertia: 1f / 6));
            }
        }

        internal Entity<TWorld> Hull { get; }

        internal List<Entity<TWorld>> Cubes { get; } = [];

        /// <summary>
        /// Runs ticks with the bucket thrusting toward its open side, and gives the farthest any cube then is from where it was in the bucket, and how far a cube
        /// moved in it per tick on average.
        /// </summary>
        /// <param name="cubes">How many cubes to look at, from the first on; all if left out.</param>
        internal (float Farthest, float PerTick) Run(double seconds, double duration, float acceleration, int cubes = int.MaxValue)
        {
            Vector3[] first = [.. Cubes.Take(cubes).Select(At)], last = [.. first];
            int ticks = (int)Math.Round(duration / seconds);
            float moved = 0;
            for (int tick = 0; tick < ticks; tick++)
            {
                Hull.Set(new WrenchComponent { ForceZ = acceleration * _mass });
                RunTick<TWorld>(_space, seconds);
                for (int index = 0; index < last.Length; index++)
                {
                    Vector3 at = At(Cubes[index]);
                    moved += Vector3.Distance(at, last[index]);
                    last[index] = at;
                }
            }

            return (first.Zip(last, Vector3.Distance).Max(), moved / (ticks * last.Length));
        }

        /// <summary>Spawns one more cube at a place in the frame of the bucket.</summary>
        internal void Add(Vector3 at, Vector3 velocity) => Cubes.Add(TestBodies.Ship<TWorld>(_cube, Hull.Position() + at, velocity, inertia: 1f / 6));

        /// <summary>Where a cube is in the frame of the bucket.</summary>
        internal Vector3 At(Entity<TWorld> cube) => Hull.PlaceOf(cube);

        /// <summary>Asserts that every cube is in the bucket, and that no two of them overlap by more than contacts may.</summary>
        internal void AssertHoldsItsCubes(string what)
        {
            for (int index = 0; index < Cubes.Count; index++)
            {
                Vector3 at = At(Cubes[index]);
                Assert.IsLessThan(Inside, MathF.Max(MathF.Abs(at.X), MathF.Max(MathF.Abs(at.Y), -at.Z)), $"{what}: cube {index} is at {at}");
                for (int other = index + 1; other < Cubes.Count; other++) Assert.IsGreaterThan(-0.03f, _space.Gap(Cubes[index], Cubes[other]), $"{what}: cubes {index} and {other}");
            }
        }
    }
}
