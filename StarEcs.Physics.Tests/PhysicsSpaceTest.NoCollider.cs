using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Physics.MotionFixtures;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Bodies and particles whose archetype has no collider: the step moves them, and nothing hits or sees them. A body with a collider can also be switched off
/// while it lives, by taking it off every layer.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class NoCollider
    {
        private readonly PhysicsSpace _space = new();

        [TestMethod]
        public void StepBodies_BodiesWithoutAColliderAmongOthers_AreLeftOutOfTheIndex()
        {
            using WorldLifetime<MixedWorld> world = Ecs.CreateWorld<MixedWorld>();
            int shape = _space.Shapes.Sphere(1);
            var colliding = new List<Entity>();
            for (int index = 0; index < 150; index++)
            {
                TestBodies.Drifter<MixedWorld>(new Vector3D(index * 100, 1000, 0));
                colliding.Add(TestBodies.Ship<MixedWorld>(shape, new Vector3D(index * 100, 0, 0)));
                colliding.Add(TestBodies.Rock<MixedWorld>(shape, new Vector3D(index * 100, 500, 0)));
            }

            RunPhases<MixedWorld>(_space, 0.1);

            var indexed = new List<Entity>();
            for (int index = 0; index < _space.BodyCount; index++) indexed.Add(_space.Bodies[index].Entity);
            CollectionAssert.AreEquivalent(colliding, indexed);
        }

        [TestMethod]
        public void StepBodies_BodyWithoutAColliderBetweenTwoThatCollide_IsPassedThroughAndTheyStillMeet()
        {
            using WorldLifetime<BetweenWorld> world = Ecs.CreateWorld<BetweenWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity left = TestBodies.Ship<BetweenWorld>(shape, new Vector3D(-3, 0, 0), new Vector3(40, 0, 0));
            Entity<BetweenWorld, TestDrifter> between = TestBodies.Drifter<BetweenWorld>(velocity: new Vector3(0, 5, 0));
            Entity right = TestBodies.Ship<BetweenWorld>(shape, new Vector3D(3, 0, 0), new Vector3(-40, 0, 0));

            List<Contact> contacts = RunPhases<BetweenWorld>(_space, 0.1).Bodies;

            Assert.HasCount(1, contacts);
            CollectionAssert.AreEquivalent(new[] { left, right }, new[] { contacts[0].A, contacts[0].B });
            Assert.AreEqual(0.5, between.Position().Y, 1e-6);
            Assert.AreEqual(new Vector3(0, 5, 0), between.Linear());
        }

        [TestMethod]
        public void StepParticles_ParticlesWithoutAColliderAmongOthers_FlyThroughABodyToTheExactEndOfTheirPath()
        {
            using WorldLifetime<FlyWorld> world = Ecs.CreateWorld<FlyWorld>();
            const double seconds = 0.1;
            var random = new Random(5);
            TestBodies.Rock<FlyWorld>(_space.Shapes.Box(new Vector3(1, 1000, 1000)));
            var free = new List<(Entity<FlyWorld, TestSpark> Spark, Vector3D Start, Vector3 Velocity)>();
            var blocked = new List<Entity>();
            for (int index = 0; index < 200; index++)
            {
                var start = new Vector3D(-20 - random.NextDouble(), random.NextDouble() * 900, random.NextDouble() * 900);
                var velocity = new Vector3(900 + random.NextSingle() * 100, random.NextSingle() * 50, random.NextSingle() * 50);
                Entity<FlyWorld, TestSpark> spark = TestBodies.Spark<FlyWorld>(start, velocity, radius: 0.5f);
                blocked.Add(TestBodies.Bullet<FlyWorld>(start, velocity));
                // Holes in full pieces, a group of eight lanes with one live particle (64 to 71), a group with none (128 to 135), and a partial last piece.
                if (index % 7 == 2 || (index >= 64 && index < 71) || (index >= 128 && index < 136)) Ecs.Destroy(spark);
                else free.Add((spark, start, velocity));
            }

            const double sentinel = 987654.25;
            SparkTestQueries.WriteDeadSentinelsQuery<FlyWorld>(sentinel).Complete();
            _space.StepBodies<FlyWorld>(seconds);
            _space.StepInterceptors<FlyWorld>();
            foreach ((Entity<FlyWorld, TestSpark> spark, Vector3D start, _) in free) Assert.AreEqual(start, spark.Position(), $"{spark} waits for the particle phase");
            _space.StepParticles<FlyWorld>();

            CollectionAssert.AreEquivalent(blocked, _space.Contacts.All().Select(contact => contact.A).ToList());
            foreach ((Entity<FlyWorld, TestSpark> spark, Vector3D start, Vector3 velocity) in free)
            {
                Vector3 path = velocity * (float)seconds;
                Assert.AreEqual(new Vector3D(start.X + path.X, start.Y + path.Y, start.Z + path.Z), spark.Position(), $"{spark} ends its path, to the last bit");
                Assert.AreEqual(velocity, spark.Linear(), $"{spark} keeps its velocity");
            }

            var violations = new List<int>();
            SparkTestQueries.CheckDeadSentinelsQuery<FlyWorld>(sentinel, violations).Complete();
            Assert.IsEmpty(violations, $"Destroyed slots changed: {string.Join(", ", violations)}");
        }

        [TestMethod]
        public void StepInterceptors_ParticleWithoutAColliderInTheWay_IsNeitherHitNorATarget()
        {
            using WorldLifetime<TargetWorld> world = Ecs.CreateWorld<TargetWorld>();
            TestBodies.Spark<TargetWorld>(radius: 1);
            Entity target = TestBodies.Bullet<TargetWorld>(new Vector3D(5, 0, 0), radius: 1);
            Entity interceptor = TestBodies.Bullet<TargetWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), interceptor: true);

            _space.StepBodies<TargetWorld>(0.1);
            _space.StepInterceptors<TargetWorld>();

            Contact contact = _space.Contacts.All().Single();
            Assert.AreEqual((interceptor, target), (contact.A, contact.B));
            var hits = new RangeHit[4];
            Assert.AreEqual(1, _space.QueryParticleRange(new RangeQuery(0, 0, 0, 100, TestBodies.AllLayers, 0), hits));
            Assert.AreEqual(target, hits[0].Entity);
        }

        [TestMethod]
        public void RayCastAndQueryRange_BodyWithoutAColliderInFront_SeeOnlyTheOneBehind()
        {
            using WorldLifetime<SeenWorld> world = Ecs.CreateWorld<SeenWorld>();
            TestBodies.Drifter<SeenWorld>(new Vector3D(10, 0, 0));
            Entity seen = TestBodies.Ship<SeenWorld>(_space.Shapes.Sphere(1), new Vector3D(20, 0, 0));

            RunPhases<SeenWorld>(_space, 0.1);

            Assert.IsTrue(_space.RayCast(new Ray(0, 0, 0, Vector3.UnitX, 100, 0, TestBodies.AllLayers, 0), out RayHit hit));
            Assert.AreEqual(seen, hit.Entity);
            var hits = new RangeHit[4];
            Assert.AreEqual(1, _space.QueryRange(new RangeQuery(0, 0, 0, 100, TestBodies.AllLayers, 0), hits));
            Assert.AreEqual(seen, hits[0].Entity);
        }

        [TestMethod]
        public void StepBodies_ColliderTakenOffEveryLayerAndPutBack_CollidesOnlyWhileItIsOnOne()
        {
            using WorldLifetime<SwitchedWorld> world = Ecs.CreateWorld<SwitchedWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<SwitchedWorld, TestShip> ship = TestBodies.Ship<SwitchedWorld>(shape, layers: 0);
            TestBodies.Rock<SwitchedWorld>(shape, new Vector3D(1.5, 0, 0));

            int before = RunPhases<SwitchedWorld>(_space, 0.1).Bodies.Count;
            ship.Set(new CollisionFilterComponent { Layers = 1, Mask = 1 });
            int with = RunPhases<SwitchedWorld>(_space, 0.1).Bodies.Count;
            ship.Set(new PositionComponent());
            ship.Set(new CollisionFilterComponent { Mask = 1 });
            int after = RunPhases<SwitchedWorld>(_space, 0.1).Bodies.Count;

            Assert.AreEqual((0, 1, 0), (before, with, after));
        }

        private readonly struct MixedWorld : IWorld;

        private readonly struct BetweenWorld : IWorld;

        private readonly struct FlyWorld : IWorld;

        private readonly struct TargetWorld : IWorld;

        private readonly struct SeenWorld : IWorld;

        private readonly struct SwitchedWorld : IWorld;
    }

    /// <summary>A schema in which no archetype has a collider, as a game has that only wants motion.</summary>
    [TestClass]
    [DoNotParallelize]
    public class NoColliderInTheSchema
    {
        [TestMethod]
        public void Step_ShipAndBulletCrossing_MovesBothAndFindsNothing()
        {
            var space = new PhysicsSpace();
            var settings = new EcsSettings { Assemblies = [typeof(PhysicsSpace).Assembly, typeof(MotionOnlyWorld).Assembly] };
            TickContacts contacts = default;
            Vector3D ship = default, bullet = default;
            bool seen = true;

            Reinitialized(() => Ecs.Initialize(settings), () =>
            {
                using WorldLifetime<MotionOnlyWorld> world = Ecs.CreateWorld<MotionOnlyWorld>();
                SpawnReservation<MotionOnlyWorld, MotionOnlyShip> shipReservation = Ecs.Spawn<MotionOnlyWorld, MotionOnlyShip>();
                shipReservation.Set(new RotationComponent { W = 1 });
                shipReservation.Set(new LinearVelocityComponent { X = 10 });
                shipReservation.Set(new MassComponent { Kilograms = 1 });
                shipReservation.Set(new InertiaComponent { X = 1, Y = 1, Z = 1 });
                Entity<MotionOnlyWorld, MotionOnlyShip> spawnedShip = shipReservation.Commit();
                SpawnReservation<MotionOnlyWorld, MotionOnlyBullet> bulletReservation = Ecs.Spawn<MotionOnlyWorld, MotionOnlyBullet>();
                bulletReservation.Set(new LinearVelocityComponent { Y = 100 });
                bulletReservation.Set(new MassComponent { Kilograms = 1 });
                Entity<MotionOnlyWorld, MotionOnlyBullet> spawnedBullet = bulletReservation.Commit();

                contacts = RunPhases<MotionOnlyWorld>(space, 0.1);
                contacts = RunPhases<MotionOnlyWorld>(space, 0.1);

                (ship, bullet) = (spawnedShip.Position(), spawnedBullet.Position());
                seen = space.RayCast(new Ray(-10, 0, 0, Vector3.UnitX, 100, 0, TestBodies.AllLayers, 0), out _)
                    || space.QueryRange(new RangeQuery(0, 0, 0, 100, TestBodies.AllLayers, 0), new RangeHit[4]) != 0;
            });

            Assert.AreEqual(2, ship.X, 1e-6);
            Assert.AreEqual(20, bullet.Y, 1e-6);
            Assert.IsEmpty(contacts.Bodies);
            Assert.IsEmpty(contacts.Interceptors);
            Assert.IsEmpty(contacts.Particles);
            Assert.IsFalse(seen);
        }
    }
}

/// <summary>Writes and checks sentinel positions in the destroyed slots of test sparks, to show the step writes only live slots.</summary>
internal static partial class SparkTestQueries
{
    [VectorizedQuery(typeof(TestSpark), VectorSize = 64)]
    public static void WriteDeadSentinels<TWorld>(QueryBatch batch, PositionComponent.Columns positions, double value) where TWorld : struct, IWorld
    {
        for (int index = 0; index < batch.Length; index++)
        {
            if (!batch.IsSelected(index)) positions.X.Span[index] = positions.Y.Span[index] = positions.Z.Span[index] = value;
        }
    }

    [VectorizedQuery(typeof(TestSpark), VectorSize = 64)]
    public static void CheckDeadSentinels<TWorld>(QueryBatch batch, PositionComponent.ReadOnlyColumns positions, double value, List<int> violations) where TWorld : struct, IWorld
    {
        for (int index = 0; index < batch.Length; index++)
        {
            if (batch.IsSelected(index) || (positions.X.Span[index] == value && positions.Y.Span[index] == value && positions.Z.Span[index] == value)) continue;
            lock (violations) violations.Add(batch.FirstSlot + index);
        }
    }
}
