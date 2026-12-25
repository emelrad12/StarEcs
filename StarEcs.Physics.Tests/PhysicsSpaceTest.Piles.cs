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

        private static Vector3 Momentum(List<Entity<CloudWorld>> bodies) => bodies.Aggregate(Vector3.Zero, (sum, body) => sum + body.Linear());

        private static double Energy(List<Entity<CloudWorld>> bodies) => bodies.Sum(body => 0.5 * body.Linear().LengthSquared() + 0.2 * body.Angular().LengthSquared());

        private static void AreNear(Vector3 expected, Vector3 actual, float tolerance, string what) => TestPrimitives.AreNear(expected, actual, tolerance, what);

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

        private readonly struct CloudWorld : IWorld;
    }

    /// <summary>
    /// A square bucket, 10 m wide inside, open at +Z, with cubes of 1 m and 1 kg in it, and what a test asks about them: how they move in the frame of the bucket.
    /// </summary>
    private sealed class Bucket<TWorld> where TWorld : struct, IWorld
    {
        private const float Inside = 5, Wall = 0.5f, Half = 0.5f;

        private readonly PhysicsSpace _space = new();
        private readonly float _mass;

        internal Bucket(Vector3 velocity, int cubesPerSide, int layers, float spacing, float mass = 1e6f)
        {
            _mass = mass;
            const float middle = Inside + Wall, whole = Inside + 2 * Wall;
            int hull = _space.Shapes.Register(new ShapeDefinition(new[]
            {
                Primitive.Box(new Vector3(0, 0, -middle), Quaternion.Identity, new Vector3(whole, whole, Wall)),
                Primitive.Box(new Vector3(-middle, 0, 0), Quaternion.Identity, new Vector3(Wall, whole, whole)), Primitive.Box(new Vector3(middle, 0, 0), Quaternion.Identity, new Vector3(Wall, whole, whole)),
                Primitive.Box(new Vector3(0, -middle, 0), Quaternion.Identity, new Vector3(whole, Wall, whole)), Primitive.Box(new Vector3(0, middle, 0), Quaternion.Identity, new Vector3(whole, Wall, whole)),
            }, 0.2f, 0.4f));
            int cube = _space.Shapes.Box(new Vector3(Half), restitution: 0.2f, friction: 0.4f);
            Hull = TestBodies.Ship<TWorld>(hull, velocity: velocity, mass: mass, inertia: 30 * mass);

            var random = new Random(5);
            for (int layer = 0; layer < layers; layer++)
            for (int index = 0; index < cubesPerSide * cubesPerSide; index++)
            {
                float middleCube = (cubesPerSide - 1) / 2f;
                var at = new Vector3D((index % cubesPerSide - middleCube) * spacing, (index / cubesPerSide - middleCube) * spacing, -Inside + Half + 0.02 + layer * spacing);
                // Cubes with room around them drift about before they lie down.
                Vector3 drift = spacing > 1.1f ? new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 0.2f : Vector3.Zero;
                Cubes.Add(TestBodies.Ship<TWorld>(cube, at, velocity + drift, inertia: 1f / 6));
            }
        }

        internal Entity<TWorld> Hull { get; }

        internal List<Entity<TWorld>> Cubes { get; } = [];

        /// <summary>
        /// Runs ticks with the bucket thrusting toward its open side, and gives the farthest any cube then is from where it was in the bucket, and how far a cube
        /// moved in it per tick on average.
        /// </summary>
        internal (float Farthest, float PerTick) Run(double seconds, double duration, float acceleration)
        {
            Vector3[] first = [.. Cubes.Select(At)], last = [.. first];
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

        /// <summary>Where a cube is in the frame of the bucket.</summary>
        internal Vector3 At(Entity<TWorld> cube) => Vector3.Transform(cube.Position() - Hull.Position(), Quaternion.Conjugate(Hull.Rotation()));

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
