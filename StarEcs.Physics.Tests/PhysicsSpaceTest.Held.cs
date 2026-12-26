using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Bodies with the <see cref="Held"/> tag: the step leaves them as they are, nothing hits or finds them, and once let go physics goes on from what their holder
/// wrote.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class HeldBodies
    {
        private const double Seconds = 0.1;

        private readonly PhysicsSpace _space = new();

        [TestMethod]
        public void StepBodies_HeldBodiesWithVelocityAndAWrench_AreNotMovedOrTurned()
        {
            using WorldLifetime<HeldStillWorld> world = Ecs.CreateWorld<HeldStillWorld>();
            Entity<HeldStillWorld, TestShip> ship = TestBodies.Ship<HeldStillWorld>(_space.Shapes.Sphere(1), new Vector3D(1, 2, 3), new Vector3(50, 0, 0));
            Entity<HeldStillWorld, TestDrifter> drifter = TestBodies.Drifter<HeldStillWorld>(new Vector3D(100, 0, 0), new Vector3(0, 50, 0));
            ship.Set(new AngularVelocityComponent { Z = 1 });
            ship.Set(new WrenchComponent { ForceX = 100, TorqueY = 100 });
            ship.SetTag<Held>();
            drifter.SetTag<Held>();

            RunPhases<HeldStillWorld>(_space, Seconds);

            Assert.AreEqual(new Vector3D(1, 2, 3), ship.Position());
            Assert.AreEqual(Quaternion.Identity, ship.Rotation());
            Assert.AreEqual(new Vector3(50, 0, 0), ship.Linear());
            Assert.AreEqual(new Vector3(0, 0, 1), ship.Angular());
            Assert.AreEqual(new Vector3D(100, 0, 0), drifter.Position());
            Assert.AreEqual(new Vector3(0, 50, 0), drifter.Linear());
        }

        [TestMethod]
        public void StepBodies_HeldBodiesAmongOthers_AreLeftOutAndTheOthersMove()
        {
            using WorldLifetime<HeldAmongWorld> world = Ecs.CreateWorld<HeldAmongWorld>();
            int shape = _space.Shapes.Sphere(1);
            var ships = new List<Entity<HeldAmongWorld, TestShip>>();
            var free = new List<Entity>();
            // Holes in full pieces, a piece of 64 with every body held (64 to 127), and a partial last piece.
            for (int index = 0; index < 300; index++)
            {
                Entity<HeldAmongWorld, TestShip> ship = TestBodies.Ship<HeldAmongWorld>(shape, new Vector3D(index * 100, 0, 0), new Vector3(10, 0, 0));
                ships.Add(ship);
                if (index % 3 == 1 || index is >= 64 and < 128) ship.SetTag<Held>();
                else free.Add(ship);
            }

            RunPhases<HeldAmongWorld>(_space, Seconds);

            for (int index = 0; index < ships.Count; index++)
                Assert.AreEqual(index * 100 + (ships[index].HasTag<Held>() ? 0 : 1), ships[index].Position().X, 1e-4, $"ship {index}");

            var indexed = new List<Entity>();
            for (int index = 0; index < _space.BodyCount; index++) indexed.Add(_space.Bodies[index].Entity);
            Assert.AreSequenceEqual(free, indexed, SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void StepBodies_HeldBodyInTheWay_IsPassedThroughWithoutAContact()
        {
            using WorldLifetime<HeldInTheWayWorld> world = Ecs.CreateWorld<HeldInTheWayWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<HeldInTheWayWorld, TestShip> held = TestBodies.Ship<HeldInTheWayWorld>(shape);
            Entity<HeldInTheWayWorld, TestShip> flying = TestBodies.Ship<HeldInTheWayWorld>(shape, new Vector3D(-3, 0, 0), new Vector3(60, 0, 0));
            held.SetTag<Held>();

            List<Contact> contacts = RunPhases<HeldInTheWayWorld>(_space, Seconds).Bodies;

            Assert.IsEmpty(contacts);
            Assert.AreEqual(3, flying.Position().X, 1e-4);
            Assert.AreEqual(new Vector3(60, 0, 0), flying.Linear());
            Assert.AreEqual(Vector3.Zero, held.Linear());
        }

        /// <summary>A craft can lie in the hull that carries it. While it is held neither pushes the other, and once let go they drift apart and get no speed.</summary>
        [TestMethod]
        public void StepBodies_HeldBodyInsideAnother_PushesAndIsPushedOnlyOnceLetGo()
        {
            using WorldLifetime<HeldInsideWorld> world = Ecs.CreateWorld<HeldInsideWorld>();
            int shape = _space.Shapes.Box(new Vector3(2));
            Entity<HeldInsideWorld, TestShip> hull = TestBodies.Ship<HeldInsideWorld>(shape);
            Entity<HeldInsideWorld, TestShip> held = TestBodies.Ship<HeldInsideWorld>(shape, new Vector3D(0.5, 0, 0));
            held.SetTag<Held>();

            List<Contact> contacts = RunPhases<HeldInsideWorld>(_space, Seconds).Bodies;

            Assert.IsEmpty(contacts);
            Assert.AreEqual(default, hull.Position());
            Assert.AreEqual(new Vector3D(0.5, 0, 0), held.Position());

            held.ClearTag<Held>();
            RunPhases<HeldInsideWorld>(_space, Seconds);

            Assert.IsLessThan(0d, hull.Position().X);
            Assert.IsGreaterThan(0.5, held.Position().X);
            Assert.AreEqual(0, hull.Linear().Length(), 0.03f);
            Assert.AreEqual(0, held.Linear().Length(), 0.03f);
        }

        [TestMethod]
        public void StepParticles_BodyHeldBeforeOrAfterTheStep_IsFlownThroughByParticlesAndInterceptors()
        {
            foreach (bool beforeTheStep in new[] { true, false })
            {
                string what = beforeTheStep ? "held before the step" : "held after the step that indexed it";
                using WorldLifetime<HeldShotWorld> world = Ecs.CreateWorld<HeldShotWorld>();
                var space = new PhysicsSpace();
                Entity<HeldShotWorld, TestShip> held = TestBodies.Ship<HeldShotWorld>(space.Shapes.Sphere(1));
                Entity<HeldShotWorld, TestBullet> bullet = TestBodies.Bullet<HeldShotWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), radius: 0.5f);
                Entity<HeldShotWorld, TestBullet> interceptor = TestBodies.Bullet<HeldShotWorld>(new Vector3D(0, -10, 0), new Vector3(0, 200, 0), radius: 0.5f, interceptor: true);
                if (beforeTheStep) held.SetTag<Held>();

                space.StepBodies<HeldShotWorld>(Seconds);
                held.SetTag<Held>();
                space.StepInterceptors<HeldShotWorld>();
                Assert.IsEmpty(space.Contacts.All(), what);
                space.StepParticles<HeldShotWorld>();
                Assert.IsEmpty(space.Contacts.All(), what);

                Assert.AreEqual(10, bullet.Position().X, 1e-4, what);
                Assert.AreEqual(10, interceptor.Position().Y, 1e-4, what);
                Assert.AreEqual(Vector3.Zero, held.Linear(), what);
            }
        }

        [TestMethod]
        public void RayCastAndQueryRange_BodyHeldBeforeOrAfterTheStep_FindOnlyWhatIsNotHeld()
        {
            Span<RangeHit> hits = stackalloc RangeHit[4];
            foreach (bool beforeTheStep in new[] { true, false })
            {
                string what = beforeTheStep ? "held before the step" : "held after the step that indexed it";
                using WorldLifetime<HeldUnseenWorld> world = Ecs.CreateWorld<HeldUnseenWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1);
                Entity<HeldUnseenWorld, TestShip> held = TestBodies.Ship<HeldUnseenWorld>(shape);
                Entity<HeldUnseenWorld, TestShip> behind = TestBodies.Ship<HeldUnseenWorld>(shape, new Vector3D(5, 0, 0));
                if (beforeTheStep) held.SetTag<Held>();
                space.StepBodies<HeldUnseenWorld>(Seconds);
                held.SetTag<Held>();

                foreach (float radius in new[] { 0, 0.5f })
                {
                    Assert.IsTrue(space.RayCast(RayAlong(new Vector3D(-10, 0, 0), Vector3.UnitX, 30, radius), out RayHit hit), $"{what}, a ray with radius {radius}");
                    Assert.AreEqual((Entity)behind, hit.Entity, $"{what}, a ray with radius {radius}");
                }

                Assert.AreEqual(1, space.QueryRange(new RangeQuery(0, 0, 0, 10, TestBodies.AllLayers, 0), hits), what);
                Assert.AreEqual((Entity)behind, hits[0].Entity, what);
            }
        }

        [TestMethod]
        public void StepBodies_BodyLetGo_GoesOnFromWhatItsHolderWroteAsAnyOtherBodyWould()
        {
            using WorldLifetime<HeldGoesOnWorld> world = Ecs.CreateWorld<HeldGoesOnWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<HeldGoesOnWorld, TestShip> held = TestBodies.Ship<HeldGoesOnWorld>(shape, velocity: new Vector3(0, 30, 0));
            held.SetTag<Held>();
            RunPhases<HeldGoesOnWorld>(_space, Seconds);

            var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1);
            held.Set(new PositionComponent { X = 100, Y = 20, Z = 3 });
            held.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
            held.Set(new LinearVelocityComponent { X = 10, Y = 1 });
            held.Set(new AngularVelocityComponent { X = 0.5f });
            held.ClearTag<Held>();
            // The same state, spawned there, on no layer so that the two do not meet.
            Entity<HeldGoesOnWorld, TestShip> twin = TestBodies.Ship<HeldGoesOnWorld>(shape, new Vector3D(100, 20, 3), new Vector3(10, 1, 0), layers: 0);
            twin.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
            twin.Set(new AngularVelocityComponent { X = 0.5f });
            RunPhases<HeldGoesOnWorld>(_space, Seconds);

            Assert.AreEqual(101, held.Position().X, 1e-4);
            Assert.AreEqual(twin.Position(), held.Position());
            Assert.AreEqual(twin.Rotation(), held.Rotation());
            Assert.AreEqual(twin.Linear(), held.Linear());
            Assert.AreEqual(twin.Angular(), held.Angular());
        }

        [TestMethod]
        public void StepBodies_WrenchAddedToABodyWhileItIsHeld_DoesNotActOnItWhenItIsLetGo()
        {
            using WorldLifetime<HeldPushedWorld> world = Ecs.CreateWorld<HeldPushedWorld>();
            Entity<HeldPushedWorld, TestShip> ship = TestBodies.Ship<HeldPushedWorld>(_space.Shapes.Sphere(1));
            ship.SetTag<Held>();
            for (int tick = 0; tick < 5; tick++)
            {
                ship.Set(new WrenchComponent { ForceX = 100, ForceY = 100, ForceZ = 100, TorqueX = 100, TorqueY = 100, TorqueZ = 100 });
                RunPhases<HeldPushedWorld>(_space, Seconds);
            }

            ship.ClearTag<Held>();
            RunPhases<HeldPushedWorld>(_space, Seconds);

            Assert.AreEqual(Vector3.Zero, ship.Linear());
            Assert.AreEqual(Vector3.Zero, ship.Angular());
            Assert.AreEqual(default, ship.Position());
        }

        [TestMethod]
        public void StepBodies_BodyLetGo_IsHitAndFoundAgain()
        {
            using WorldLifetime<HeldBackWorld> world = Ecs.CreateWorld<HeldBackWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<HeldBackWorld, TestShip> ship = TestBodies.Ship<HeldBackWorld>(shape);
            ship.SetTag<Held>();
            RunPhases<HeldBackWorld>(_space, Seconds);

            ship.ClearTag<Held>();
            TestBodies.Ship<HeldBackWorld>(shape, new Vector3D(-3, 0, 0), new Vector3(60, 0, 0));
            List<Contact> contacts = RunPhases<HeldBackWorld>(_space, Seconds).Bodies;

            Assert.HasCount(1, contacts);
            Assert.IsGreaterThan(0f, ship.Linear().X);
            Assert.IsTrue(_space.RayCast(RayAlong(new Vector3D(ship.Position().X, -10, 0), Vector3.UnitY, 20), out RayHit hit));
            Assert.AreEqual((Entity)ship, hit.Entity);
        }

        /// <summary>
        /// A crate that a hull presses against its floor is remembered from tick to tick, with how hard it is pushed. A tick in which it is held forgets that, so
        /// once it is let go the two go on exactly as two bodies that were spawned where these are.
        /// </summary>
        [TestMethod]
        public void StepBodies_BodyLetGoWhereItWasPressedAgainstAnother_GoesOnAsIfItHadJustBeenSpawnedThere()
        {
            using WorldLifetime<HeldPressedWorld> pressed = Ecs.CreateWorld<HeldPressedWorld>();
            using WorldLifetime<HeldFreshWorld> fresh = Ecs.CreateWorld<HeldFreshWorld>();
            (Entity<HeldPressedWorld> hull, Entity<HeldPressedWorld, TestShip> crate) = CrateInAHull<HeldPressedWorld>(_space, default, default);
            for (int tick = 0; tick < 30; tick++) PushAndStep(_space, hull);

            crate.SetTag<Held>();
            PushAndStep(_space, hull);
            // The holder keeps the crate on the floor of the hull and moving with it.
            crate.Set(hull.Read<LinearVelocityComponent>());
            crate.Set(new AngularVelocityComponent());
            crate.Set(new RotationComponent { W = 1 });
            crate.Set(new PositionComponent { Z = hull.Position().Z - 4.5 });
            crate.ClearTag<Held>();

            var other = new PhysicsSpace();
            (Entity<HeldFreshWorld> freshHull, Entity<HeldFreshWorld, TestShip> freshCrate) = CrateInAHull<HeldFreshWorld>(other, hull.Position(), hull.Linear());
            freshHull.Set(hull.Read<RotationComponent>());
            freshHull.Set(hull.Read<AngularVelocityComponent>());
            freshCrate.Set(crate.Read<PositionComponent>());
            freshCrate.Set(crate.Read<LinearVelocityComponent>());

            PushAndStep(_space, hull);
            PushAndStep(other, freshHull);

            Assert.AreEqual(freshCrate.Position(), crate.Position());
            Assert.AreEqual(freshCrate.Linear(), crate.Linear());
            Assert.AreEqual(freshHull.Position(), hull.Position());
            Assert.AreEqual(freshHull.Linear(), hull.Linear());

            static void PushAndStep<TWorld>(PhysicsSpace space, Entity<TWorld> hull) where TWorld : struct, IWorld
            {
                hull.Set(new WrenchComponent { ForceZ = 2e6f });
                RunPhases<TWorld>(space, Seconds);
            }

            static (Entity<TWorld>, Entity<TWorld, TestShip>) CrateInAHull<TWorld>(PhysicsSpace space, Vector3D at, Vector3 velocity) where TWorld : struct, IWorld
            {
                Entity<TWorld> hull = TestBodies.OpenHull<TWorld>(space, at);
                hull.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
                Entity<TWorld, TestShip> crate = TestBodies.Ship<TWorld>(space.Shapes.Box(new Vector3(0.5f), friction: 0.4f), at + new Vector3(0, 0, -4.5f), velocity);
                return (hull, crate);
            }
        }

        private readonly struct HeldStillWorld : IWorld;

        private readonly struct HeldAmongWorld : IWorld;

        private readonly struct HeldInTheWayWorld : IWorld;

        private readonly struct HeldInsideWorld : IWorld;

        private readonly struct HeldShotWorld : IWorld;

        private readonly struct HeldUnseenWorld : IWorld;

        private readonly struct HeldGoesOnWorld : IWorld;

        private readonly struct HeldPushedWorld : IWorld;

        private readonly struct HeldBackWorld : IWorld;

        private readonly struct HeldPressedWorld : IWorld;

        private readonly struct HeldFreshWorld : IWorld;
    }
}
