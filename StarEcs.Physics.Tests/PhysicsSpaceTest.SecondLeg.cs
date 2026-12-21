using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// The second leg of a tick: after its first contact a body goes on with its new velocity, and that leg is swept too. At a second hit the body stops there
/// for the rest of the tick, with no contact and no change of velocity, and the next tick finds the pair touching at time 0.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class SecondLeg
    {
        [TestMethod]
        public void StepBodies_CornerHitOffCentre_EndsTouchingTheTargetAndStaysOutOfItOverTheNextTicks()
        {
            using WorldLifetime<CornerWorld> world = Ecs.CreateWorld<CornerWorld>();
            var space = new PhysicsSpace();
            Entity<CornerWorld> target = TestBodies.Ship<CornerWorld>(space.Shapes.Sphere(5), mass: 1e6, inertia: 1e7f);
            Entity<CornerWorld> mover = TestBodies.Ship<CornerWorld>(space.Shapes.Box(new Vector3(0.5f)), new Vector3D(-26, 1.5, 0), new Vector3(2000, 0, 0));

            Assert.HasCount(1, RunTick<CornerWorld>(space, 0.02));
            float gap = space.Gap(target, mover);
            Assert.IsTrue(gap is >= -0.01f and <= 0.02f, $"the mover ends touching the target: gap {gap}");

            List<Contact> next = RunTick<CornerWorld>(space, 0.02);
            Contact contact = next.Single();
            Assert.AreEqual(0f, contact.Time);
            Assert.IsGreaterThan(0f, contact.ClosingSpeed);
            for (int tick = 3; tick <= 10; tick++)
            {
                Assert.IsGreaterThanOrEqualTo(-0.02f, space.Gap(target, mover), $"tick {tick - 1}");
                RunTick<CornerWorld>(space, 0.02);
            }
        }

        [TestMethod]
        public void StepBodies_ReboundAcrossAThinBody_StopsTouchingItWithNoContactAndNoChangeOfVelocity()
        {
            using WorldLifetime<ReboundWorld> world = Ecs.CreateWorld<ReboundWorld>();
            var space = new PhysicsSpace();
            (Entity<ReboundWorld> ball, Entity<ReboundWorld> wall, Entity<ReboundWorld> plate) = Rebound<ReboundWorld>(space);

            Contact contact = RunTick<ReboundWorld>(space, 0.2).Single();

            Assert.AreEqual((Entity)ball, contact.A);
            Assert.AreEqual((Entity)wall, contact.B);
            Assert.AreEqual(-100f, ball.Linear().X, 1e-3f, "the ball keeps the velocity of its bounce");
            Assert.AreEqual(-9.45, ball.Position().X, 0.011, "without the sweep the ball would end at x = -21, beyond the plate");
            float gap = space.Gap(plate, ball);
            Assert.IsTrue(gap is >= 0 and <= 0.011f, $"touching the plate: gap {gap}");
            Assert.AreEqual(Vector3.Zero, plate.Linear());
            Assert.AreEqual(new Vector3D(-10, 0, 0), plate.Position());
        }

        [TestMethod]
        public void StepBodies_TickAfterASecondLegStop_ReportsTheTouchingPairAtTimeZero()
        {
            using WorldLifetime<NextWorld> world = Ecs.CreateWorld<NextWorld>();
            var space = new PhysicsSpace();
            (Entity<NextWorld> ball, _, Entity<NextWorld> plate) = Rebound<NextWorld>(space);
            RunTick<NextWorld>(space, 0.2);

            Contact contact = RunTick<NextWorld>(space, 0.2).Single();

            Assert.AreEqual((Entity)ball, contact.A);
            Assert.AreEqual((Entity)plate, contact.B);
            Assert.AreEqual(0f, contact.Time);
            Assert.AreEqual(0f, contact.Depth);
            Assert.AreEqual(100f, contact.ClosingSpeed, 1e-2f);
            Assert.AreEqual(100f, contact.NormalImpulse, 0.05f, "equal masses with restitution 1 trade velocities");
            Assert.AreEqual(0f, ball.Linear().X, 1e-3f);
            Assert.AreEqual(-100f, plate.Linear().X, 1e-3f);
        }

        /// <remarks>
        /// B's contact with C, found along B's old path, is dropped once A turns B away early. C keeps its path and crosses B's new one, so B's second leg
        /// stops where it meets C. C has no contact, so it is not stopped: it goes on through the place B stopped at. These cases check what the rule
        /// does promise; that C ends inside B, or passes through it when fast, is the open question reported with this stage.
        /// </remarks>
        [TestMethod]
        public void StepBodies_StaleContactPartnerCrossingTheNewPath_StopsTheTurnedBodyWhereItMeetsThePartner()
        {
            foreach ((Vector3D start, Vector3 velocity) in new[] { (new Vector3D(-40, 0, 0), new Vector3(800, 100, 0)), (new Vector3D(-9.85, 0, 0), new Vector3(250, 100, 0)) })
            {
                string what = $"C at {velocity}";
                using WorldLifetime<StaleCrossWorld> world = Ecs.CreateWorld<StaleCrossWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(0.5f, restitution: 1);
                Entity<StaleCrossWorld> a = TestBodies.Ship<StaleCrossWorld>(shape, new Vector3D(-3, 2, 0), new Vector3(100, 0, 0), mass: 1e6);
                Entity<StaleCrossWorld> b = TestBodies.Ship<StaleCrossWorld>(shape, new Vector3D(0, 0, 0), new Vector3(0, 100, 0));
                Entity<StaleCrossWorld> c = TestBodies.Ship<StaleCrossWorld>(shape, start, velocity);

                Contact contact = RunTick<StaleCrossWorld>(space, 0.1).Single();

                Assert.AreEqual((Entity)b, contact.B, $"{what}: only A against B");
                Assert.AreEqual(start + velocity * 0.1f, c.Position(), $"{what}: C keeps its path");
                Assert.AreEqual(velocity, c.Linear(), what);
                Assert.IsLessThan(16.09, b.Position().X, $"{what}: B's second leg stops short of its end at x = 16.09");
                Vector3 bVelocity = b.Linear();
                List<Contact> next = RunTick<StaleCrossWorld>(space, 0.1);
                Assert.IsTrue(next.All(found => found.Time == 0), $"{what}: anything left is found at the start of the next tick");
                Assert.IsGreaterThanOrEqualTo(-0.02f, space.Gap(b, c), $"{what}: and resolved there");
                if (next.Count == 0) Assert.AreEqual(bVelocity, b.Linear(), what);
            }
        }

        /// <summary>
        /// A ball 0.5 m from an immovable wall bounces off it at 100 m/s early in a 0.2 s tick, and its rebound runs 19.5 m back across a thin plate 8.5 m away.
        /// </summary>
        private static (Entity<TWorld> Ball, Entity<TWorld> Wall, Entity<TWorld> Plate) Rebound<TWorld>(PhysicsSpace space) where TWorld : struct, IWorld
        {
            Entity<TWorld> ball = TestBodies.Ship<TWorld>(space.Shapes.Sphere(0.5f, restitution: 1), new Vector3D(-2, 0, 0), new Vector3(100, 0, 0));
            Entity<TWorld> wall = TestBodies.Rock<TWorld>(space.Shapes.Box(new Vector3(1, 10, 10)));
            Entity<TWorld> plate = TestBodies.Ship<TWorld>(space.Shapes.Box(new Vector3(0.05f, 2, 2)), new Vector3D(-10, 0, 0));
            return (ball, wall, plate);
        }

        private readonly struct CornerWorld : IWorld;

        private readonly struct ReboundWorld : IWorld;

        private readonly struct NextWorld : IWorld;

        private readonly struct StaleCrossWorld : IWorld;
    }
}
