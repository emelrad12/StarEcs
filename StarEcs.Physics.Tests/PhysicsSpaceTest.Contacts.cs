using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Contacts between bodies (physics spec C7, C10, criteria 6 and 7; drafting decisions 2 and 4).</summary>
public partial class PhysicsSpaceTest
{
    private static readonly string[] Kinds = ["sphere", "capsule", "box"];

    /// <summary>A 10 m target of each kind, about its origin.</summary>
    private static int Target(PhysicsSpace space, string kind, float restitution = 0) => kind switch
    {
        "sphere" => space.Shapes.Sphere(5, restitution),
        "capsule" => space.Shapes.Capsule(Vector3.UnitZ, 3, 2, restitution),
        _ => space.Shapes.Box(new Vector3(5), restitution),
    };

    /// <summary>A 1 m mover of each kind, about its origin.</summary>
    private static int Mover(PhysicsSpace space, string kind, float restitution = 0) => kind switch
    {
        "sphere" => space.Shapes.Sphere(0.5f, restitution),
        "capsule" => space.Shapes.Capsule(Vector3.UnitZ, 0.25f, 0.25f, restitution),
        _ => space.Shapes.Box(new Vector3(0.5f), restitution),
    };

    /// <summary>Runs one whole tick and returns the contacts between bodies, which <see cref="PhysicsSpace.Contacts"/> holds only until the next call.</summary>
    private static List<Contact> RunTick<TWorld>(PhysicsSpace space, double seconds) where TWorld : struct, IWorld
    {
        space.StepBodies<TWorld>(seconds);
        List<Contact> contacts = space.Contacts.All();
        space.StepInterceptors<TWorld>();
        space.StepParticles<TWorld>();
        return contacts;
    }

    [TestClass]
    public class Tunnelling
    {
        private static readonly double[] Ticks = [0.02, 0.05, 0.1, 0.15, 0.2];

        [TestMethod]
        public void StepBodies_TwoKilometresPerSecondAtATenMetreBody_ReportsTheContactAtEveryTickLength()
        {
            foreach (double seconds in Ticks)
            foreach (string targetKind in Kinds)
            foreach (string moverKind in Kinds)
            foreach (float offset in new[] { 0f, 1.5f })
            {
                string what = $"{moverKind} at {targetKind}, {seconds} s, {offset} m off centre";
                using WorldLifetime<TunnelWorld> world = Ecs.CreateWorld<TunnelWorld>();
                var space = new PhysicsSpace();
                Entity<TunnelWorld> target = TestBodies.Ship<TunnelWorld>(Target(space, targetKind), mass: 1e6, inertia: 1e7f);
                Entity<TunnelWorld> mover = TestBodies.Ship<TunnelWorld>(Mover(space, moverKind), new Vector3D(-6 - 1000 * seconds, offset, 0), new Vector3(2000, 0, 0));

                space.StepBodies<TunnelWorld>(seconds);

                List<Contact> contacts = space.Contacts.All();
                Assert.HasCount(1, contacts, what);
                Assert.IsTrue(contacts[0].Time is >= 0 and <= 1, what);
                // Decision 3: after the hit the mover goes on with its new velocity, untested until the next tick. A corner hit off centre turns part of the
                // impulse into spin, so the centre may still close and end inside; the next tick then finds the overlap at time 0 and pushes it out.
                float gap = space.Gap(target, mover);
                space.StepInterceptors<TunnelWorld>();
                space.StepParticles<TunnelWorld>();
                if (gap >= -0.05f) continue;

                space.StepBodies<TunnelWorld>(seconds);
                Contact overlap = space.Contacts.All().Single();
                Assert.AreEqual(0f, overlap.Time, what);
                Assert.AreEqual(-gap, overlap.Depth, 0.05f, $"{what}: the next tick reports the overlap");
                Assert.IsGreaterThanOrEqualTo(-0.05f, space.Gap(target, mover), $"{what}: the next tick separates the pair");
            }
        }

