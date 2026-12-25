using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Bodies of several pieces that got inside each other. Each two pieces have their own shortest way apart, and those ways may point against each other, so the
/// bodies need one way out that clears all their pieces. Being pushed out of an overlap never gives a body a speed.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class OverlappingHulls
    {
        /// <summary>
        /// How far bodies may still overlap once they are apart, in metres. Pieces count as touching up to a thousandth of the size of the smaller one, 1.6 cm here,
        /// and what a contact has parted may be off by a little.
        /// </summary>
        private const float Touching = 0.02f;

        /// <summary>The fastest a body may be, in m/s, that only an overlap has moved.</summary>
        private const float Still = 0.01f;

        [TestMethod]
        public void StepBodies_BodyAcrossTheSeamOfAFloorAndAWall_LeavesByTheShortestWayOutOfBoth()
        {
            using WorldLifetime<SeamWorld> world = Ecs.CreateWorld<SeamWorld>();
            var space = new PhysicsSpace();
            Entity<SeamWorld> hull = TestBodies.OpenHull<SeamWorld>(space);
            // The floor alone would push it up by 1.3 m and the wall alone down by 1.7 m. Down by 1.7 m clears both; up, the wall would still be in the way.
            Entity<SeamWorld> craft = TestBodies.Ship<SeamWorld>(space.Shapes.Box(new Vector3(3, 2, 1)), new Vector3D(0, 5, -5.3));

            Contact contact = RunTick<SeamWorld>(space, 0.1).Single();

            Assert.AreEqual(0f, contact.Time);
            Assert.AreEqual(1.7f, contact.Depth, 1e-3f);
            TestPrimitives.AreNear(-Vector3.UnitZ, new Vector3(contact.NormalX, contact.NormalY, contact.NormalZ) * (contact.A == (Entity)hull ? 1 : -1), 1e-3f, "from the hull to the craft");
            TestPrimitives.AreNear(new Vector3(0, 5, -7), hull.PlaceOf(craft), 1e-3f, "the craft");
            for (int tick = 0; tick < 10; tick++) RunTick<SeamWorld>(space, 0.1);
            TestPrimitives.AreNear(new Vector3(0, 5, -7), hull.PlaceOf(craft), 1e-2f, "the craft a second later");
            Assert.IsLessThan(Still, craft.Linear().Length());
            Assert.IsLessThan(Still, craft.Angular().Length());
        }

        [TestMethod]
        public void StepBodies_BodyInAFloorAndAWall_LeavesAcrossBothAtOnce()
        {
            using WorldLifetime<CornerWorld> world = Ecs.CreateWorld<CornerWorld>();
            var space = new PhysicsSpace();
            Entity<CornerWorld> hull = TestBodies.OpenHull<CornerWorld>(space);
            // It is 0.6 m deep in the floor and 0.8 m deep in the wall, and no straight way along one of the two leads out of both.
            Entity<CornerWorld> craft = TestBodies.Ship<CornerWorld>(space.Shapes.Box(new Vector3(3, 2, 1)), new Vector3D(0, 3.8, -4.6));

            RunTick<CornerWorld>(space, 0.1);

            TestPrimitives.AreNear(new Vector3(0, 3, -4), hull.PlaceOf(craft), 1e-3f, "the craft");
            Assert.IsLessThan(Still, craft.Linear().Length());
        }

        [TestMethod]
        public void StepBodies_TwoHullsSpawnedInsideEachOther_ArePartedInOneTickWithoutASpeed()
        {
            using WorldLifetime<PairsWorld> world = Ecs.CreateWorld<PairsWorld>();
            var space = new PhysicsSpace();
            int shape = Hull(space);
            var random = new Random(7);
            var pairs = new List<(Entity<PairsWorld> A, Entity<PairsWorld> B)>();
            for (int index = 0; index < 200; index++)
            {
                // The hulls are 40 m long, and the pairs too far from each other to meet.
                var at = new Vector3D(index * 500, 0, 0);
                pairs.Add((Turned<PairsWorld>(shape, at, random), Turned<PairsWorld>(shape, at + TestBodies.Direction(random) * (random.NextSingle() * 15), random)));
            }

            Assert.IsGreaterThan(150, pairs.Count(pair => space.Overlap(pair.A, pair.B) > 1), "most pairs overlap by more than a metre");

            RunTick<PairsWorld>(space, 0.1);

            foreach ((Entity<PairsWorld> a, Entity<PairsWorld> b) in pairs) AssertParted(space, [a, b]);
            for (int tick = 0; tick < 20; tick++) RunTick<PairsWorld>(space, 0.1);
            foreach ((Entity<PairsWorld> a, Entity<PairsWorld> b) in pairs) AssertParted(space, [a, b]);
        }

        [TestMethod]
        public void StepBodies_SeveralHullsSpawnedAtOnePlace_ArePartedWithinASecondWithoutASpeed()
        {
            using WorldLifetime<CrowdWorld> world = Ecs.CreateWorld<CrowdWorld>();
            var space = new PhysicsSpace();
            int shape = Hull(space);
            var random = new Random(11);
            var crowds = new List<List<Entity<CrowdWorld>>>();
            for (int index = 0; index < 20; index++)
            {
                var at = new Vector3D(index * 2000, 0, 0);
                crowds.Add([.. Enumerable.Range(0, 5).Select(_ => (Entity<CrowdWorld>)Turned<CrowdWorld>(shape, at + TestBodies.Direction(random) * (random.NextSingle() * 5), random))]);
            }

            for (int tick = 0; tick < 10; tick++) RunTick<CrowdWorld>(space, 0.1);

            foreach (List<Entity<CrowdWorld>> crowd in crowds) AssertParted(space, crowd);
        }

        [TestMethod]
        public void StepBodies_BodiesCrowdedAcrossASeam_AllComeOutWithoutASpeed()
        {
            using WorldLifetime<WedgeWorld> world = Ecs.CreateWorld<WedgeWorld>();
            var space = new PhysicsSpace();
            Entity<WedgeWorld> hull = TestBodies.OpenHull<WedgeWorld>(space);
            int shape = space.Shapes.Box(new Vector3(1.5f, 1, 0.5f), friction: 0.4f);
            // One is across the seam, and the others lie over and beside it, so its way out goes through them.
            Entity<WedgeWorld>[] craft =
            [
                TestBodies.Ship<WedgeWorld>(shape, new Vector3D(0, 5, -5.2)), TestBodies.Ship<WedgeWorld>(shape, new Vector3D(0, 3.9, -4.4)), TestBodies.Ship<WedgeWorld>(shape, new Vector3D(0, 4, -6.4)),
                TestBodies.Ship<WedgeWorld>(shape, new Vector3D(3, 4, -4.5)), TestBodies.Ship<WedgeWorld>(shape, new Vector3D(-3, 4, -4.5)),
            ];

            for (int tick = 0; tick < 20; tick++) RunTick<WedgeWorld>(space, 0.1);

            AssertParted(space, [hull, .. craft]);
        }

        /// <summary>The way out of the wall is only one of the things that the hull asks of the body: its floor must go on holding it.</summary>
        [TestMethod]
        public void StepBodies_BodyPushedOutOfAWallWhileAnotherPushesItDown_StaysOnTheFloor()
        {
            using WorldLifetime<HeldWorld> world = Ecs.CreateWorld<HeldWorld>();
            var space = new PhysicsSpace();
            Entity<HeldWorld> hull = TestBodies.OpenHull<HeldWorld>(space);
            int shape = space.Shapes.Box(new Vector3(1.5f, 1, 0.5f));
            // It lies on the floor and is 5 cm deep in the wall. The one above it is 60 cm deep in it.
            Entity<HeldWorld> lying = TestBodies.Ship<HeldWorld>(shape, new Vector3D(0, 4.05, -4.5)), above = TestBodies.Ship<HeldWorld>(shape, new Vector3D(0, 3.9, -4.1));

            RunTick<HeldWorld>(space, 0.1);

            TestPrimitives.AreNear(new Vector3(0, 4, -4.5f), hull.PlaceOf(lying), 0.02f, "the one on the floor");
            for (int tick = 0; tick < 10; tick++) RunTick<HeldWorld>(space, 0.1);
            TestPrimitives.AreNear(new Vector3(0, 4, -4.5f), hull.PlaceOf(lying), 0.02f, "the one on the floor a second later");
            Assert.AreEqual(-3.5f, hull.PlaceOf(above).Z, 0.02f, "the one above goes up instead");
        }

        /// <summary>
        /// A long body that has turned upright in a low room is a little in the floor and a little in the ceiling. The only place clear of both is outside, but it
        /// belongs in the room, where it fits as soon as it lies down.
        /// </summary>
        [TestMethod]
        public void StepBodies_LongBodyUprightInALowRoom_IsTurnedUntilItFitsAndNotPushedOut()
        {
            using WorldLifetime<RoomWorld> world = Ecs.CreateWorld<RoomWorld>();
            var space = new PhysicsSpace();
            Entity<RoomWorld> hull = LowRoom<RoomWorld>(space);
            Entity<RoomWorld> craft = TestBodies.Ship<RoomWorld>(space.Shapes.Box(new Vector3(3.5f, 0.5f, 0.5f)), inertia: 4);
            Quaternion upright = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 75 * MathF.PI / 180);
            craft.Set(new RotationComponent { X = upright.X, Y = upright.Y, Z = upright.Z, W = upright.W });
            Assert.IsGreaterThan(0.4f, space.Overlap(hull, craft));

            for (int tick = 0; tick < 100; tick++)
            {
                RunTick<RoomWorld>(space, 0.1);
                Assert.IsLessThan(3f, MathF.Abs(hull.PlaceOf(craft).Z), $"tick {tick}: it stays in the room");
            }

            Assert.IsLessThan(0.05f, space.Overlap(hull, craft));
            Assert.IsLessThan(1f, craft.Linear().Length());
        }

        /// <summary>No turning frees this one, so it leaves after all once it has been stuck for three seconds.</summary>
        [TestMethod]
        public void StepBodies_BodyTooBigForTheRoomItIsIn_IsPushedOutWithoutASpeed()
        {
            using WorldLifetime<TightWorld> world = Ecs.CreateWorld<TightWorld>();
            var space = new PhysicsSpace();
            Entity<TightWorld> hull = LowRoom<TightWorld>(space), craft = TestBodies.Ship<TightWorld>(space.Shapes.Box(new Vector3(8, 8, 3.3f)), mass: 100, inertia: 3000);

            for (int tick = 0; tick < 25; tick++) RunTick<TightWorld>(space, 0.1);
            Assert.IsLessThan(3f, MathF.Abs(hull.PlaceOf(craft).Z), "it is still in the room");
            for (int tick = 0; tick < 15; tick++) RunTick<TightWorld>(space, 0.1);

            AssertParted(space, [hull, craft]);
        }

        /// <summary>A body that a push holds in the corner of a hull stays pressed there: being pushed out of overlaps must not shake what only rests.</summary>
        [TestMethod]
        public void StepBodies_BodyPushedOutOfASeamAndThenPressedOnTheHull_LiesStill()
        {
            using WorldLifetime<PressedWorld> world = Ecs.CreateWorld<PressedWorld>();
            var space = new PhysicsSpace();
            Entity<PressedWorld> hull = TestBodies.OpenHull<PressedWorld>(space);
            Entity<PressedWorld> craft = TestBodies.Ship<PressedWorld>(space.Shapes.Box(new Vector3(3, 2, 1), friction: 0.4f), new Vector3D(0, 3.8, -4.6), inertia: 3);

            for (int tick = 0; tick < 50; tick++)
            {
                craft.Set(new WrenchComponent { ForceY = 1, ForceZ = -2 });
                RunTick<PressedWorld>(space, 0.1);
            }

            TestPrimitives.AreNear(new Vector3(0, 3, -4), hull.PlaceOf(craft), 0.02f, "the craft lies in the corner");
            Assert.IsLessThan(Still, craft.Linear().Length());
        }

        /// <summary>A hull 40 m long: a long middle, a tower on it, two wide wings that go through the middle, and a thin deck in front that starts inside it.</summary>
        private static int Hull(PhysicsSpace space) => space.Shapes.Register(new ShapeDefinition(new[]
        {
            Primitive.Box(Vector3.Zero, Quaternion.Identity, new Vector3(15, 4, 3)), Primitive.Box(new Vector3(-6, 0, 5), Quaternion.Identity, new Vector3(3, 2, 4)),
            Primitive.Box(new Vector3(-3, 0, 0), Quaternion.Identity, new Vector3(4, 14, 1)), Primitive.Box(new Vector3(8, 0, 0), Quaternion.Identity, new Vector3(2, 9, 1)),
            Primitive.Box(new Vector3(17, 0, -1), Quaternion.Identity, new Vector3(4, 5, 0.5f)),
        }, 0.1f, 0.4f));

        /// <summary>A hull of a floor and a ceiling 1 m thick, with 6 m between them.</summary>
        private static Entity<TWorld> LowRoom<TWorld>(PhysicsSpace space) where TWorld : struct, IWorld
        {
            Vector3 slab = new(10, 10, 0.5f);
            int room = space.Shapes.Register(new ShapeDefinition(new[]
            {
                Primitive.Box(new Vector3(0, 0, -3.5f), Quaternion.Identity, slab), Primitive.Box(new Vector3(0, 0, 3.5f), Quaternion.Identity, slab),
            }, 0, 0.4f));
            return TestBodies.Ship<TWorld>(room, mass: 1e6, inertia: 3e7f);
        }

        private static Entity<TWorld> Turned<TWorld>(int shape, Vector3D at, Random random) where TWorld : struct, IWorld
        {
            Entity<TWorld> hull = TestBodies.Ship<TWorld>(shape, at, mass: 1000, inertia: 1e5f);
            Quaternion turned = TestBodies.Turn(random);
            hull.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
            return hull;
        }

        private static void AssertParted<TWorld>(PhysicsSpace space, IReadOnlyList<Entity<TWorld>> bodies) where TWorld : struct, IWorld
        {
            for (int index = 0; index < bodies.Count; index++)
            {
                Assert.IsLessThan(Still, bodies[index].Linear().Length(), $"{bodies[index]}: speed");
                Assert.IsLessThan(Still, bodies[index].Angular().Length(), $"{bodies[index]}: spin");
                for (int other = index + 1; other < bodies.Count; other++) Assert.IsLessThan(Touching, space.Overlap(bodies[index], bodies[other]), $"{bodies[index]} in {bodies[other]}");
            }
        }

        private readonly struct SeamWorld : IWorld;

        private readonly struct CornerWorld : IWorld;

        private readonly struct PairsWorld : IWorld;

        private readonly struct CrowdWorld : IWorld;

        private readonly struct WedgeWorld : IWorld;

        private readonly struct HeldWorld : IWorld;

        private readonly struct RoomWorld : IWorld;

        private readonly struct TightWorld : IWorld;

        private readonly struct PressedWorld : IWorld;
    }
}
