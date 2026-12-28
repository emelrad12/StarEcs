using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Physics.Tests;

/// <summary>
/// A body whose state is no longer finite, and a velocity written where the step does not take it: the step throws, names the body and repairs nothing.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class BrokenState
    {
        private const double Seconds = 0.1;

        /// <summary>How many bodies are spawned before the broken one: it is in the second piece of 64, once in the lower and once in the upper half of a group of eight.</summary>
        private static readonly int[] Places = [65, 70];

        private readonly PhysicsSpace _space = new();

        [TestMethod]
        public void StepBodies_RigidBodyGivenAValueThatIsNotFinite_ThrowsNamingIt()
        {
            (string What, Action<Entity<BrokenRigidWorld>> Break)[] cases =
            [
                ("a force that is not a number", body => body.Set(new WrenchComponent { ForceX = float.NaN })),
                ("an infinite force", body => body.Set(new WrenchComponent { ForceZ = float.PositiveInfinity })),
                ("a torque that is not a number", body => body.Set(new WrenchComponent { TorqueY = float.NaN })),
                ("X that is not a number", body => body.Set(new PositionComponent { X = double.NaN })),
                ("an infinite Y", body => body.Set(new PositionComponent { Y = double.NegativeInfinity })),
                ("Z that is not a number", body => body.Set(new PositionComponent { Z = double.NaN })),
                ("a rotation that is not a number", body => body.Set(new RotationComponent { W = float.NaN })),
                ("an infinite velocity", body => body.Set(new LinearVelocityComponent { Y = float.PositiveInfinity })),
                ("a spin that is not a number", body => body.Set(new AngularVelocityComponent { X = float.NaN })),
                ("a finite spin too fast for the step's arithmetic", body => body.Set(new AngularVelocityComponent { X = 1e18f, Y = 1e18f })),
            ];

            foreach ((string what, Action<Entity<BrokenRigidWorld>> breakIt) in cases)
            foreach (bool collides in new[] { true, false })
            foreach (int place in Places)
            {
                using OffPathWorld.Scope<BrokenRigidWorld> world = OffPathWorld.Create<BrokenRigidWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1);
                var bodies = new List<Entity<BrokenRigidWorld>>();
                for (int index = 0; index < 75; index++)
                {
                    var position = new Vector3D(index * 100, 0, 0);
                    bodies.Add(collides ? TestBodies.Ship<BrokenRigidWorld>(shape, position) : TestBodies.Drifter<BrokenRigidWorld>(position));
                }

                breakIt(bodies[place]);

                ThrowsNaming(bodies[place], () => space.StepBodies<BrokenRigidWorld>(Seconds), $"{what}, body {place}, {(collides ? "with" : "without")} a collider");
            }
        }

        [TestMethod]
        public void StepBodies_ImmovableBodyThatIsNotFinite_ThrowsNamingIt()
        {
            (string What, Action<Entity<BrokenRockWorld>> Break)[] cases =
            [
                ("X", rock => rock.Set(new PositionComponent { X = double.NaN })),
                ("Y", rock => rock.Set(new PositionComponent { Y = double.PositiveInfinity })),
                ("Z", rock => rock.Set(new PositionComponent { Z = double.NaN })),
                ("the rotation", rock => rock.Set(new RotationComponent { Z = float.NaN })),
            ];

            foreach ((string what, Action<Entity<BrokenRockWorld>> breakIt) in cases)
            {
                using OffPathWorld.Scope<BrokenRockWorld> world = OffPathWorld.Create<BrokenRockWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1);
                TestBodies.Rock<BrokenRockWorld>(shape);
                Entity<BrokenRockWorld> broken = TestBodies.Rock<BrokenRockWorld>(shape, new Vector3D(100, 0, 0));
                breakIt(broken);

                ThrowsNaming(broken, () => space.StepBodies<BrokenRockWorld>(Seconds), what);
            }
        }

        [TestMethod]
        public void StepParticles_ParticleThatIsNotFinite_ThrowsNamingItInTheCallThatMovesIt()
        {
            (string What, Action<Entity<BrokenParticleWorld>> Break)[] cases =
            [
                ("X", particle => particle.Set(new PositionComponent { X = double.NaN })),
                ("Y", particle => particle.Set(new PositionComponent { Y = double.PositiveInfinity })),
                ("Z", particle => particle.Set(new PositionComponent { Z = double.NaN })),
                ("a velocity that is not a number", particle => particle.Set(new LinearVelocityComponent { Y = float.NaN })),
                ("an infinite velocity", particle => particle.Set(new LinearVelocityComponent { Z = float.NegativeInfinity })),
            ];

            foreach ((string what, Action<Entity<BrokenParticleWorld>> breakIt) in cases)
            foreach (string kind in new[] { "bullet", "spark", "interceptor" })
            foreach (int place in Places)
            {
                using OffPathWorld.Scope<BrokenParticleWorld> world = OffPathWorld.Create<BrokenParticleWorld>();
                var space = new PhysicsSpace();
                var particles = new List<Entity<BrokenParticleWorld>>();
                for (int index = 0; index < 75; index++)
                {
                    var position = new Vector3D(index * 100, 0, 0);
                    particles.Add(kind == "spark" ? TestBodies.Spark<BrokenParticleWorld>(position) : TestBodies.Bullet<BrokenParticleWorld>(position, interceptor: kind == "interceptor"));
                }

                breakIt(particles[place]);
                string where = $"{what}, {kind} {place}";
                space.StepBodies<BrokenParticleWorld>(Seconds);
                if (kind == "interceptor")
                {
                    ThrowsNaming(particles[place], space.StepInterceptors<BrokenParticleWorld>, where);
                    continue;
                }

                space.StepInterceptors<BrokenParticleWorld>();
                ThrowsNaming(particles[place], space.StepParticles<BrokenParticleWorld>, where);
            }
        }

        /// <summary>The step works on eight bodies at once, so it must not mistake one that it passes over for one of those it moved.</summary>
        [TestMethod]
        public void StepBodies_HeldBodyThatIsNotFiniteAmongOthers_ThrowsOnlyOnceItIsLetGo()
        {
            using OffPathWorld.Scope<BrokenHeldWorld> world = OffPathWorld.Create<BrokenHeldWorld>();
            int shape = _space.Shapes.Sphere(1);
            var ships = new List<Entity<BrokenHeldWorld, TestShip>>();
            for (int index = 0; index < 8; index++) ships.Add(TestBodies.Ship<BrokenHeldWorld>(shape, new Vector3D(index * 100, 0, 0), new Vector3(10, 0, 0)));
            ships[3].SetTag<Held>();
            ships[3].Set(new PositionComponent { X = double.NaN });
            ships[3].Set(new LinearVelocityComponent { X = float.NaN });

            RunPhases<BrokenHeldWorld>(_space, Seconds);

            Assert.AreEqual(201, ships[2].Position().X, 1e-4);
            Assert.AreEqual(401, ships[4].Position().X, 1e-4);

            ships[3].ClearTag<Held>();
            ThrowsNaming(ships[3], () => _space.StepBodies<BrokenHeldWorld>(Seconds), "let go");
        }

        [TestMethod]
        public void StepCalls_HugeButFiniteValues_MoveTheBodies()
        {
            using WorldLifetime<HugeWorld> world = Ecs.CreateWorld<HugeWorld>();
            Entity<HugeWorld, TestDrifter> drifter = TestBodies.Drifter<HugeWorld>(new Vector3D(1e300, -1e300, 0), new Vector3(0, 0, 1e30f));
            drifter.Set(new AngularVelocityComponent { X = 1e8f, Y = -1e8f, Z = 1e8f });
            drifter.Set(new WrenchComponent { ForceZ = 1e30f, TorqueX = 1e8f });
            Entity<HugeWorld, TestSpark> spark = TestBodies.Spark<HugeWorld>(new Vector3D(0, 1e300, 0), new Vector3(3e38f, 0, 0));

            RunPhases<HugeWorld>(_space, Seconds);

            // The force turns with the body, so only its order of magnitude is known.
            Assert.AreEqual(1e29, drifter.Position().Z, 1e28);
            Assert.AreEqual(3e37, spark.Position().X, 1e33);
        }

        /// <summary>
        /// A hit adds its impulse to the velocity that the step left the body with, so one written since would be lost without a word. Here it is written after the
        /// call named first, and the body is hit in the call named second.
        /// </summary>
        [TestMethod]
        public void StepParticles_VelocityOrSpinWrittenSinceTheBodiesMoved_ThrowsNamingTheBodyWhenItIsHit()
        {
            (string What, Action<Entity<WrittenWorld>> Write)[] cases =
            [
                ("velocity", ship => ship.Set(new LinearVelocityComponent { Z = 10 })),
                ("spin", ship => ship.Set(new AngularVelocityComponent { X = 3 })),
            ];

            foreach ((string what, Action<Entity<WrittenWorld>> write) in cases)
            foreach ((bool interceptor, bool writeLate) in new[] { (true, false), (false, false), (false, true) })
            {
                using OffPathWorld.Scope<WrittenWorld> world = OffPathWorld.Create<WrittenWorld>();
                var space = new PhysicsSpace();
                Entity<WrittenWorld> ship = TestBodies.Ship<WrittenWorld>(space.Shapes.Sphere(1), mass: 5);
                TestBodies.Bullet<WrittenWorld>(new Vector3D(-10, 0.5, 0), new Vector3(300, 0, 0), interceptor: interceptor);
                string where = $"{what} written after {(writeLate ? "StepInterceptors" : "StepBodies")}, hit by {(interceptor ? "an interceptor" : "a bullet")}";

                space.StepBodies<WrittenWorld>(Seconds);
                if (!writeLate) write(ship);
                if (interceptor)
                {
                    ThrowsNaming(ship, space.StepInterceptors<WrittenWorld>, where);
                    continue;
                }

                space.StepInterceptors<WrittenWorld>();
                if (writeLate) write(ship);
                ThrowsNaming(ship, space.StepParticles<WrittenWorld>, where);
            }
        }

        /// <summary>Each call of a tick may change a body's velocity itself, and the next one must not take that for something written from outside.</summary>
        [TestMethod]
        public void StepCalls_BodyHitInEveryCallOfOneTick_KeepEveryImpulse()
        {
            using WorldLifetime<HitThriceWorld> world = Ecs.CreateWorld<HitThriceWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<HitThriceWorld> target = TestBodies.Ship<HitThriceWorld>(shape, mass: 1000);
            Entity<HitThriceWorld> rammer = TestBodies.Ship<HitThriceWorld>(shape, new Vector3D(5, 0, 0), new Vector3(-60, 0, 0), mass: 1000);
            Entity<HitThriceWorld> interceptor = TestBodies.Bullet<HitThriceWorld>(new Vector3D(0, -10, 0), new Vector3(0, 200, 0), radius: 0.5f, mass: 10, interceptor: true);
            Entity<HitThriceWorld> bullet = TestBodies.Bullet<HitThriceWorld>(new Vector3D(0, 0, 10), new Vector3(0, 0, -200), radius: 0.5f, mass: 30);

            TickContacts contacts = RunPhases<HitThriceWorld>(_space, Seconds);

            Assert.HasCount(1, contacts.Bodies);
            Assert.HasCount(1, contacts.Interceptors);
            Assert.HasCount(1, contacts.Particles);
            Vector3 momentum = 1000 * (target.Linear() + rammer.Linear()) + 10 * interceptor.Linear() + 30 * bullet.Linear();
            TestPrimitives.AreNear(new Vector3(-60_000, 2_000, -6_000), momentum, 1, "the momentum of all four");
        }

        private static void ThrowsNaming(Entity body, Action call, string what)
        {
            InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(call, what);

            Assert.Contains(body.ToString(), failure.Message, what);
        }

        private readonly struct BrokenRigidWorld : IWorld;

        private readonly struct BrokenRockWorld : IWorld;

        private readonly struct BrokenParticleWorld : IWorld;

        private readonly struct BrokenHeldWorld : IWorld;

        private readonly struct HugeWorld : IWorld;

        private readonly struct WrittenWorld : IWorld;

        private readonly struct HitThriceWorld : IWorld;
    }
}
