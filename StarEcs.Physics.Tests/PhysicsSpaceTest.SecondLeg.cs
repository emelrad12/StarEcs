using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// The second leg of a tick: after its first contact a body goes on with its new velocity, and that leg is swept too. From a second hit on the two bodies go
/// on together, as their momentum would carry them, for the rest of the tick, with no contact and no change of velocity, and the next tick finds the pair
/// touching at time 0.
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
        public void StepBodies_ReboundAcrossAThinBody_GoesOnTouchingItWithNoContactAndNoChangeOfVelocity()
        {
            using WorldLifetime<ReboundWorld> world = Ecs.CreateWorld<ReboundWorld>();
            var space = new PhysicsSpace();
            (Entity<ReboundWorld> ball, Entity<ReboundWorld> wall, Entity<ReboundWorld> plate) = Rebound<ReboundWorld>(space);

            Contact contact = RunTick<ReboundWorld>(space, 0.2).Single();

            Assert.AreEqual((Entity)ball, contact.A);
            Assert.AreEqual((Entity)wall, contact.B);
            Assert.AreEqual(-100f, ball.Linear().X, 1e-3f, "the ball keeps the velocity of its bounce");
            // They meet when the ball is at x = -9.45 with 11.55 m to go, and share that way, because they weigh the same.
            Assert.AreEqual(-9.45 - 11.55 / 2, ball.Position().X, 0.011, "without the sweep the ball would end at x = -21, beyond the plate");
            float gap = space.Gap(plate, ball);
            Assert.IsTrue(gap is >= 0 and <= 0.011f, $"touching the plate: gap {gap}");
            Assert.AreEqual(Vector3.Zero, plate.Linear());
            Assert.AreEqual(-10 - 11.55 / 2, plate.Position().X, 0.011);
        }

        [TestMethod]
        public void StepBodies_TickAfterASecondLegHit_ReportsTheTouchingPairAtTimeZero()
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
        /// meets C, and both go on together from there: C had no contact, so it leaves its path at that moment rather than going on into or through B.
        /// </remarks>
        [TestMethod]
        public void StepBodies_StaleContactPartnerCrossingTheNewPath_GoesOnWithItFromWhereTheyMeet()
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
                Assert.IsLessThan(start.X + velocity.X * 0.1 - 0.02, c.Position().X, $"{what}: B holds C back");
                Assert.AreEqual(velocity, c.Linear(), $"{what}: C keeps its velocity");

                Contact next = RunTick<StaleCrossWorld>(space, 0.1).Single();
                Assert.AreEqual(0f, next.Time, what);
                Assert.AreSequenceEqual(new[] { (Entity)b, (Entity)c }, new[] { next.A, next.B }, SequenceOrder.InAnyOrder, $"{what}: the next tick finds B against C");
                Assert.IsGreaterThan(0f, next.ClosingSpeed, what);
                Assert.IsGreaterThanOrEqualTo(-0.02f, space.Gap(b, c), what);
            }
        }

        [TestMethod]
        public void StepBodies_SecondLegsMeetingHeadOn_EndsBothWhereTheyMeet()
        {
            // Two balls bounce off their own walls at 0.05 and come back toward each other at 100 m/s each, so they meet at 0.15. Together they have no momentum,
            // so they stay there. Were only the first to change its path, the second, swept after it, would go on through it.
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

        [TestMethod]
        public void StepBodies_SecondLegsMeeting_GoOnTheSameHoweverFastEverythingMoves()
        {
            foreach (float drift in new[] { 0f, 300f, -2000f })
            {
                using WorldLifetime<DriftWorld> world = Ecs.CreateWorld<DriftWorld>();
                var space = new PhysicsSpace();
                int ball = space.Shapes.Sphere(0.5f, restitution: 1), wall = space.Shapes.Box(new Vector3(1, 10, 10));
                var along = new Vector3(0, drift, 0);
                TestBodies.Ship<DriftWorld>(wall, new Vector3D(-3, 0, 0), along, mass: 1e6, inertia: 1e7f);
                TestBodies.Ship<DriftWorld>(wall, new Vector3D(3, 0, 0), along, mass: 1e6, inertia: 1e7f);
                Entity<DriftWorld> left = TestBodies.Ship<DriftWorld>(ball, new Vector3D(-1, 0, 0), along + new Vector3(-40, 0, 0));
                Entity<DriftWorld> right = TestBodies.Ship<DriftWorld>(ball, new Vector3D(1.25, 0, 0), along + new Vector3(20, 0, 0));

                RunTick<DriftWorld>(space, 0.1);

                // Both leave their walls after 0.0125 s with 2 m between them, the left one at 40 m/s and the right one at 20 m/s. They meet a thirtieth of a
                // second later, with the left one at x = -1.5 + 1.333, and go on to the right together at 10 m/s for the 0.05417 s that are left.
                Assert.AreEqual(-1.5 + 1.3333 + 0.5417, left.Position().X, 0.03, $"at {drift} m/s");
                Assert.AreEqual(1, right.Position().X - left.Position().X, 0.012, $"at {drift} m/s the balls end the tick touching");
                Assert.AreEqual(drift * 0.1, left.Position().Y, 1e-3 + 1e-6 * Math.Abs(drift), $"at {drift} m/s the left one keeps up");
                Assert.AreEqual(drift * 0.1, right.Position().Y, 1e-3 + 1e-6 * Math.Abs(drift), $"at {drift} m/s the right one keeps up");
            }
        }

        [TestMethod]
        public void StepBodies_OverlappingAtStartThenSecondLegCrosses_UsesPushedPosition()
        {
            using WorldLifetime<PushedSecondLegWorld> world = Ecs.CreateWorld<PushedSecondLegWorld>();
            var space = new PhysicsSpace();
            int ball = space.Shapes.Sphere(1, restitution: 1);
            // Ship B overlaps Rock 1 at t = 0 and is pushed from x = 1.4 to x = 2.0 (layers: 2 so it does not touch A's wall).
            TestBodies.Rock<PushedSecondLegWorld>(ball, new Vector3D(0, 0, 0), layers: 2, mask: 2);
            Entity<PushedSecondLegWorld> pushed = TestBodies.Ship<PushedSecondLegWorld>(ball, new Vector3D(1.4, 0, 0), layers: 2, mask: 3);
            // Ship A overlaps Rock 2 at t = 0 (y = -2.1, Rock top -3.0 + radius 1.0 = -2.0) and bounces up at t = 0 past x = -0.1.
            TestBodies.Rock<PushedSecondLegWorld>(space.Shapes.Box(new Vector3(5, 1, 5)), new Vector3D(0, -4, 0), layers: 1, mask: 1);
            Entity<PushedSecondLegWorld> mover = TestBodies.Ship<PushedSecondLegWorld>(ball, new Vector3D(-0.1, -2.1, 0), new Vector3(0, -100, 0), layers: 1, mask: 3);

            RunTick<PushedSecondLegWorld>(space, 0.1);

            Assert.AreEqual(2.0, pushed.Position().X, 1e-3);
            Assert.AreEqual(8.0, mover.Position().Y, 0.02, "A passes clear of B's pushed position");
        }

        [TestMethod]
        public void StepBodies_SecondLegMeetingAHull_MovesWhatLiesInItWithItButNotWhatLiesInTheNext()
        {
            using WorldLifetime<ShovedWorld> world = Ecs.CreateWorld<ShovedWorld>();
            var space = new PhysicsSpace();
            Entity<ShovedWorld> hull = TestBodies.OpenHull<ShovedWorld>(space), next = TestBodies.OpenHull<ShovedWorld>(space, new Vector3D(12.3, 0, 0));
            int cube = space.Shapes.Box(new Vector3(0.5f));
            // Two lie side by side in the first hull, 1 m from its wall, and one in the other hull, which is near enough for all of them to be one pile.
            Entity<ShovedWorld> first = TestBodies.Ship<ShovedWorld>(cube, new Vector3D(0, 3.5, -4.495)), second = TestBodies.Ship<ShovedWorld>(cube, new Vector3D(0, 2.49, -4.495));
            Entity<ShovedWorld> inNext = TestBodies.Ship<ShovedWorld>(cube, new Vector3D(12.3, 3.5, -4.495));
            for (int tick = 0; tick < 10; tick++) Thrust();
            Vector3 firstAt = hull.PlaceOf(first), secondAt = hull.PlaceOf(second), nextAt = next.PlaceOf(inNext);
            Vector3D before = hull.Position();

            // A ball as heavy as the hull flies away from it, bounces off a rock and meets the hull on its way back.
            TestBodies.Rock<ShovedWorld>(space.Shapes.Box(new Vector3(5, 1, 5)), before + new Vector3(0, 12.5f, 0));
            TestBodies.Ship<ShovedWorld>(space.Shapes.Sphere(2, restitution: 1), before + new Vector3(0, 9, 0), new Vector3(0, 100, 0), mass: 1e6, inertia: 1e6f);
            Thrust();

            Assert.IsLessThan(-3f, (hull.Position() - before).Y, "the ball shoves the hull");
            TestPrimitives.AreNear(firstAt, hull.PlaceOf(first), 0.01f, "the cube by the wall");
            TestPrimitives.AreNear(secondAt, hull.PlaceOf(second), 0.01f, "the cube beside it");
            TestPrimitives.AreNear(nextAt, next.PlaceOf(inNext), 0.01f, "the cube in the other hull");

            void Thrust()
            {
                hull.Set(new WrenchComponent { ForceZ = 2e6f });
                next.Set(new WrenchComponent { ForceZ = 2e6f });
                RunTick<ShovedWorld>(space, 0.1);
            }
        }

        [TestMethod]
        public void StepBodies_SecondLegMeetingTwoBodiesAtOnce_AlwaysMeetsTheLowerEntry()
        {
            using WorldLifetime<TieSecondLegWorld> world = Ecs.CreateWorld<TieSecondLegWorld>();
            var space = new PhysicsSpace();
            int box = space.Shapes.Box(Vector3.One, restitution: 1);
            // Spawn (+1) before (-1): Morton order visits (-1) first, while entry order puts (+1) first.
            Entity<TieSecondLegWorld> first = TestBodies.Ship<TieSecondLegWorld>(box, new Vector3D(5, 1, -6.5), new Vector3(0, 0, 100), layers: 1, mask: 2, group: 7);
            Entity<TieSecondLegWorld> second = TestBodies.Ship<TieSecondLegWorld>(box, new Vector3D(5, -1, -6.5), new Vector3(0, 0, 100), layers: 1, mask: 2, group: 7);
            TestBodies.Rock<TieSecondLegWorld>(box, new Vector3D(-4, 0, 0), layers: 2, mask: 2);
            TestBodies.Ship<TieSecondLegWorld>(space.Shapes.Box(new Vector3(0.5f)), new Vector3D(-2, 0, 0), new Vector3(-100, 0, 0), layers: 2, mask: 3);

            RunTick<TieSecondLegWorld>(space, 0.1);

            Assert.IsLessThan(3.4, first.Position().Z, "the lower entry is the one held back");
            Assert.AreEqual(3.5, second.Position().Z, 1e-4, "the higher entry keeps moving");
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

        private readonly struct DriftWorld : IWorld;

        private readonly struct ShovedWorld : IWorld;

        private readonly struct PushedSecondLegWorld : IWorld;

        private readonly struct TieSecondLegWorld : IWorld;
    }
}
