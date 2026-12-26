using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Bodies of several pieces that got inside each other. Each two pieces have their own shortest way apart, and those ways may point against each other, so the
/// bodies need one way out that clears all their pieces. They drift along it slowly, which never gives a body a speed.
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

        /// <summary>
        /// The fastest a body may be, in m/s, that only an overlap has moved. The drift leaves an overlap to a contact if it is less than 1.6 cm more than touching
        /// pieces may have. The contact parts that at 3.2 cm/s at most, of which two equally heavy bodies get half each.
        /// </summary>
        private const float Still = 0.03f;

        /// <summary>How far an overlap may move a body in a tick of 0.1 s, in metres: 10 m/s, and a little for rounding.</summary>
        private const float Drift = 1 + 5e-3f;

        [TestMethod]
        public void StepBodies_BodyAcrossTheSeamOfAFloorAndAWall_DriftsOutByTheShortestWayOutOfBoth()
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
            TestPrimitives.AreNear(new Vector3(0, 5, -6.3f), hull.PlaceOf(craft), 1e-3f, "the craft after the first tick, at 10 m/s");
            contact = RunTick<SeamWorld>(space, 0.1).Single();
            TestPrimitives.AreNear(-Vector3.UnitZ, new Vector3(contact.NormalX, contact.NormalY, contact.NormalZ) * (contact.A == (Entity)hull ? 1 : -1), 1e-3f, "still the same way");
            TestPrimitives.AreNear(new Vector3(0, 5, -7), hull.PlaceOf(craft), 1e-3f, "the craft after the second tick");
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
        public void StepBodies_TwoHullsSpawnedInsideEachOther_DriftApartWithoutASpeed()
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

            Entity<PairsWorld>[] bodies = [.. pairs.SelectMany(pair => new[] { pair.A, pair.B })];
            for (int tick = 0; tick < 40; tick++) RunDriftingTick(space, bodies, tick);

            foreach ((Entity<PairsWorld> a, Entity<PairsWorld> b) in pairs) AssertParted(space, [a, b]);
        }

        [TestMethod]
        public void StepBodies_SeveralHullsSpawnedAtOnePlace_DriftApartWithoutASpeed()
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

            Entity<CrowdWorld>[] bodies = [.. crowds.SelectMany(crowd => crowd)];
            for (int tick = 0; tick < 80; tick++) RunDriftingTick(space, bodies, tick);

            foreach (List<Entity<CrowdWorld>> crowd in crowds) AssertParted(space, crowd);
        }

        /// <summary>
        /// A craft in a hull drifts out against another hull that is in its way, so it gets into that one. In which of the two it is after the tick depends on the
        /// order in which they are solved, and so on which was spawned first. It is never for a contact to part them: that would give the craft a speed that it keeps.
        /// </summary>
        [TestMethod]
        public void StepBodies_BodyThatDriftsOutOfAHullIntoAnother_GetsNoSpeed()
        {
            foreach (double[] places in new double[][] { [-1.5, 3.01], [3.01, -1.5] })
            {
                using WorldLifetime<BlockedWorld> world = Ecs.CreateWorld<BlockedWorld>();
                var space = new PhysicsSpace();
                int wall = space.Shapes.Box(new Vector3(2, 20, 20));
                // The craft is 1.5 m deep in the one hull and 1 cm away from the other.
                Entity<BlockedWorld>[] hulls = [.. places.Select(x => (Entity<BlockedWorld>)TestBodies.Ship<BlockedWorld>(wall, new Vector3D(x, 0, 0), mass: 1e6, inertia: 1e8f))];
                Entity<BlockedWorld> craft = TestBodies.Ship<BlockedWorld>(space.Shapes.Box(Vector3.One), mass: 1000, inertia: 1000);

                for (int tick = 0; tick < 5; tick++) RunDriftingTick(space, [craft, .. hulls], tick);
            }
        }

        /// <summary>
        /// Looking for the ways out of so many overlaps of such hulls would hold up the tick, so some have to wait for a later one. Until then they only keep each
        /// other from getting deeper, which gives nothing a speed worth mentioning.
        /// </summary>
        [TestMethod]
        public void StepBodies_ManyHullsOfManyPiecesAtOnePlace_DriftApartAndAreNotThrown()
        {
            using WorldLifetime<BigCrowdWorld> world = Ecs.CreateWorld<BigCrowdWorld>();
            var space = new PhysicsSpace();
            var random = new Random(12);
            Primitive[] pieces = [.. Enumerable.Range(0, 30).Select(piece => Primitive.Box(new Vector3(piece * 2 - 30, random.NextSingle() * 8 - 4, random.NextSingle() * 8 - 4),
                Quaternion.Identity, new Vector3(1 + random.NextSingle() * 3, 1 + random.NextSingle() * 3, 1 + random.NextSingle() * 3)))];
            int shape = space.Shapes.Register(new ShapeDefinition(pieces, 0, 0.4f));
            Entity<BigCrowdWorld>[] hulls = [.. Enumerable.Range(0, 12).Select(_ => Turned<BigCrowdWorld>(shape, default(Vector3D) + TestBodies.Direction(random) * 3, random))];

            float fastest = 0;
            for (int tick = 0; tick < 200; tick++)
            {
                RunTick<BigCrowdWorld>(space, 0.1);
                fastest = MathF.Max(fastest, hulls.Max(hull => hull.Linear().Length()));
            }

            Assert.IsLessThan(2f, fastest);
            for (int index = 0; index < hulls.Length; index++)
            for (int other = index + 1; other < hulls.Length; other++)
                Assert.IsLessThan(0.05f, space.Overlap(hulls[index], hulls[other]), $"hulls {index} and {other}");
        }

        /// <summary>Hulls deep in each other that also fly at each other are stopped, or they would go through each other while they drift apart.</summary>
        [TestMethod]
        public void StepBodies_HullsInsideEachOtherThatFlyAtEachOther_AreStoppedAndGainNoEnergy()
        {
            using WorldLifetime<ClosingWorld> world = Ecs.CreateWorld<ClosingWorld>();
            var space = new PhysicsSpace();
            int shape = Hull(space);
            var random = new Random(3);
            var pairs = new List<(Entity<ClosingWorld> A, Entity<ClosingWorld> B, Vector3 Way)>();
            for (int index = 0; index < 100; index++)
            {
                var at = new Vector3D(index * 500, 0, 0);
                Entity<ClosingWorld> a = Turned<ClosingWorld>(shape, at, random), b = Turned<ClosingWorld>(shape, at + TestBodies.Direction(random) * (5 + random.NextSingle() * 10), random);
                Vector3 way = new WayOut(space.Shapes.Table, space.Shapes.Table.Shapes[shape], a.Rotation(), space.Shapes.Table.Shapes[shape], b.Rotation(), b.Position() - a.Position()).Find(out _);
                if (way.Length() < 3) continue;
                way = Vector3.Normalize(way);
                a.Set(new LinearVelocityComponent { X = way.X * 10, Y = way.Y * 10, Z = way.Z * 10 });
                b.Set(new LinearVelocityComponent { X = -way.X * 10, Y = -way.Y * 10, Z = -way.Z * 10 });
                pairs.Add((a, b, way));
            }

            Assert.IsGreaterThan(50, pairs.Count, "enough pairs lie deep in each other");
            float[] energies = [.. pairs.Select(pair => EnergyOf(pair.A) + EnergyOf(pair.B))];
            for (int tick = 0; tick < 60; tick++)
            {
                RunTick<ClosingWorld>(space, 0.1);
                for (int index = 0; index < pairs.Count; index++)
                {
                    (Entity<ClosingWorld> a, Entity<ClosingWorld> b, Vector3 way) = pairs[index];
                    float energy = EnergyOf(a) + EnergyOf(b);
                    Assert.IsLessThan(energies[index] * 1.001f + 1, energy, $"pair {index}, tick {tick}: energy");
                    energies[index] = energy;
                    if (tick == 0) Assert.IsLessThan(10f, Vector3.Dot(a.Linear() - b.Linear(), way), $"pair {index}: they close more slowly than they are moved apart");
                }
            }

            foreach ((Entity<ClosingWorld> a, Entity<ClosingWorld> b, _) in pairs) Assert.IsLessThan(0.1f, space.Overlap(a, b));
        }

        /// <summary>
        /// A small body that is stuck in a big one moves and turns with it until it is out. If it slid about in it, or stayed behind where the hull turns away, it
        /// would come out anywhere, even on the other side of a deck.
        /// </summary>
        [TestMethod]
        public void StepBodies_SmallBodiesStuckInAHullThatFliesAndTurns_ComeOutWhereTheyAre()
        {
            using WorldLifetime<StuckWorld> world = Ecs.CreateWorld<StuckWorld>();
            var space = new PhysicsSpace();
            var random = new Random(8);
            int shape = space.Shapes.Box(new Vector3(3, 2, 1), friction: 0.4f);
            // The deck is 10 m thick and made of strips along X. Its ends go at 45 m/s across them because it turns, so a craft there may reach another strip in a tick.
            Primitive[] strips = [.. Enumerable.Range(-7, 15).Select(strip => Primitive.Box(new Vector3(0, strip * 8, 0), Quaternion.Identity, new Vector3(150, 4, 5)))];
            int deck = space.Shapes.Register(new ShapeDefinition(strips, 0, 0.4f));
            Entity<StuckWorld> hull = TestBodies.Ship<StuckWorld>(deck, velocity: new Vector3(40, 0, 0), mass: 1e9, inertia: 1e13f);
            hull.Set(new AngularVelocityComponent { Z = 0.3f });
            var craft = new List<Entity<StuckWorld>>();
            for (int index = 0; index < 20; index++)
            {
                // They fly along the deck or deeper into it. One that flies out may leave as fast as it does.
                Vector3 velocity = TestBodies.Direction(random) * 40;
                velocity.Z = -MathF.Abs(velocity.Z);
                Entity<StuckWorld> body = TestBodies.Ship<StuckWorld>(shape, new Vector3D(index * 14 - 133, random.NextSingle() * 80 - 40, 2.5), velocity);
                Vector3 spin = TestBodies.Direction(random) * 2;
                body.Set(new AngularVelocityComponent { X = spin.X, Y = spin.Y, Z = spin.Z });
                craft.Add(body);
            }

            Vector3[] last = [.. craft.Select(body => hull.PlaceOf(body))];
            var isOut = new bool[craft.Count];
            for (int tick = 0; tick < 15; tick++)
            {
                RunTick<StuckWorld>(space, 0.1);
                for (int index = 0; index < craft.Count; index++)
                {
                    isOut[index] |= space.Overlap(hull, craft[index]) < 0.1f;
                    if (isOut[index]) continue;
                    Vector3 place = hull.PlaceOf(craft[index]), step = place - last[index];
                    last[index] = place;
                    Assert.IsLessThan(1.3f, MathF.Sqrt(step.X * step.X + step.Y * step.Y), $"tick {tick}: how far craft {index} slid in the deck");
                    Assert.IsGreaterThan(0f, step.Z, $"tick {tick}: craft {index} goes to the nearer side");
                }
            }

            Assert.AreEqual(craft.Count, isOut.Count(value => value), "all are out");
        }

        /// <summary>Two hulls that both hold the same body cannot both have their way. However long they pull at it, that must not add up.</summary>
        [TestMethod]
        public void StepBodies_SmallBodiesStuckInTwoHullsThatCloseOnEachOther_AreNotFlungAway()
        {
            using WorldLifetime<CrushedWorld> world = Ecs.CreateWorld<CrushedWorld>();
            var space = new PhysicsSpace();
            var random = new Random(4);
            int hull = space.Shapes.Box(new Vector3(20, 40, 40), friction: 0.4f), shape = space.Shapes.Box(new Vector3(5, 3, 1), friction: 0.4f);
            var craft = new List<Entity<CrushedWorld>>();
            for (int index = 0; index < 100; index++)
            {
                var at = new Vector3D(index * 1000, 0, 0);
                float speed = 20 + random.NextSingle() * 80;
                TestBodies.Ship<CrushedWorld>(hull, at + Vector3.UnitX * -22, new Vector3(speed, random.NextSingle() * 40, 0), mass: 1e6, inertia: 1e9f).Set(new AngularVelocityComponent { Z = 0.2f });
                TestBodies.Ship<CrushedWorld>(hull, at + Vector3.UnitX * 22, new Vector3(-speed, 0, random.NextSingle() * 40), mass: 1e6, inertia: 1e9f).Set(new AngularVelocityComponent { X = 0.2f });
                for (int body = 0; body < 3; body++) craft.Add(Turned<CrushedWorld>(shape, at + new Vector3(0, body * 20 - 20, random.NextSingle() * 40 - 20), random));
            }

            for (int tick = 0; tick < 30; tick++)
            {
                RunTick<CrushedWorld>(space, 0.1);
                Assert.IsLessThan(150f, craft.Max(body => body.Linear().Length()), $"tick {tick}: the hulls fly at up to 108 m/s");
            }
        }

        /// <summary>A hull that is moved without a speed must not run its walls over what lies in it: slowly enough, they take it along.</summary>
        [TestMethod]
        public void StepBodies_HullWithBodiesInsideDriftsOutOfAnother_TakesThemAlong()
        {
            AssertTakesItsCargoAlong(-1, 0);
            AssertTakesItsCargoAlong(0, 1);
        }

        private static void AssertTakesItsCargoAlong(float x, float z)
        {
            using WorldLifetime<CargoWorld> world = Ecs.CreateWorld<CargoWorld>();
            var space = new PhysicsSpace();
            // The mast sticks 20 m out of the hull. A rock covers the outer 12 m of it, so the hull has to go 12 m, farther than there is room between its walls and the craft.
            var side = new Vector3(x, 0, z);
            Entity<CargoWorld> hull = ClosedHull<CargoWorld>(space, side);
            TestBodies.Rock<CargoWorld>(space.Shapes.Box(new Vector3(30) - Vector3.Abs(side) * 20), new Vector3D(0, 0, 0) + side * ((x != 0 ? 11 : 4) + 8 + 10));
            int shape = space.Shapes.Box(new Vector3(1, 1, 0.5f), friction: 0.4f);
            var craft = new List<Entity<CargoWorld>>();
            for (int index = 0; index < 9; index++) craft.Add(TestBodies.Ship<CargoWorld>(shape, new Vector3D(index % 3 * 8 - 8, index / 3 * 8 - 8, -2.495)));

            for (int tick = 0; tick < 40; tick++)
            {
                RunTick<CargoWorld>(space, 0.1);
                for (int index = 0; index < craft.Count; index++)
                {
                    Vector3 at = Vector3.Abs(hull.PlaceOf(craft[index]));
                    Assert.IsTrue(at.X < 9.5f && at.Y < 9.5f && at.Z < 3, $"tick {tick}: craft {index} is at {hull.PlaceOf(craft[index])}, not in the hull");
                }
            }

            Assert.AreEqual(12, (hull.Position() - default(Vector3D)).Length(), 0.05, "how far the hull went");
            AssertParted(space, [hull, .. craft]);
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

        /// <summary>
        /// Two hulls lie in each other, so a body in the room of one is also in the slabs of the other. Whatever pushes it cannot get it out of both, but it must
        /// not fling it away.
        /// </summary>
        [TestMethod]
        public void StepBodies_BodiesWedgedBetweenTwoHulls_AreNotFlungAway()
        {
            using WorldLifetime<WedgedWorld> world = Ecs.CreateWorld<WedgedWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Box(new Vector3(6, 1, 0.5f), friction: 0.4f);
            var random = new Random(6);
            var bodies = new List<Entity<WedgedWorld>>();
            for (int index = 0; index < 200; index++)
            {
                var at = new Vector3D(index * 200, 0, 0);
                LowRoom<WedgedWorld>(space).Set(new PositionComponent { X = at.X });
                Entity<WedgedWorld> other = LowRoom<WedgedWorld>(space);
                Quaternion turned = TestBodies.Turn(random);
                other.Set(new PositionComponent { X = at.X + random.NextSingle() * 6 - 3, Y = random.NextSingle() * 6 - 3, Z = 2 + random.NextSingle() * 3 });
                other.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
                bodies.Add(Turned<WedgedWorld>(shape, at + new Vector3(random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5, random.NextSingle() * 2 - 1), random));
            }

            float fastest = 0;
            for (int tick = 0; tick < 50; tick++)
            {
                RunTick<WedgedWorld>(space, 0.1);
                fastest = MathF.Max(fastest, bodies.Max(body => body.Linear().Length()));
            }

            Assert.IsLessThan(15f, fastest);
        }

        /// <summary>A body that is turned out of an overlap instead of moved gets a speed from it, but no greater one the deeper it is.</summary>
        [TestMethod]
        public void StepBodies_LongBodyFarInTheFloorAndTheCeiling_IsTurnedNoFasterThanOthersDrift()
        {
            using WorldLifetime<DeepRoomWorld> world = Ecs.CreateWorld<DeepRoomWorld>();
            var space = new PhysicsSpace();
            Vector3 slab = new(60, 60, 20);
            int room = space.Shapes.Register(new ShapeDefinition(new[]
            {
                Primitive.Box(new Vector3(0, 0, -32), Quaternion.Identity, slab), Primitive.Box(new Vector3(0, 0, 32), Quaternion.Identity, slab),
            }, 0, 0));
            Entity<DeepRoomWorld> hull = TestBodies.Ship<DeepRoomWorld>(room, mass: 1e6, inertia: 1e9f);
            Entity<DeepRoomWorld> craft = TestBodies.Ship<DeepRoomWorld>(space.Shapes.Box(new Vector3(20, 2, 2)), inertia: 135);
            Quaternion upright = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 75 * MathF.PI / 180);
            craft.Set(new RotationComponent { X = upright.X, Y = upright.Y, Z = upright.Z, W = upright.W });
            Assert.IsGreaterThan(7f, space.Overlap(hull, craft));

            for (int tick = 0; tick < 50; tick++)
            {
                RunTick<DeepRoomWorld>(space, 0.1);
                Assert.IsLessThan(12f, MathF.Abs(hull.PlaceOf(craft).Z), $"tick {tick}: it stays in the room");
                Assert.IsLessThan(0.55f, craft.Angular().Length(), $"tick {tick}: its ends are 20 m from its middle, so they go at about 10 m/s");
            }

            Assert.IsLessThan(0.1f, space.Overlap(hull, craft));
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
            for (int tick = 0; tick < 35; tick++) RunDriftingTick(space, [hull, craft], tick);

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

        /// <summary>A closed hull, 20 m wide and 6 m high inside with walls 1 m thick, and a mast that sticks 20 m out of it to one side.</summary>
        private static Entity<TWorld> ClosedHull<TWorld>(PhysicsSpace space, Vector3 side) where TWorld : struct, IWorld
        {
            var pieces = new List<Primitive> { Primitive.Box(side * ((side.X != 0 ? 11 : 4) + 10), Quaternion.Identity, new Vector3(2) + Vector3.Abs(side) * 8) };
            for (int end = -1; end <= 1; end += 2)
            {
                pieces.Add(Primitive.Box(new Vector3(10.5f * end, 0, 0), Quaternion.Identity, new Vector3(0.5f, 11, 4)));
                pieces.Add(Primitive.Box(new Vector3(0, 10.5f * end, 0), Quaternion.Identity, new Vector3(11, 0.5f, 4)));
                pieces.Add(Primitive.Box(new Vector3(0, 0, 3.5f * end), Quaternion.Identity, new Vector3(11, 11, 0.5f)));
            }

            return TestBodies.Ship<TWorld>(space.Shapes.Register(new ShapeDefinition(pieces.ToArray(), 0, 0.4f)), mass: 1e6, inertia: 1e8f);
        }

        /// <summary>Runs a tick and asserts that it moved none of the bodies, which lay still, by more than an overlap may, and gave none of them a speed.</summary>
        private static void RunDriftingTick<TWorld>(PhysicsSpace space, Entity<TWorld>[] bodies, int tick) where TWorld : struct, IWorld
        {
            Vector3D[] before = [.. bodies.Select(body => body.Position())];
            RunTick<TWorld>(space, 0.1);
            for (int index = 0; index < bodies.Length; index++)
            {
                Assert.IsLessThan(Drift, (bodies[index].Position() - before[index]).Length(), $"tick {tick}: how far {bodies[index]} went");
                Assert.IsLessThan(Still, bodies[index].Linear().Length(), $"tick {tick}: the speed of {bodies[index]}");
                Assert.IsLessThan(Still, bodies[index].Angular().Length(), $"tick {tick}: the spin of {bodies[index]}");
            }
        }

        /// <summary>The energy of one of the hulls that are 1,000 kg.</summary>
        private static float EnergyOf<TWorld>(Entity<TWorld> hull) where TWorld : struct, IWorld => 500 * hull.Linear().LengthSquared() + 5e4f * hull.Angular().LengthSquared();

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

        private readonly struct BlockedWorld : IWorld;

        private readonly struct BigCrowdWorld : IWorld;

        private readonly struct ClosingWorld : IWorld;

        private readonly struct CargoWorld : IWorld;

        private readonly struct StuckWorld : IWorld;

        private readonly struct CrushedWorld : IWorld;

        private readonly struct WedgedWorld : IWorld;

        private readonly struct DeepRoomWorld : IWorld;

        private readonly struct WedgeWorld : IWorld;

        private readonly struct HeldWorld : IWorld;

        private readonly struct RoomWorld : IWorld;

        private readonly struct TightWorld : IWorld;

        private readonly struct PressedWorld : IWorld;
    }
}
