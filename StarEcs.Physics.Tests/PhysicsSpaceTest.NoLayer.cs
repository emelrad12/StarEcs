using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Bodies and particles on no layer: nothing can hit or see them, so the step moves them and leaves them out of everything else.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class NoLayer
    {
        private readonly PhysicsSpace _space = new();

        [TestMethod]
        public void StepBodies_BodiesOnNoLayerAmongOthers_AreLeftOutOfTheIndex()
        {
            using WorldLifetime<MixedWorld> world = Ecs.CreateWorld<MixedWorld>();
            int shape = _space.Shapes.Sphere(1);
            var layered = new List<Entity>();
            for (int index = 0; index < 150; index++)
            {
                // A whole piece of 64 on no layer, then pieces that mix both.
                uint layers = index < 64 || index % 3 == 0 ? 0u : 1u;
                Entity<MixedWorld, TestShip> ship = TestBodies.Ship<MixedWorld>(shape, new Vector3D(index * 100, 0, 0), new Vector3(10, 0, 0), layers: layers);
                Entity<MixedWorld, TestRock> rock = TestBodies.Rock<MixedWorld>(shape, new Vector3D(index * 100, 500, 0), layers: layers);
                if (index % 7 == 2)
                {
                    Ecs.Destroy(ship);
                    Ecs.Destroy(rock);
                }
                else if (layers != 0) layered.AddRange([ship, rock]);
            }

            RunPhases<MixedWorld>(_space, 0.1);

            var indexed = new List<Entity>();
            for (int index = 0; index < _space.BodyCount; index++) indexed.Add(_space.Bodies[index].Entity);
            CollectionAssert.AreEquivalent(layered, indexed);
        }

        [TestMethod]
        public void StepBodies_OnlyBodiesOnNoLayer_IndexesNothingAndMovesThem()
        {
            using WorldLifetime<EmptyIndexWorld> world = Ecs.CreateWorld<EmptyIndexWorld>();
            int shape = _space.Shapes.Sphere(5);
            Entity<EmptyIndexWorld, TestShip>[] ships =
                [.. Enumerable.Range(0, 70).Select(index => TestBodies.Ship<EmptyIndexWorld>(shape, new Vector3D(index, 0, 0), new Vector3(0, 20, 0), layers: 0))];

            TickContacts contacts = RunPhases<EmptyIndexWorld>(_space, 0.1);

            Assert.AreEqual(0, _space.BodyCount);
            Assert.IsEmpty(contacts.Bodies);
            for (int index = 0; index < ships.Length; index++) Assert.AreEqual(new Vector3D(index, 2, 0), ships[index].Position(), $"ship {index}");
        }

        [TestMethod]
        public void StepBodies_BodyOnNoLayerBetweenTwoThatCollide_IsPassedThroughAndTheyStillMeet()
        {
            using WorldLifetime<BetweenWorld> world = Ecs.CreateWorld<BetweenWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<BetweenWorld, TestShip> left = TestBodies.Ship<BetweenWorld>(shape, new Vector3D(-3, 0, 0), new Vector3(40, 0, 0));
            Entity<BetweenWorld, TestShip> between = TestBodies.Ship<BetweenWorld>(shape, layers: 0);
            TestBodies.Rock<BetweenWorld>(shape, layers: 0);
            Entity<BetweenWorld, TestShip> right = TestBodies.Ship<BetweenWorld>(shape, new Vector3D(3, 0, 0), new Vector3(-40, 0, 0));

            List<Contact> contacts = RunPhases<BetweenWorld>(_space, 0.1).Bodies;

            Assert.HasCount(1, contacts);
            CollectionAssert.AreEquivalent(new Entity[] { left, right }, new[] { contacts[0].A, contacts[0].B });
            Assert.AreEqual(default, between.Position());
            Assert.AreEqual(Vector3.Zero, between.Linear());
        }

        [TestMethod]
        public void StepBodies_LayersChangedBetweenTicks_TakeEffectOnTheNextTick()
        {
            using WorldLifetime<ChangedWorld> world = Ecs.CreateWorld<ChangedWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<ChangedWorld, TestShip> ship = TestBodies.Ship<ChangedWorld>(shape, layers: 0);
            TestBodies.Rock<ChangedWorld>(shape, new Vector3D(1.5, 0, 0));

            int before = RunPhases<ChangedWorld>(_space, 0.1).Bodies.Count;
            ship.Set(new CollisionFilterComponent { Layers = 1, Mask = 1 });
            int with = RunPhases<ChangedWorld>(_space, 0.1).Bodies.Count;
            ship.Set(new PositionComponent());
            ship.Set(new CollisionFilterComponent { Mask = 1 });
            int after = RunPhases<ChangedWorld>(_space, 0.1).Bodies.Count;

            Assert.AreEqual((0, 1, 0), (before, with, after));
        }

        [TestMethod]
        public void StepBodies_UnknownShapeIdOnABodyOnNoLayer_StillThrowsBeforeMovingAnything()
        {
            using WorldLifetime<UnknownShapeWorld> world = Ecs.CreateWorld<UnknownShapeWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<UnknownShapeWorld, TestShip> ship = TestBodies.Ship<UnknownShapeWorld>(shape, velocity: new Vector3(10, 0, 0), layers: 0);
            TestBodies.Ship<UnknownShapeWorld>(shape + 1, new Vector3D(100, 0, 0), layers: 0);

            Assert.ThrowsExactly<InvalidOperationException>(() => _space.StepBodies<UnknownShapeWorld>(0.1));

            Assert.AreEqual(default, ship.Position());
        }

        [TestMethod]
        public void RayCastAndQueryRange_BodyOnNoLayer_IsNotSeenButOneWithALayerAndAnEmptyMaskIs()
        {
            using WorldLifetime<SeenWorld> world = Ecs.CreateWorld<SeenWorld>();
            int shape = _space.Shapes.Sphere(1);
            TestBodies.Ship<SeenWorld>(shape, new Vector3D(10, 0, 0), layers: 0);
            TestBodies.Rock<SeenWorld>(shape, new Vector3D(15, 0, 0), layers: 0);
            Entity seen = TestBodies.Ship<SeenWorld>(shape, new Vector3D(20, 0, 0), layers: 1, mask: 0);

            RunPhases<SeenWorld>(_space, 0.1);

            Assert.IsTrue(_space.RayCast(new Ray(0, 0, 0, Vector3.UnitX, 100, 0, TestBodies.AllLayers, 0), out RayHit hit));
            Assert.AreEqual(seen, hit.Entity);
            var hits = new RangeHit[4];
            Assert.AreEqual(1, _space.QueryRange(new RangeQuery(0, 0, 0, 100, TestBodies.AllLayers, 0), hits));
            Assert.AreEqual(seen, hits[0].Entity);
        }

        [TestMethod]
        public void StepParticles_ParticlesOnNoLayerAmongOthers_FlyThroughABodyToTheExactEndOfTheirPath()
        {
            using WorldLifetime<FlyWorld> world = Ecs.CreateWorld<FlyWorld>();
            const double seconds = 0.1;
            var random = new Random(5);
            TestBodies.Rock<FlyWorld>(_space.Shapes.Box(new Vector3(1, 1000, 1000)));
            var free = new List<(Entity<FlyWorld, TestBullet> Bullet, Vector3D End, Vector3 Velocity)>();
            var blocked = new List<Entity>();
            for (int index = 0; index < 200; index++)
            {
                // A whole piece of 64 on no layer, then pieces that mix both, a last piece that is not full, and holes throughout.
                bool isFree = index < 64 || index % 3 == 0;
                var start = new Vector3D(-20 - random.NextDouble(), random.NextDouble() * 900, random.NextDouble() * 900);
                var velocity = new Vector3(900 + random.NextSingle() * 100, random.NextSingle() * 50, random.NextSingle() * 50);
                Entity<FlyWorld, TestBullet> bullet = TestBodies.Bullet<FlyWorld>(start, velocity, layers: isFree ? 0u : 1u, interceptor: index % 5 == 0);
                Vector3 path = velocity * (float)seconds;
                if (index % 7 == 2) Ecs.Destroy(bullet);
                else if (isFree) free.Add((bullet, new Vector3D(start.X + path.X, start.Y + path.Y, start.Z + path.Z), velocity));
                else blocked.Add(bullet);
            }

            TickContacts contacts = RunPhases<FlyWorld>(_space, seconds);

            CollectionAssert.AreEquivalent(blocked, contacts.Interceptors.Concat(contacts.Particles).Select(contact => contact.A).ToList());
            foreach ((Entity<FlyWorld, TestBullet> bullet, Vector3D end, Vector3 velocity) in free)
            {
                Assert.AreEqual(end, bullet.Position(), $"{bullet} ends its path, to the last bit");
                Assert.AreEqual(velocity, bullet.Linear(), $"{bullet} keeps its velocity");
            }
        }

        [TestMethod]
        public void StepInterceptors_InterceptorOnNoLayer_HitsNothingAndItsMaskStillDecidesTheTargets()
        {
            using WorldLifetime<TargetWorld> world = Ecs.CreateWorld<TargetWorld>();
            Entity target = TestBodies.Bullet<TargetWorld>(radius: 1, layers: 2);
            TestBodies.Bullet<TargetWorld>(radius: 1, layers: 4);
            Entity<TargetWorld, TestBullet> interceptor = TestBodies.Bullet<TargetWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), layers: 0, mask: 2, interceptor: true);

            _space.StepBodies<TargetWorld>(0.1);
            _space.StepInterceptors<TargetWorld>();

            Assert.IsEmpty(_space.Contacts.All());
            Assert.AreEqual(new Vector3D(10, 0, 0), interceptor.Position());
            var hits = new RangeHit[4];
            Assert.AreEqual(1, _space.QueryParticleRange(new RangeQuery(0, 0, 0, 5, TestBodies.AllLayers, 0), hits));
            Assert.AreEqual(target, hits[0].Entity);
        }

        private readonly struct MixedWorld : IWorld;

        private readonly struct EmptyIndexWorld : IWorld;

        private readonly struct BetweenWorld : IWorld;

        private readonly struct ChangedWorld : IWorld;

        private readonly struct UnknownShapeWorld : IWorld;

        private readonly struct SeenWorld : IWorld;

        private readonly struct FlyWorld : IWorld;

        private readonly struct TargetWorld : IWorld;
    }
}
