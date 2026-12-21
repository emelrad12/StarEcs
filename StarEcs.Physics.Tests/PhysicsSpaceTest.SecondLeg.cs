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
        /// meets C, and both stop there: C had no contact, so it stops where it is at that moment rather than going on into or through B.
        /// </remarks>
        [TestMethod]
        public void StepBodies_StaleContactPartnerCrossingTheNewPath_StopsBothWhereTheyMeet()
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
                float gap = space.Gap(b, c);
                Assert.IsTrue(gap is >= -0.01f and <= 0.02f, $"{what}: B and C end touching, gap {gap}");
                Assert.IsLessThan(start.X + velocity.X * 0.1 - 0.1, c.Position().X, $"{what}: C stopped short of its end");
                Assert.AreEqual(velocity, c.Linear(), $"{what}: C keeps its velocity");

                Contact next = RunTick<StaleCrossWorld>(space, 0.1).Single();
                Assert.AreEqual(0f, next.Time, what);
                CollectionAssert.AreEquivalent(new[] { (Entity)b, (Entity)c }, new[] { next.A, next.B }, $"{what}: the next tick finds B against C");
                Assert.IsGreaterThan(0f, next.ClosingSpeed, what);
                Assert.IsGreaterThanOrEqualTo(-0.02f, space.Gap(b, c), what);
            }
        }

        [TestMethod]
        public void StepBodies_SecondLegsMeeting_CutsBothWhereTheyMeet()
        {
            // Two balls bounce off their own walls at 0.05 and come back toward each other at 100 m/s each, so they meet at 0.15. Without the cut the second
            // ball, swept after the first had stopped, would go on through it.
            using WorldLifetime<MeetWorld> world = Ecs.CreateWorld<MeetWorld>();
            var space = new PhysicsSpace();
            int ball = space.Shapes.Sphere(0.5f, restitution: 1), wall = space.Shapes.Box(new Vector3(1, 10, 10));
            TestBodies.Rock<MeetWorld>(wall, new Vector3D(-3, 0, 0));
            TestBodies.Rock<MeetWorld>(wall, new Vector3D(3, 0, 0));
            Entity<MeetWorld> left = TestBodies.Ship<MeetWorld>(ball, new Vector3D(-1, 0, 0), new Vector3(-100, 0, 0));
            Entity<MeetWorld> right = TestBodies.Ship<MeetWorld>(ball, new Vector3D(1, 0, 0), new Vector3(100, 0, 0));

            Assert.HasCount(2, RunTick<MeetWorld>(space, 0.1), "the two wall hits");

            Assert.AreEqual(-0.5, left.Position().X, 0.011);
            Assert.AreEqual(0.5, right.Position().X, 0.011);
            Assert.AreEqual(100f, left.Linear().X, 1e-3f);
            Assert.AreEqual(-100f, right.Linear().X, 1e-3f);
            Contact next = RunTick<MeetWorld>(space, 0.1).Single();
            Assert.AreEqual(0f, next.Time);
            Assert.AreEqual(200f, next.ClosingSpeed, 0.01f);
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

        private readonly struct MeetWorld : IWorld;
    }
}
