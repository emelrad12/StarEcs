using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Second-leg hits between a body and one at least ten times as heavy. The heavy one goes on as if it had met nothing and the light one goes along with it,
/// so the two touch when the tick ends. Neither velocity changes, and the next tick finds the pair touching at time 0.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class HeavyBodies
    {
        /// <summary>The tick of these tests, in seconds.</summary>
        private const double Seconds = 0.1;

        [TestMethod]
        public void StepBodies_HeavyBodyMeetingASecondLightOne_GoesOnAndTakesItAlong()
        {
            using WorldLifetime<SecondWorld> world = Ecs.CreateWorld<SecondWorld>();
            var space = new PhysicsSpace();
            Entity<SecondWorld> ram = Ram<SecondWorld>(space, 20);
            // The ram's front starts at x = 1 and ends at x = 3. It meets the first ball at x = 1.5 and the second at x = 2.
            Light<SecondWorld>(space, new Vector3D(2, 3, 0));
            Entity<SecondWorld> second = Light<SecondWorld>(space, new Vector3D(2.5, -3, 0));

            Assert.HasCount(1, RunTick<SecondWorld>(space, Seconds), "the first ball only");

            Assert.AreEqual(2, ram.Position().X, 1e-3, "the ram travels its whole tick");
            Assert.AreEqual(20f, ram.Linear().X, 1e-3f);
            Assert.AreEqual(3.5, second.Position().X, 0.011, "the second ball ends at the ram's front");
            Assert.AreEqual(Vector3.Zero, second.Linear());
            Contact next = RunTick<SecondWorld>(space, Seconds).Single(contact => contact.A == (Entity)second || contact.B == (Entity)second);
            Assert.AreEqual(0f, next.Time);
            Assert.AreEqual(20f, next.ClosingSpeed, 0.01f);
        }

        [TestMethod]
        public void StepBodies_LightBodyReboundingIntoAHeavyOne_DoesNotStopIt()
        {
            using WorldLifetime<ReboundIntoWorld> world = Ecs.CreateWorld<ReboundIntoWorld>();
            var space = new PhysicsSpace();
            Entity<ReboundIntoWorld> ram = Ram<ReboundIntoWorld>(space, 20);
            TestBodies.Rock<ReboundIntoWorld>(space.Shapes.Box(new Vector3(1, 10, 10)), new Vector3D(9, 0, 0));
            // It bounces off the rock's face at x = 8 after 5 ms, and meets the ram on its way back.
            Entity<ReboundIntoWorld> ball = Light<ReboundIntoWorld>(space, new Vector3D(7, 0, 0), new Vector3(100, 0, 0));

            Assert.HasCount(1, RunTick<ReboundIntoWorld>(space, Seconds), "the rock only");

            Assert.AreEqual(2, ram.Position().X, 1e-3);
            Assert.AreEqual(3.5, ball.Position().X, 0.011, "the ball ends at the ram's front");
            Assert.AreEqual(-100f, ball.Linear().X, 1e-3f);
        }

        [TestMethod]
        public void StepBodies_HeavyBodySlowedByAnother_TakesLightOnesNoFurtherThanItGoes()
        {
            using WorldLifetime<StoppedWorld> world = Ecs.CreateWorld<StoppedWorld>();
            var space = new PhysicsSpace();
            Entity<StoppedWorld> ram = Ram<StoppedWorld>(space, 20);
            Light<StoppedWorld>(space, new Vector3D(2, 3, 0));
            Entity<StoppedWorld> taken = Light<StoppedWorld>(space, new Vector3D(2.5, -3, 0));
            Entity<StoppedWorld> beyond = Light<StoppedWorld>(space, new Vector3D(3.3, 3, 3));
            // A body of the same mass, which the ram's front meets at x = 2.5.
            TestBodies.Ship<StoppedWorld>(space.Shapes.Box(new Vector3(0.5f)), new Vector3D(3, 0, 0), mass: 1e6, inertia: 1e7f);

            RunTick<StoppedWorld>(space, Seconds);

            Assert.AreEqual(1.75, ram.Position().X, 0.011, "after 1.5 m the two go on at the half of the ram's speed that each has of their momentum");
            Assert.AreEqual(3.25, taken.Position().X, 0.02);
            Assert.AreEqual(new Vector3D(3.3, 3, 3), beyond.Position(), "the ram does not reach this one");
        }

        /// <remarks>The light ball's own contact, with a rock, was resolved before the ram's second leg is swept, and comes later than the ram reaches it.</remarks>
        [TestMethod]
        public void StepBodies_HeavyBodyMeetingALightOneBeforeItsOwnContact_TakesItAlong()
        {
            using WorldLifetime<LaterContactWorld> world = Ecs.CreateWorld<LaterContactWorld>();
            var space = new PhysicsSpace();
            Entity<LaterContactWorld> ram = Ram<LaterContactWorld>(space, 40);
            Light<LaterContactWorld>(space, new Vector3D(1.6, 3, 0));
            // It slides across the ram's front, which reaches it after 25 ms, to a rock that the ram does not see and that it would reach after 80 ms.
            Entity<LaterContactWorld> ball = Light<LaterContactWorld>(space, new Vector3D(2.5, -4, 0), new Vector3(0, 20, 0));
            TestBodies.Rock<LaterContactWorld>(space.Shapes.Box(new Vector3(0.5f)), new Vector3D(2.5, -1.4, 0), layers: 2);

            RunTick<LaterContactWorld>(space, Seconds);

            Assert.AreEqual(4, ram.Position().X, 1e-3);
            Assert.AreEqual(5.5, ball.Position().X, 0.011, "the ball ends at the ram's front");
        }

        [TestMethod]
        public void StepParticles_BulletMeetingABodyThatIsTakenAlong_HitsItWhereItIsThen()
        {
            using WorldLifetime<BulletWorld> world = Ecs.CreateWorld<BulletWorld>();
            var space = new PhysicsSpace();
            Ram<BulletWorld>(space, 200);
            Light<BulletWorld>(space, new Vector3D(2, 3, 0));
            Entity<BulletWorld> taken = Light<BulletWorld>(space, new Vector3D(2.5, -3, 0));
            // The ball is at x = 11.5 halfway through the tick, between 2.5, where the ram met it, and 21.5, where it ends. The bullet is there then too.
            Entity<BulletWorld> bullet = TestBodies.Bullet<BulletWorld>(new Vector3D(11.5, -23, 0), new Vector3(0, 400, 0));

            space.StepBodies<BulletWorld>(Seconds);
            space.StepInterceptors<BulletWorld>();
            space.StepParticles<BulletWorld>();

            Contact hit = space.Contacts.All().Single();
            Assert.AreEqual((Entity)bullet, hit.A);
            Assert.AreEqual((Entity)taken, hit.B);
            Assert.AreEqual(11.5, hit.PointX, 0.01);
        }

        [TestMethod]
        public void RayCast_AfterABodyWasTakenAlong_FindsItWhereItEnded()
        {
            using WorldLifetime<RayWorld> world = Ecs.CreateWorld<RayWorld>();
            var space = new PhysicsSpace();
            Ram<RayWorld>(space, 2000);
            Light<RayWorld>(space, new Vector3D(2, 3, 0));
            Entity<RayWorld> taken = Light<RayWorld>(space, new Vector3D(2.5, -3, 0));

            RunTick<RayWorld>(space, Seconds);

            Assert.AreEqual(201.5, taken.Position().X, 0.011);
            Assert.IsTrue(space.RayCast(new Ray(201.5, -50, 0, Vector3.UnitY, 100, 0, TestBodies.AllLayers, 0), out RayHit hit));
            Assert.AreEqual((Entity)taken, hit.Entity);
        }

        /// <summary>A hull full of loose balls speeds up as fast as an empty one, and its walls keep every ball inside.</summary>
        [TestMethod]
        public void StepBodies_PushedHullFullOfLooseBalls_TravelsAsFarAsAnEmptyOne()
        {
            using WorldLifetime<HullWorld> world = Ecs.CreateWorld<HullWorld>();
            var space = new PhysicsSpace();
            int walls = space.Shapes.Register(new ShapeDefinition(new[]
            {
                Primitive.Box(new Vector3(-11, 0, 0), Quaternion.Identity, new Vector3(1, 12, 12)), Primitive.Box(new Vector3(11, 0, 0), Quaternion.Identity, new Vector3(1, 12, 12)),
                Primitive.Box(new Vector3(0, -11, 0), Quaternion.Identity, new Vector3(12, 1, 12)), Primitive.Box(new Vector3(0, 11, 0), Quaternion.Identity, new Vector3(12, 1, 12)),
                Primitive.Box(new Vector3(0, 0, -11), Quaternion.Identity, new Vector3(12, 12, 1)), Primitive.Box(new Vector3(0, 0, 11), Quaternion.Identity, new Vector3(12, 12, 1)),
            }, 0.2f, 0.4f));
            Entity<HullWorld> full = TestBodies.Ship<HullWorld>(walls, mass: 1e6, inertia: 1e8f), empty = TestBodies.Ship<HullWorld>(walls, new Vector3D(0, 1000, 0), mass: 1e6, inertia: 1e8f);
            int ball = space.Shapes.Sphere(1, 0.2f, 0.4f);
            var random = new Random(5);
            var balls = new List<Entity<HullWorld>>();
            for (int index = 0; index < 125; index++)
            {
                var cell = new Vector3D(index % 5 * 4 - 8, index / 5 % 5 * 4 - 8, index / 25 * 4 - 8);
                balls.Add(TestBodies.Ship<HullWorld>(ball, cell, new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f)));
            }

            for (int tick = 0; tick < 200; tick++)
            {
                full.Set(new WrenchComponent { ForceX = 2e6f });
                empty.Set(new WrenchComponent { ForceX = 2e6f });
                RunTick<HullWorld>(space, Seconds);
            }

            double travelled = empty.Position().X;
            Assert.AreEqual(400, travelled, 5, "2 m/s² for 20 s");
            Assert.AreEqual(travelled, full.Position().X, 0.02 * travelled);
            Vector3D hull = full.Position();
            foreach (Entity<HullWorld> loose in balls)
            {
                Vector3D at = loose.Position();
                Assert.IsLessThan(11, Math.Max(Math.Abs(at.X - hull.X), Math.Max(Math.Abs(at.Y - hull.Y), Math.Abs(at.Z - hull.Z))), "a ball left the hull");
            }
        }

        /// <summary>A flat box of 1,000 t at the origin, 1 m from its middle to its front, that moves along X.</summary>
        private static Entity<TWorld> Ram<TWorld>(PhysicsSpace space, float speed) where TWorld : struct, IWorld =>
            TestBodies.Ship<TWorld>(space.Shapes.Box(new Vector3(1, 5, 5)), velocity: new Vector3(speed, 0, 0), mass: 1e6, layers: 1, mask: 1, inertia: 1e8f);

        /// <summary>A ball of 1 kg and 0.5 m that keeps its speed when it bounces.</summary>
        private static Entity<TWorld> Light<TWorld>(PhysicsSpace space, Vector3D position, Vector3 velocity = default) where TWorld : struct, IWorld =>
            TestBodies.Ship<TWorld>(space.Shapes.Sphere(0.5f, restitution: 1), position, velocity);

        private readonly struct SecondWorld : IWorld;

        private readonly struct ReboundIntoWorld : IWorld;

        private readonly struct StoppedWorld : IWorld;

        private readonly struct LaterContactWorld : IWorld;

        private readonly struct BulletWorld : IWorld;

        private readonly struct RayWorld : IWorld;

        private readonly struct HullWorld : IWorld;
    }
}
