using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Particles against bodies: finding the hit at any speed, against moving bodies, the response, and the second leg.</summary>
public partial class PhysicsSpaceTest
{
    /// <summary>The contacts of each call of one tick, which <see cref="PhysicsSpace.Contacts"/> holds only until the next call.</summary>
    private readonly record struct TickContacts(List<Contact> Bodies, List<Contact> Interceptors, List<Contact> Particles);

    private static TickContacts RunPhases<TWorld>(PhysicsSpace space, double seconds) where TWorld : struct, IWorld
    {
        space.StepBodies<TWorld>(seconds);
        List<Contact> bodies = space.Contacts.All();
        space.StepInterceptors<TWorld>();
        List<Contact> interceptors = space.Contacts.All();
        space.StepParticles<TWorld>();
        return new TickContacts(bodies, interceptors, space.Contacts.All());
    }

    private static Vector3 PointOf(in Contact contact, Vector3D origin) =>
        new((float)(contact.PointX - origin.X), (float)(contact.PointY - origin.Y), (float)(contact.PointZ - origin.Z));

    private static Vector3 NormalOf(in Contact contact) => new(contact.NormalX, contact.NormalY, contact.NormalZ);

    [TestClass]
    public class ParticleSpeed
    {
        [TestMethod]
        public void StepParticles_FastParticleCrossingATenMetreBody_HitsHeadOnAndJustInsideTheEdgeButNotJustOutside()
        {
            foreach (float speed in new[] { 5e4f, 1e6f, 3e6f })
            foreach (double seconds in new[] { 0.02, 0.2 })
            foreach (string kind in new[] { "sphere", "capsule", "box", "hull", "compound" })
            {
                // The frame of the test is the particle's start, half a path from the body, so the stop tolerance grows with the path.
                float halfPath = speed * (float)seconds / 2;
                float margin = 2.5f * MathF.Max(0.01f, 4e-7f * (halfPath + 10));
                foreach ((float lateral, bool hits) in new[] { (0f, true), (Edge(kind) - margin, true), (Edge(kind) + margin, false) })
                {
                    string what = $"{kind}, {speed} m/s, {seconds} s, {lateral} m off the axis";
                    using WorldLifetime<SpeedWorld> world = Ecs.CreateWorld<SpeedWorld>();
                    var space = new PhysicsSpace();
                    TestBodies.Rock<SpeedWorld>(Crossed(space, kind));
                    Entity<SpeedWorld> bullet = TestBodies.Bullet<SpeedWorld>(new Vector3D(-halfPath, lateral, 0), new Vector3(speed, 0, 0));

                    TickContacts contacts = RunPhases<SpeedWorld>(space, seconds);

                    Assert.HasCount(hits ? 1 : 0, contacts.Particles, what);
                    if (!hits) Assert.AreEqual(halfPath, bullet.Position().X, 1e-6 * halfPath, $"{what}: it went on to the end of its path");
                }
            }
        }

