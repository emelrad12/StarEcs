using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>The two particle phases (physics spec C9, D16, D17, criteria 11 and 12): interceptors against standing targets, filters, entities destroyed between calls, and the contact list.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class InterceptorPhase
    {
        [TestMethod]
        public void StepInterceptors_TargetMovingAway_IsHitWhereItStoodWhenThePhaseBegan()
        {
            using WorldLifetime<StandingWorld> world = Ecs.CreateWorld<StandingWorld>();
            var space = new PhysicsSpace();
            Entity<StandingWorld> target = TestBodies.Bullet<StandingWorld>(velocity: new Vector3(0, 1000, 0), radius: 0.5f);
            TestBodies.Bullet<StandingWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), interceptor: true);

            Contact contact = RunPhases<StandingWorld>(space, 0.1).Interceptors.Single();

            Assert.AreEqual((Entity)target, contact.B);
            Assert.AreEqual(9.5f / 20, contact.Time, 1e-3f);
            TestPrimitives.AreNear(new Vector3(-0.5f, 0, 0), PointOf(contact, default), 0.02f, "the point where the target stood");
        }

        [TestMethod]
        public void StepParticles_TargetDestroyedAfterTheInterceptorPhase_DoesNotMoveOrReport()
        {
            foreach (bool destroy in new[] { false, true })
            {
                using WorldLifetime<DestroyedTargetWorld> world = Ecs.CreateWorld<DestroyedTargetWorld>();
                var space = new PhysicsSpace();
                TestBodies.Rock<DestroyedTargetWorld>(space.Shapes.Box(Vector3.One));
                Entity<DestroyedTargetWorld> target = TestBodies.Bullet<DestroyedTargetWorld>(new Vector3D(-5, 0, 0), new Vector3(100, 0, 0), radius: 0.5f, mass: 1e6);
                TestBodies.Bullet<DestroyedTargetWorld>(new Vector3D(-5, 10, 0), new Vector3(0, -200, 0), interceptor: true);

                space.StepBodies<DestroyedTargetWorld>(0.1);
                space.StepInterceptors<DestroyedTargetWorld>();
                Assert.AreEqual(1, space.Contacts.Count, "the interceptor hit the target");
                if (destroy) Ecs.Destroy(target);
                space.StepParticles<DestroyedTargetWorld>();

                Assert.AreEqual(destroy ? 0 : 1, space.Contacts.Count, destroy ? "the destroyed target is gone" : "the target would have hit the rock");
            }
        }

        [TestMethod]
        public void StepParticles_TargetHitAndNotDestroyed_MovesOnWithTheVelocityTheHitGaveIt()
        {
            using WorldLifetime<ShovedWorld> world = Ecs.CreateWorld<ShovedWorld>();
            var space = new PhysicsSpace();
            Entity<ShovedWorld> target = TestBodies.Bullet<ShovedWorld>(radius: 0.5f);
            Entity<ShovedWorld> interceptor = TestBodies.Bullet<ShovedWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), interceptor: true, restitution: 1);

            TickContacts contacts = RunPhases<ShovedWorld>(space, 0.1);

            Assert.HasCount(1, contacts.Interceptors);
            Assert.IsEmpty(contacts.Particles);
            Assert.AreEqual(200f, target.Linear().X, 1e-2f, "equal masses with restitution 1 trade velocities");
            Assert.AreEqual(0f, interceptor.Linear().X, 1e-2f);
            Assert.AreEqual(20, target.Position().X, 1e-3, "it moved on in the particle phase");
        }

        [TestMethod]
        public void StepInterceptors_TwoInterceptorsHittingOneTarget_BothReportAndBothImpulsesLand()
        {
            using WorldLifetime<CrossfireWorld> world = Ecs.CreateWorld<CrossfireWorld>();
            var space = new PhysicsSpace();
            Entity<CrossfireWorld> target = TestBodies.Bullet<CrossfireWorld>(radius: 0.5f, mass: 2);
            TestBodies.Bullet<CrossfireWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), interceptor: true);
            TestBodies.Bullet<CrossfireWorld>(new Vector3D(0, 10, 0), new Vector3(0, -300, 0), interceptor: true);

            List<Contact> contacts = RunPhases<CrossfireWorld>(space, 0.1).Interceptors;

            Assert.HasCount(2, contacts);
            Assert.IsTrue(contacts.All(contact => contact.B == (Entity)target));
            Vector3 impulses = contacts.Aggregate(Vector3.Zero, (sum, contact) => sum + NormalOf(contact) * contact.NormalImpulse);
            TestPrimitives.AreNear(impulses / 2, target.Linear(), 1e-3f, "the target's velocity is the sum of the impulses over its mass");
        }

        [TestMethod]
        public void StepInterceptors_InterceptorsCrossingEachOther_NeverHit()
        {
            using WorldLifetime<PassingWorld> world = Ecs.CreateWorld<PassingWorld>();
            var space = new PhysicsSpace();
            Entity<PassingWorld> first = TestBodies.Bullet<PassingWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), radius: 0.5f, interceptor: true);
            Entity<PassingWorld> second = TestBodies.Bullet<PassingWorld>(new Vector3D(10, 0, 0), new Vector3(-200, 0, 0), radius: 0.5f, interceptor: true);

            TickContacts contacts = RunPhases<PassingWorld>(space, 0.1);

            Assert.IsEmpty(contacts.Interceptors);
            Assert.AreEqual(10, first.Position().X, 1e-4);
            Assert.AreEqual(-10, second.Position().X, 1e-4);
        }

        [TestMethod]
        public void StepParticles_OrdinaryParticlesCrossingEachOther_NeverHit()
        {
            using WorldLifetime<OrdinaryWorld> world = Ecs.CreateWorld<OrdinaryWorld>();
            var space = new PhysicsSpace();
            Entity<OrdinaryWorld> first = TestBodies.Bullet<OrdinaryWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), radius: 0.5f);
            Entity<OrdinaryWorld> second = TestBodies.Bullet<OrdinaryWorld>(new Vector3D(10, 0, 0), new Vector3(-200, 0, 0), radius: 0.5f);

            TickContacts contacts = RunPhases<OrdinaryWorld>(space, 0.1);

            Assert.IsEmpty(contacts.Particles);
            Assert.AreEqual(10, first.Position().X, 1e-4);
            Assert.AreEqual(-10, second.Position().X, 1e-4);
        }

        [TestMethod]
        public void StepInterceptors_InterceptorThatCouldReachTwoTargets_ReportsOnlyTheFirst()
        {
            using WorldLifetime<TwoTargetsWorld> world = Ecs.CreateWorld<TwoTargetsWorld>();
            var space = new PhysicsSpace();
            Entity<TwoTargetsWorld> near = TestBodies.Bullet<TwoTargetsWorld>(radius: 0.5f);
            TestBodies.Bullet<TwoTargetsWorld>(new Vector3D(5, 0, 0), radius: 0.5f);
            TestBodies.Bullet<TwoTargetsWorld>(new Vector3D(-10, 0, 0), new Vector3(300, 0, 0), interceptor: true);

            Contact contact = RunPhases<TwoTargetsWorld>(space, 0.1).Interceptors.Single();

            Assert.AreEqual((Entity)near, contact.B);
        }

        [TestMethod]
        public void StepInterceptors_OverlappingABodyAndATargetAtTheStart_TakesTheDeeperAndTheBodyOnATie()
        {
            foreach ((float targetRadius, float targetAt, bool targetWins) in new[] { (0.5f, 0.7f, true), (1f, 1.4f, false) })
            {
                string what = targetWins ? "the target is deeper" : "equal depths";
                using WorldLifetime<DeeperWorld> world = Ecs.CreateWorld<DeeperWorld>();
                var space = new PhysicsSpace();
                Entity<DeeperWorld> rock = TestBodies.Rock<DeeperWorld>(space.Shapes.Sphere(1), new Vector3D(-1.4, 0, 0));
                Entity<DeeperWorld> target = TestBodies.Bullet<DeeperWorld>(new Vector3D(targetAt, 0, 0), radius: targetRadius);
                TestBodies.Bullet<DeeperWorld>(radius: 0.5f, interceptor: true);

                Contact contact = RunPhases<DeeperWorld>(space, 0.1).Interceptors.Single();

                Assert.AreEqual(targetWins ? (Entity)target : (Entity)rock, contact.B, what);
                Assert.AreEqual(targetWins ? 0.3f : 0.1f, contact.Depth, 1e-5f, what);
            }
        }

        private readonly struct StandingWorld : IWorld;

        private readonly struct DestroyedTargetWorld : IWorld;

        private readonly struct ShovedWorld : IWorld;

        private readonly struct CrossfireWorld : IWorld;

        private readonly struct PassingWorld : IWorld;

        private readonly struct OrdinaryWorld : IWorld;

        private readonly struct TwoTargetsWorld : IWorld;

        private readonly struct DeeperWorld : IWorld;
    }

    [TestClass]
    public class ParticleFiltering
    {
        private static readonly (uint LayersA, uint MaskA, uint GroupA, uint LayersB, uint MaskB, uint GroupB, bool Collide, string What)[] Cases =
        [
            (1, 2, 0, 2, 1, 0, true, "each mask meets the other's layers, no groups"),
            (1, 2, 0, 2, 0, 0, false, "B's mask misses A"),
            (1, 0, 0, 2, 1, 0, false, "A's mask misses B"),
            (1, 2, 0, 4, 1, 0, false, "A's mask misses B's layers"),
            (1, 2, 5, 2, 1, 5, false, "the same nonzero group"),
            (1, 2, 5, 2, 1, 6, true, "different groups"),
            (1, 2, 5, 2, 1, 0, true, "one in a group, the other in none"),
        ];

        [TestMethod]
        public void StepParticles_FiltersOfParticleAndBody_DecideWhetherTheyCollide()
        {
            foreach ((uint layersA, uint maskA, uint groupA, uint layersB, uint maskB, uint groupB, bool collide, string what) in Cases)
            foreach (bool immovable in new[] { false, true })
            {
                using WorldLifetime<BodyFilterWorld> world = Ecs.CreateWorld<BodyFilterWorld>();
                var space = new PhysicsSpace();
                int shape = space.Shapes.Sphere(1);
                if (immovable) TestBodies.Rock<BodyFilterWorld>(shape, default, layersB, maskB, groupB);
                else TestBodies.Ship<BodyFilterWorld>(shape, layers: layersB, mask: maskB, group: groupB);
                TestBodies.Bullet<BodyFilterWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), layers: layersA, mask: maskA, group: groupA);

                Assert.HasCount(collide ? 1 : 0, RunPhases<BodyFilterWorld>(space, 0.1).Particles, $"{what}, against an {(immovable ? "immovable" : "rigid")} body");
            }
        }

        [TestMethod]
        public void StepInterceptors_FiltersOfInterceptorAndTarget_DecideWhetherTheyCollide()
        {
            foreach ((uint layersA, uint maskA, uint groupA, uint layersB, uint maskB, uint groupB, bool collide, string what) in Cases)
            {
                using WorldLifetime<TargetFilterWorld> world = Ecs.CreateWorld<TargetFilterWorld>();
                var space = new PhysicsSpace();
                TestBodies.Bullet<TargetFilterWorld>(radius: 0.5f, layers: layersB, mask: maskB, group: groupB);
                TestBodies.Bullet<TargetFilterWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), layers: layersA, mask: maskA, group: groupA, interceptor: true);

                Assert.HasCount(collide ? 1 : 0, RunPhases<TargetFilterWorld>(space, 0.1).Interceptors, what);
            }
        }

        [TestMethod]
        public void StepInterceptors_TargetOnTheLayerOfOnlyOneOfTwoInterceptorsMasks_IsHitOnlyByThatOne()
        {
            using WorldLifetime<PrefilterWorld> world = Ecs.CreateWorld<PrefilterWorld>();
            var space = new PhysicsSpace();
            TestBodies.Bullet<PrefilterWorld>(radius: 0.5f, layers: 2);
            TestBodies.Bullet<PrefilterWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), mask: 1, interceptor: true);
            Entity<PrefilterWorld> reaching = TestBodies.Bullet<PrefilterWorld>(new Vector3D(0, 10, 0), new Vector3(0, -200, 0), mask: 2, interceptor: true);

            Contact contact = RunPhases<PrefilterWorld>(space, 0.1).Interceptors.Single();

            Assert.AreEqual((Entity)reaching, contact.A);
        }

        private readonly struct BodyFilterWorld : IWorld;

        private readonly struct TargetFilterWorld : IWorld;

        private readonly struct PrefilterWorld : IWorld;
    }

    [TestClass]
    public class DestroyedBetweenCalls
    {
        [TestMethod]
        public void StepParticles_BodyDestroyedAfterStepBodies_IsPassedThroughInBothPhases()
        {
            using WorldLifetime<GoneBodyWorld> world = Ecs.CreateWorld<GoneBodyWorld>();
            var space = new PhysicsSpace();
            Entity<GoneBodyWorld> rock = TestBodies.Rock<GoneBodyWorld>(space.Shapes.Sphere(1));
            Entity<GoneBodyWorld> interceptor = TestBodies.Bullet<GoneBodyWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), interceptor: true);
            Entity<GoneBodyWorld> bullet = TestBodies.Bullet<GoneBodyWorld>(new Vector3D(0, -10, 0), new Vector3(0, 200, 0));

            space.StepBodies<GoneBodyWorld>(0.1);
            Ecs.Destroy(rock);
            space.StepInterceptors<GoneBodyWorld>();
            Assert.AreEqual(0, space.Contacts.Count);
            space.StepParticles<GoneBodyWorld>();
            Assert.AreEqual(0, space.Contacts.Count);

            Assert.AreEqual(10, interceptor.Position().X, 1e-4);
            Assert.AreEqual(10, bullet.Position().Y, 1e-4);
        }

        [TestMethod]
        public void StepParticles_BodyOverlappingAtStart_IsSeenAtItsPushedPosition()
        {
            using WorldLifetime<PushedBodyWorld> world = Ecs.CreateWorld<PushedBodyWorld>();
            var space = new PhysicsSpace();
            int ball = space.Shapes.Sphere(1);
            // Rock pushes Ship from x = 1.4 to x = 2.0 at t = 0. Bullet passes x = 0.8 (only sees Ship) and must miss its pushed position.
            TestBodies.Rock<PushedBodyWorld>(ball, new Vector3D(0, 0, 0), layers: 2, mask: 1);
            Entity<PushedBodyWorld> pushed = TestBodies.Ship<PushedBodyWorld>(ball, new Vector3D(1.4, 0, 0), layers: 1, mask: 6);
            TestBodies.Bullet<PushedBodyWorld>(new Vector3D(0.8, -0.2, 0), new Vector3(0, 200, 0), layers: 4, mask: 1);

            TickContacts contacts = RunPhases<PushedBodyWorld>(space, 0.1);

            Assert.AreEqual(2.0, pushed.Position().X, 1e-3);
            Assert.IsEmpty(contacts.Particles);
        }

        [TestMethod]
        public void StepInterceptors_TargetDestroyedAfterStepBodies_IsNotHit()
        {
            using WorldLifetime<GoneTargetWorld> world = Ecs.CreateWorld<GoneTargetWorld>();
            var space = new PhysicsSpace();
            Entity<GoneTargetWorld> target = TestBodies.Bullet<GoneTargetWorld>(radius: 0.5f);
            Entity<GoneTargetWorld> interceptor = TestBodies.Bullet<GoneTargetWorld>(new Vector3D(-10, 0, 0), new Vector3(200, 0, 0), interceptor: true);

            space.StepBodies<GoneTargetWorld>(0.1);
            Ecs.Destroy(target);
            space.StepInterceptors<GoneTargetWorld>();

            Assert.AreEqual(0, space.Contacts.Count);
            Assert.AreEqual(10, interceptor.Position().X, 1e-4);
            space.StepParticles<GoneTargetWorld>();
        }

        private readonly struct GoneBodyWorld : IWorld;

        private readonly struct GoneTargetWorld : IWorld;

        private readonly struct PushedBodyWorld : IWorld;
    }

    [TestClass]
    public class ParticleContactList
    {
        [TestMethod]
        public void StepParticles_ParticleHittingARigidBody_ReportsPointNormalTimeClosingSpeedAndImpulse()
        {
            using WorldLifetime<ParticleFieldWorld> world = Ecs.CreateWorld<ParticleFieldWorld>();
            var space = new PhysicsSpace();
            Entity<ParticleFieldWorld> ball = TestBodies.Ship<ParticleFieldWorld>(space.Shapes.Sphere(1), mass: 5);
            var start = new Vector3D(-10, 0.5, 0);
            var velocity = new Vector3(300, 0, 0);
            Entity<ParticleFieldWorld> bullet = TestBodies.Bullet<ParticleFieldWorld>(start, velocity, radius: 0.25f, mass: 2);

            Contact contact = RunPhases<ParticleFieldWorld>(space, 0.1).Particles.Single();

            Assert.AreEqual((Entity)bullet, contact.A, "the particle is A");
            Assert.AreEqual((Entity)ball, contact.B);
            float expectedTime = (10 - MathF.Sqrt(1.25f * 1.25f - 0.25f)) / 30;
            Assert.AreEqual(expectedTime, contact.Time, 0.01f / 30 + 1e-5f);
            Assert.AreEqual(0f, contact.Depth);
            Vector3D bulletThen = start + velocity * (0.1f * contact.Time);
            Vector3 point = PointOf(contact, default);
            Assert.AreEqual(1f, point.Length(), 0.01f, "on the ball's surface");
            Assert.AreEqual(0.25f, (new Vector3D(contact.PointX, contact.PointY, contact.PointZ) - bulletThen).Length(), 0.01f, "on the particle's surface");
            Vector3 normal = NormalOf(contact);
            Assert.AreEqual(1f, normal.Length(), 1e-5f);
            TestPrimitives.AreNear(Vector3.Normalize(-(bulletThen - default(Vector3D))), normal, 2e-3f, "from the particle toward the ball");
            Assert.AreEqual(Vector3.Dot(velocity, normal), contact.ClosingSpeed, 1e-2f);
            Assert.AreEqual(2 * Vector3.Dot(velocity - bullet.Linear(), normal), contact.NormalImpulse, 1e-2f, "from the particle's change of velocity");
            Assert.AreEqual(5 * Vector3.Dot(ball.Linear(), normal), contact.NormalImpulse, 1e-2f, "from the ball's change of velocity");
        }

        [TestMethod]
        public void StepParticles_ThousandsOfParticlesHittingAWall_AreAllReachableThroughTheBuffers()
        {
            using WorldLifetime<SwarmWorld> world = Ecs.CreateWorld<SwarmWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<SwarmWorld>(space.Shapes.Box(new Vector3(1, 1000, 1000)));
            var bullets = new HashSet<Entity>();
            for (int row = 0; row < 64; row++)
                for (int column = 0; column < 64; column++)
                    bullets.Add(TestBodies.Bullet<SwarmWorld>(new Vector3D(-10, row * 2, column * 2), new Vector3(200, 0, 0)));

            RunPhases<SwarmWorld>(space, 0.1);

            Assert.AreEqual(4096, space.Contacts.Count);
            var reported = new HashSet<Entity>();
            int total = 0;
            for (int buffer = 0; buffer < space.Contacts.BufferCount; buffer++)
            {
                foreach (Contact contact in space.Contacts.GetBuffer(buffer)) reported.Add(contact.A);
                total += space.Contacts.GetBuffer(buffer).Length;
            }

            Assert.AreEqual(4096, total);
            Assert.IsTrue(reported.SetEquals(bullets), "each particle once");
        }

        [TestMethod]
        public void StepParticles_ParticlesWithHolesAndAPartialLastPiece_EachLiveOneHitsOnce()
        {
            using WorldLifetime<HolesWorld> world = Ecs.CreateWorld<HolesWorld>();
            var space = new PhysicsSpace();
            TestBodies.Rock<HolesWorld>(space.Shapes.Box(new Vector3(1000, 1, 1000)), new Vector3D(0, 20, 0));
            var alive = new HashSet<Entity>();
            for (int index = 0; index < 130; index++)
            {
                Entity<HolesWorld> bullet = TestBodies.Bullet<HolesWorld>(new Vector3D(index * 2, 0, 0), new Vector3(0, 200, 0));
                if (index % 3 == 0) Ecs.Destroy(bullet);
                else alive.Add(bullet);
            }

            List<Contact> contacts = RunPhases<HolesWorld>(space, 0.1).Particles;

            Assert.HasCount(alive.Count, contacts);
            Assert.IsTrue(contacts.Select(contact => contact.A).ToHashSet().SetEquals(alive));
            Assert.IsTrue(contacts.All(contact => Math.Abs(contact.PointY - 19) < 0.02));
        }

        private readonly struct ParticleFieldWorld : IWorld;

        private readonly struct SwarmWorld : IWorld;

        private readonly struct HolesWorld : IWorld;
    }
}