        [TestMethod]
        public void StepBodies_CompoundBodyHitOnItsFarPrimitive_ReportsTheContactThere()
        {
            foreach (double seconds in Ticks)
            {
                using WorldLifetime<CompoundWorld> world = Ecs.CreateWorld<CompoundWorld>();
                var space = new PhysicsSpace();
                int dumbbell = space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1), Primitive.Sphere(new Vector3(40, 0, 0), 5) }, 0, 0));
                TestBodies.Rock<CompoundWorld>(dumbbell);
                TestBodies.Ship<CompoundWorld>(space.Shapes.Sphere(0.5f), new Vector3D(40, -6 - 1000 * seconds, 0), new Vector3(0, 2000, 0));

                space.StepBodies<CompoundWorld>(seconds);

                List<Contact> contacts = space.Contacts.All();
                Assert.HasCount(1, contacts, $"{seconds} s");
                var point = new Vector3((float)contacts[0].PointX, (float)contacts[0].PointY, (float)contacts[0].PointZ);
                Assert.AreEqual(5f, Vector3.Distance(new Vector3(40, 0, 0), point), 0.02f, $"{seconds} s: the contact point is on the far sphere");
            }
        }

        private readonly struct TunnelWorld : IWorld;

        private readonly struct CompoundWorld : IWorld;
    }

    [TestClass]
    public class Filtering
    {
        [TestMethod]
        public void StepBodies_FiltersOfThePair_DecideWhetherTheyCollide()
        {
            (uint LayersA, uint MaskA, uint GroupA, uint LayersB, uint MaskB, uint GroupB, bool Collide, string What)[] cases =
            [
                (1, 2, 0, 2, 1, 0, true, "each mask meets the other's layers, no groups"),
                (1, 2, 0, 2, 0, 0, false, "B's mask misses A"),
                (1, 0, 0, 2, 1, 0, false, "A's mask misses B"),
                (1, 2, 0, 4, 1, 0, false, "A's mask misses B's layers"),
                (1, 2, 5, 2, 1, 5, false, "the same nonzero group"),
                (1, 2, 5, 2, 1, 6, true, "different groups"),
                (1, 2, 5, 2, 1, 0, true, "one in a group, the other in none"),
            ];

            foreach ((uint layersA, uint maskA, uint groupA, uint layersB, uint maskB, uint groupB, bool collide, string what) in cases)
            {
                foreach (bool immovable in new[] { false, true })
                {
                    using WorldLifetime<FilterWorld> world = Ecs.CreateWorld<FilterWorld>();
                    var space = new PhysicsSpace();
                    int shape = space.Shapes.Sphere(1);
                    TestBodies.Ship<FilterWorld>(shape, new Vector3D(-5, 0, 0), new Vector3(100, 0, 0), layers: layersA, mask: maskA, group: groupA);
                    if (immovable) TestBodies.Rock<FilterWorld>(shape, new Vector3D(5, 0, 0), layersB, maskB, groupB);
                    else TestBodies.Ship<FilterWorld>(shape, new Vector3D(5, 0, 0), layers: layersB, mask: maskB, group: groupB);

                    space.StepBodies<FilterWorld>(0.1);

                    Assert.AreEqual(collide ? 1 : 0, space.Contacts.Count, $"{what}, against an {(immovable ? "immovable" : "rigid")} body");
                }
            }
        }

        [TestMethod]
        public void StepBodies_TwoImmovableBodiesOverlapping_AreNeverTested()
        {
            using WorldLifetime<RocksWorld> world = Ecs.CreateWorld<RocksWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            TestBodies.Rock<RocksWorld>(shape);
            TestBodies.Rock<RocksWorld>(shape, new Vector3D(0.5, 0, 0));

            space.StepBodies<RocksWorld>(0.1);

            Assert.AreEqual(0, space.Contacts.Count);
        }

        private readonly struct FilterWorld : IWorld;

        private readonly struct RocksWorld : IWorld;
    }

    [TestClass]
    public class ContactFields
    {
        [TestMethod]
        public void StepBodies_ObliqueHit_ReportsPointNormalTimeClosingSpeedAndImpulse()
        {
            using WorldLifetime<FieldWorld> world = Ecs.CreateWorld<FieldWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1, restitution: 0.5f);
            Vector3 velocityA = new(100, 0, 0), velocityB = new(-50, 0, 0);
            Entity<FieldWorld> a = TestBodies.Ship<FieldWorld>(shape, new Vector3D(-5, 0.6, 0), velocityA, mass: 2);
            Entity<FieldWorld> b = TestBodies.Ship<FieldWorld>(shape, new Vector3D(5, 0, 0), velocityB, mass: 3);

            space.StepBodies<FieldWorld>(0.1);

            Contact contact = space.Contacts.All().Single();
            Assert.AreEqual((Entity)a, contact.A);
            Assert.AreEqual((Entity)b, contact.B);
            float expectedTime = (10 - MathF.Sqrt(4 - 0.36f)) / 15;
            Assert.AreEqual(expectedTime, contact.Time, 0.01f / 15 + 1e-5f, "time");
            Assert.AreEqual(0f, contact.Depth);

            Vector3D centreA = new Vector3D(-5, 0.6, 0) + velocityA * (0.1f * contact.Time), centreB = new Vector3D(5, 0, 0) + velocityB * (0.1f * contact.Time);
            var point = new Vector3D(contact.PointX, contact.PointY, contact.PointZ);
            Assert.AreEqual(1f, (point - centreA).Length(), 0.01f, "point on A's surface");
            Assert.AreEqual(1f, (point - centreB).Length(), 0.01f, "point on B's surface");
            var normal = new Vector3(contact.NormalX, contact.NormalY, contact.NormalZ);
            Assert.AreEqual(1f, normal.Length(), 1e-5f, "unit normal");
            TestPrimitives.AreNear(Vector3.Normalize(centreB - centreA), normal, 2e-3f, "normal from A toward B");

            Assert.AreEqual(-Vector3.Dot(velocityB - velocityA, normal), contact.ClosingSpeed, 1e-3f, "closing speed");
            float impulseOnA = 2 * Vector3.Dot(velocityA - a.Linear(), normal);
            Assert.AreEqual(impulseOnA, contact.NormalImpulse, 1e-2f, "normal impulse from A's change of velocity");
            Assert.AreEqual(contact.NormalImpulse, 3 * Vector3.Dot(b.Linear() - velocityB, normal), 1e-2f, "normal impulse from B's change of velocity");
        }

        [TestMethod]
        public void StepBodies_SeveralContacts_ListsThemInTimeOrder()
        {
            using WorldLifetime<OrderWorld> world = Ecs.CreateWorld<OrderWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            TestBodies.Rock<OrderWorld>(space.Shapes.Sphere(2));
            TestBodies.Ship<OrderWorld>(shape, new Vector3D(-9, 0, 0), new Vector3(60, 0, 0));
            TestBodies.Ship<OrderWorld>(shape, new Vector3D(0, 5, 0), new Vector3(0, -60, 0));
            TestBodies.Ship<OrderWorld>(shape, new Vector3D(0, 0, 8), new Vector3(0, 0, -60));
            TestBodies.Ship<OrderWorld>(shape, new Vector3D(100, 0, 0), new Vector3(-30, 0, 0));
            TestBodies.Ship<OrderWorld>(shape, new Vector3D(106, 0, 0), new Vector3(-90, 0, 0));

            space.StepBodies<OrderWorld>(0.1);

            float[] times = [.. space.Contacts.All().Select(contact => contact.Time)];
            Assert.HasCount(4, times);
            CollectionAssert.AreEqual(times.Order().ToArray(), times);
        }

        private readonly struct FieldWorld : IWorld;

        private readonly struct OrderWorld : IWorld;
    }

    [TestClass]
    public class TimeOrder
    {
        [TestMethod]
        public void StepBodies_EarlyHitTurnsTheBodyBack_LeavesTheBodyItWouldHaveMetLaterUntouched()
        {
            using WorldLifetime<StaleWorld> world = Ecs.CreateWorld<StaleWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(0.5f, restitution: 1);
            Entity<StaleWorld> a = TestBodies.Ship<StaleWorld>(shape, new Vector3D(0, 0, 0), new Vector3(100, 0, 0));
            Entity<StaleWorld> b = TestBodies.Ship<StaleWorld>(shape, new Vector3D(3, 0, 0), mass: 1e9);
            Entity<StaleWorld> c = TestBodies.Ship<StaleWorld>(shape, new Vector3D(8, 0, 0));

            space.StepBodies<StaleWorld>(0.1);

            Contact contact = space.Contacts.All().Single();
            Assert.AreEqual((Entity)a, contact.A);
            Assert.AreEqual((Entity)b, contact.B);
            Assert.AreEqual(new Vector3D(8, 0, 0), c.Position());
            Assert.AreEqual(Vector3.Zero, c.Linear());
            Assert.AreEqual(-100f, a.Linear().X, 1e-3f);
            Assert.AreEqual(10 * contact.Time - 10 * (1 - contact.Time), a.Position().X, 1e-3, "A turned back at the hit and went on");
        }

        [TestMethod]
        public void StepBodies_ImmovableBodyHitAtTwoTimes_ReportsBothContacts()
        {
            using WorldLifetime<TwiceWorld> world = Ecs.CreateWorld<TwiceWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(1);
            Entity<TwiceWorld> rock = TestBodies.Rock<TwiceWorld>(space.Shapes.Sphere(2));
            Entity<TwiceWorld> early = TestBodies.Ship<TwiceWorld>(shape, new Vector3D(-6, 0, 0), new Vector3(100, 0, 0));
            Entity<TwiceWorld> late = TestBodies.Ship<TwiceWorld>(shape, new Vector3D(0, 9, 0), new Vector3(0, -100, 0));

            space.StepBodies<TwiceWorld>(0.1);

            List<Contact> contacts = space.Contacts.All();
            Assert.HasCount(2, contacts);
            Assert.AreEqual((Entity)early, contacts[0].A);
            Assert.AreEqual((Entity)late, contacts[1].A);
            Assert.AreEqual((Entity)rock, contacts[0].B);
            Assert.AreEqual(0.3f, contacts[0].Time, 2e-3f);
            Assert.AreEqual(0.6f, contacts[1].Time, 2e-3f);
        }

        [TestMethod]
        public void StepBodies_BodyHitBeforeItsOwnLaterContact_DropsTheLaterOne()
        {
            // B would meet C at 0.5 along its old path, but A hits B at 0.2 first and sends it off to the side, well clear of C.
            using WorldLifetime<ChainWorld> world = Ecs.CreateWorld<ChainWorld>();
            var space = new PhysicsSpace();
            int shape = space.Shapes.Sphere(0.5f, restitution: 1);
            Entity<ChainWorld> a = TestBodies.Ship<ChainWorld>(shape, new Vector3D(-3, 2, 0), new Vector3(100, 0, 0), mass: 1e6);
            Entity<ChainWorld> b = TestBodies.Ship<ChainWorld>(shape, new Vector3D(0, 0, 0), new Vector3(0, 100, 0));
            Entity<ChainWorld> c = TestBodies.Ship<ChainWorld>(shape, new Vector3D(0, 6, 0));

            space.StepBodies<ChainWorld>(0.1);

            Contact contact = space.Contacts.All().Single();
            Assert.AreEqual((Entity)a, contact.A);
            Assert.AreEqual((Entity)b, contact.B);
            Assert.AreEqual(Vector3.Zero, c.Linear());
            Assert.AreEqual(new Vector3D(0, 6, 0), c.Position());
        }

        private readonly struct StaleWorld : IWorld;

        private readonly struct TwiceWorld : IWorld;

        private readonly struct ChainWorld : IWorld;
    }
}