        /// <summary>A 10 m body of each kind about the origin. The compound's far primitive is a box above a sphere, and its edge is the box's top.</summary>
        private static int Crossed(PhysicsSpace space, string kind) => kind switch
        {
            "sphere" => space.Shapes.Sphere(5),
            "capsule" => space.Shapes.Capsule(Vector3.UnitZ, 3, 2),
            "box" => space.Shapes.Box(new Vector3(5)),
            "hull" => space.Shapes.Hull(TestHulls.BoxCorners(new Vector3(5))),
            _ => space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 2), Primitive.Box(new Vector3(0, 6, 0), Quaternion.Identity, Vector3.One) }, 0, 0)),
        };

        /// <summary>How far off the X axis, along Y, a particle crossing along X just touches the body's surface.</summary>
        private static float Edge(string kind) => kind switch
        {
            "sphere" or "box" or "hull" => 5,
            "capsule" => 2,
            _ => 7,
        };

        private readonly struct SpeedWorld : IWorld;
    }

    [TestClass]
    public class ParticleAgainstMovingBodies
    {
        [TestMethod]
        public void StepParticles_ParticleChasingABodyMovingAway_HitsItWhereItIsThen()
        {
            foreach (float bodySpeed in new[] { 2000f, -2000f })
            {
                string what = bodySpeed > 0 ? "moving away" : "coming head-on";
                using WorldLifetime<ChaseWorld> world = Ecs.CreateWorld<ChaseWorld>();
                var space = new PhysicsSpace();
                TestBodies.Ship<ChaseWorld>(space.Shapes.Sphere(5), velocity: new Vector3(bodySpeed, 0, 0), mass: 1e9);
                TestBodies.Bullet<ChaseWorld>(new Vector3D(-100, 0, 0), new Vector3(5000, 0, 0));

                Contact contact = RunPhases<ChaseWorld>(space, 0.1).Particles.Single();

                float time = 95 / (500 - bodySpeed * 0.1f);
                Assert.AreEqual(time, contact.Time, 1e-4f, what);
                Assert.AreEqual(bodySpeed * 0.1 * contact.Time - 5, contact.PointX, 0.02, $"{what}: on the body's surface where the body was");
            }
        }

        [TestMethod]
        public void StepParticles_ParticleCrossingTheSecondLegOfABodyThatBounced_MeetsItWhereItActuallyWas()
        {
            // The ball bounces off the wall at 0.2 and runs back; the particle crosses x = -6 at 0.6, where the ball really is then. The straight line from
            // the ball's start to its end would put it 1.5 m further on, clear of the particle.
            using WorldLifetime<BouncedWorld> world = Ecs.CreateWorld<BouncedWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<BouncedWorld>(space.Shapes.Box(new Vector3(1, 10, 10)));
            Entity<BouncedWorld> ball = TestBodies.Ship<BouncedWorld>(space.Shapes.Sphere(1, restitution: 1), new Vector3D(-4, 0, 0), new Vector3(100, 0, 0));
            TestBodies.Bullet<BouncedWorld>(new Vector3D(-6, 50, 0), new Vector3(0, -50 / 0.06f, 0));

            TickContacts contacts = RunPhases<BouncedWorld>(space, 0.1);

            Assert.AreEqual(0.2f, contacts.Bodies.Single().Time, 1e-3f);
            Contact contact = contacts.Particles.Single();
            Assert.AreEqual((Entity)ball, contact.B);
            var ballThen = new Vector3D(-2 - 10 * (contact.Time - 0.2), 0, 0);
            Assert.AreEqual(1f, (new Vector3D(contact.PointX, contact.PointY, contact.PointZ) - ballThen).Length(), 0.02f, "on the ball's surface where it was");
        }

        private readonly struct ChaseWorld : IWorld;

        private readonly struct BouncedWorld : IWorld;
    }

    [TestClass]
    public class ParticleResponse
    {
        [TestMethod]
        public void StepParticles_OffCentreHitOnARigidBox_ConservesMomentumAndAngularMomentum()
        {
            using WorldLifetime<OffCentreWorld> world = Ecs.CreateWorld<OffCentreWorld>();
            var space = new PhysicsSpace();
            Entity<OffCentreWorld> box = TestBodies.Ship<OffCentreWorld>(space.Shapes.Box(Vector3.One, friction: 0.3f), mass: 10, inertia: 2);
            var start = new Vector3D(-10, 0.5, 0.3);
            var velocity = new Vector3(1000, 0, 50);
            Entity<OffCentreWorld> bullet = TestBodies.Bullet<OffCentreWorld>(start, velocity, restitution: 0.5f, friction: 0.3f);
            Vector3 angularBefore = Vector3.Cross(new Vector3((float)start.X, (float)start.Y, (float)start.Z), velocity);

            Assert.HasCount(1, RunPhases<OffCentreWorld>(space, 0.1).Particles);

            Assert.AreNotEqual(Vector3.Zero, box.Angular(), "the hit turned the box");
            TestPrimitives.AreNear(velocity, bullet.Linear() + 10 * box.Linear(), 1e-2f, "momentum");
            Vector3D end = bullet.Position();
            Vector3 angularAfter = Vector3.Cross(new Vector3((float)end.X, (float)end.Y, (float)end.Z), bullet.Linear()) + 2 * Vector3.Transform(box.Angular(), box.Rotation());
            TestPrimitives.AreNear(angularBefore, angularAfter, 0.5f, "angular momentum about the origin");
        }

        [TestMethod]
        public void StepParticles_ParticleHittingAnImmovableBody_LeavesItUnchangedAndCombinesRestitutionAsMax()
        {
            using WorldLifetime<BounceOffWorld> world = Ecs.CreateWorld<BounceOffWorld>();
            var space = new PhysicsSpace();
            Entity<BounceOffWorld> rock = TestBodies.Rock<BounceOffWorld>(space.Shapes.Box(Vector3.One, restitution: 0.8f));
            Entity<BounceOffWorld> bullet = TestBodies.Bullet<BounceOffWorld>(new Vector3D(-3, 0, 0), new Vector3(100, 0, 0), restitution: 0.2f);
            PositionComponent position = rock.Read<PositionComponent>();
            RotationComponent rotation = rock.Read<RotationComponent>();

            Assert.HasCount(1, RunPhases<BounceOffWorld>(space, 0.1).Particles);

            Assert.AreEqual(-80f, bullet.Linear().X, 1e-3f);
            Assert.AreEqual(position, rock.Read<PositionComponent>());
            Assert.AreEqual(rotation, rock.Read<RotationComponent>());
        }

        [TestMethod]
        public void StepParticles_GlancingHitOnAnImmovableBody_CombinesFrictionAsTheRootOfTheProduct()
        {
            using WorldLifetime<GrazeWorld> world = Ecs.CreateWorld<GrazeWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<GrazeWorld>(space.Shapes.Box(new Vector3(1, 1000, 1000), friction: 1));
            Entity<GrazeWorld> bullet = TestBodies.Bullet<GrazeWorld>(new Vector3D(-2, 0, 0), new Vector3(100, 1000, 0), friction: 0.25f);

            Assert.HasCount(1, RunPhases<GrazeWorld>(space, 0.1).Particles);

            // Restitution 0 takes the 100 m/s into the wall; friction sqrt(0.25 * 1) = 0.5 takes at most half that from the 1000 m/s along it.
            Assert.AreEqual(0f, bullet.Linear().X, 1e-3f);
            Assert.AreEqual(950f, bullet.Linear().Y, 1e-2f);
            Assert.AreEqual(10 + 950 * 0.09, bullet.Position().Y, 0.1, "it slides on along the wall");
            Assert.AreEqual(-1, bullet.Position().X, 0.011, "touching the wall");
        }

        [TestMethod]
        public void StepParticles_SeveralParticlesHittingOneBody_GiveItEveryImpulse()
        {
            using WorldLifetime<VolleyWorld> world = Ecs.CreateWorld<VolleyWorld>();
            var space = new PhysicsSpace();
            Entity<VolleyWorld> ball = TestBodies.Ship<VolleyWorld>(space.Shapes.Sphere(1), mass: 10);
            TestBodies.Bullet<VolleyWorld>(new Vector3D(-5, 0, 0), new Vector3(100, 0, 0));
            TestBodies.Bullet<VolleyWorld>(new Vector3D(0, 5, 0), new Vector3(0, -200, 0), mass: 2);
            TestBodies.Bullet<VolleyWorld>(new Vector3D(0, 0, -5), new Vector3(0, 0, 300), mass: 3);
            TestBodies.Bullet<VolleyWorld>(new Vector3D(5, 0, 0), new Vector3(-50, 0, 0));

            List<Contact> contacts = RunPhases<VolleyWorld>(space, 0.1).Particles;

            Assert.HasCount(4, contacts);
            Vector3 impulses = contacts.Aggregate(Vector3.Zero, (sum, contact) => sum + NormalOf(contact) * contact.NormalImpulse);
            TestPrimitives.AreNear(impulses / 10, ball.Linear(), 1e-3f, "the ball's velocity is the sum of the impulses over its mass");
        }

        private readonly struct OffCentreWorld : IWorld;

        private readonly struct BounceOffWorld : IWorld;

        private readonly struct GrazeWorld : IWorld;

        private readonly struct VolleyWorld : IWorld;
    }

    [TestClass]
    public class ParticleSecondLeg
    {
        [TestMethod]
        public void StepParticles_ReboundAcrossAPlate_StopsTouchingItWithNoContactAndNoChangeOfVelocity()
        {
            using WorldLifetime<RicochetWorld> world = Ecs.CreateWorld<RicochetWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<RicochetWorld>(space.Shapes.Box(new Vector3(1, 10, 10)));
            Entity<RicochetWorld> plate = TestBodies.Rock<RicochetWorld>(space.Shapes.Box(new Vector3(0.05f, 2, 2)), new Vector3D(-10, 0, 0));
            Entity<RicochetWorld> bullet = TestBodies.Bullet<RicochetWorld>(new Vector3D(-3, 0, 0), new Vector3(100, 0, 0), radius: 0.1f, restitution: 1);

            Assert.HasCount(1, RunPhases<RicochetWorld>(space, 0.2).Particles, "the wall only");

            Assert.AreEqual(-100f, bullet.Linear().X, 1e-3f);
            Assert.AreEqual(-9.85, bullet.Position().X, 0.011, "without the second cast it would end at x = -19.2, past the plate");
            Contact next = RunPhases<RicochetWorld>(space, 0.2).Particles.Single();
            Assert.AreEqual((Entity)plate, next.B);
            Assert.AreEqual(0f, next.Time);
            Assert.AreEqual(100f, next.ClosingSpeed, 1e-2f);
        }

        [TestMethod]
        public void StepParticles_ParticleBouncingIntoACorner_EndsTouchingOutsideBothWalls()
        {
            using WorldLifetime<CornerShotWorld> world = Ecs.CreateWorld<CornerShotWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<CornerShotWorld>(space.Shapes.Box(new Vector3(1, 10, 10)), new Vector3D(1, 0, 0));
            TestBodies.Rock<CornerShotWorld>(space.Shapes.Box(new Vector3(10, 1, 10)), new Vector3D(0, -1, 0));
            Entity<CornerShotWorld> bullet = TestBodies.Bullet<CornerShotWorld>(new Vector3D(-6, 5, 0), new Vector3(700, -700, 0), radius: 0.1f, restitution: 1);

            Contact contact = RunPhases<CornerShotWorld>(space, 0.1).Particles.Single();

            Assert.AreEqual(-1.1, contact.PointX, 0.02, "the floor first");
            Vector3D end = bullet.Position();
            Assert.AreEqual(-0.1, end.X, 0.011, "stopped touching the wall");
            Assert.IsGreaterThanOrEqualTo(0.09, end.Y, "above the floor");
            TestPrimitives.AreNear(new Vector3(700, 700, 0), bullet.Linear(), 1e-2f, "the velocity of the bounce off the floor");
        }

        [TestMethod]
        public void StepParticles_ParticleBouncingOffABody_DoesNotHitItAgainOnItsSecondLeg()
        {
            using WorldLifetime<OnceWorld> world = Ecs.CreateWorld<OnceWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<OnceWorld>(space.Shapes.Sphere(5));
            Entity<OnceWorld> bullet = TestBodies.Bullet<OnceWorld>(new Vector3D(-10, 1, 0), new Vector3(100, 0, 0), radius: 0.2f, restitution: 0.1f, friction: 1);

            Assert.HasCount(1, RunPhases<OnceWorld>(space, 0.1).Particles);
            Assert.IsGreaterThan(5.2 - 0.011, Distance(bullet.Position()), "it leaves the sphere it bounced off");
        }

        private static double Distance(Vector3D point) => Math.Sqrt(point.X * point.X + point.Y * point.Y + point.Z * point.Z);

        private readonly struct RicochetWorld : IWorld;

        private readonly struct CornerShotWorld : IWorld;

        private readonly struct OnceWorld : IWorld;
    }

    [TestClass]
    public class ParticleOverlap
    {
        [TestMethod]
        public void StepParticles_ParticleStartingInsideABody_IsPushedOutAlongTheNormalByTheWholeDepth()
        {
            using WorldLifetime<InsideWorld> world = Ecs.CreateWorld<InsideWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<InsideWorld>(space.Shapes.Box(Vector3.One));
            Entity<InsideWorld> bullet = TestBodies.Bullet<InsideWorld>(new Vector3D(0.8, 0.1, 0.2), Vector3.Zero, radius: 0.1f);

            Contact contact = RunPhases<InsideWorld>(space, 0.1).Particles.Single();

            Assert.AreEqual(0f, contact.Time);
            Assert.AreEqual(0.3f, contact.Depth, 1e-5f);
            TestPrimitives.AreNear(-Vector3.UnitX, NormalOf(contact), 1e-5f, "from the particle toward the body");
            Assert.AreEqual(new Vector3D(1.1, 0.1, 0.2).X, bullet.Position().X, 1e-5);
            Assert.AreEqual(0.1, bullet.Position().Y, 1e-6);
        }

        private readonly struct InsideWorld : IWorld;
    }
}
