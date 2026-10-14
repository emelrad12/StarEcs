using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.World;

public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class Dispatch
    {
        private readonly struct SwapWorld;
        private readonly struct SameArchetypeWorld;
        private readonly struct IsolationWorld;
        private readonly struct StructHandlerWorld;
        private readonly struct NextStepWorld;
        private readonly struct DeadWorld;
        private readonly struct SensorOrderWorld;
        private readonly struct CastOrderWorld;
        private readonly struct ParallelCastWorld;
        private readonly struct UnregisteredWorld;

        [TestMethod]
        public void DispatchContactBegins_HandlerOrderOppositeToStoredOrder_SwapsEntitiesAndFlipsNormal()
        {
            using TestPhysics<SwapWorld> scope = new();
            Entity<SwapWorld, TestShip> ship = scope.Ship(new(-0.95f, 0));
            Entity<SwapWorld, TestRock> rock = scope.Rock(Vector2.Zero);
            scope.Run(1);

            EventRecorder<SwapWorld, TestRock, TestShip> recorder = new();
            scope.Physics.DispatchContactBegins<TestRock, TestShip, EventRecorder<SwapWorld, TestRock, TestShip>>(recorder).Complete();

            var begin = recorder.Begins.Single();
            Assert.AreEqual(rock, begin.A);
            Assert.AreEqual(ship, begin.B);
            Assert.AreEqual(-1f, begin.Event.Normal.X, 1e-3f);
        }

        [TestMethod]
        public void DispatchContactBegins_SameArchetypePair_DeliversEachEventOnce()
        {
            using TestPhysics<SameArchetypeWorld> scope = new();
            scope.Ship(new(-0.45f, 0));
            scope.Ship(new(0.45f, 0));
            scope.Run(1);

            Assert.HasCount(1, new EventRecorder<SameArchetypeWorld, TestShip, TestShip>().Collect(scope.Physics).Begins);
        }

        [TestMethod]
        public void DispatchContactBegins_OtherArchetypePairs_AreNotVisited()
        {
            using TestPhysics<IsolationWorld> scope = new();
            Entity<IsolationWorld, TestShip> ship = scope.Ship(new(-0.95f, 0));
            scope.Rock(Vector2.Zero);
            scope.Ship(new(10, 0));
            scope.Wall(new(10.9f, 0), Shape2D.Polygon(TestOutlines.Box(0.5f, 0.5f)));
            scope.Run(1);

            var begins = new EventRecorder<IsolationWorld, TestShip, TestRock>().Collect(scope.Physics).Begins;

            Assert.AreEqual(ship, begins.Single().A);
            Assert.HasCount(1, new EventRecorder<IsolationWorld, TestShip, TestWall>().Collect(scope.Physics).Begins);
        }

        [TestMethod]
        public void DispatchContactBegins_StructHandler_RunsForEveryEvent()
        {
            using TestPhysics<StructHandlerWorld> scope = new();
            for (var index = 0; index < 50; index++)
            {
                scope.Ship(new(-0.45f, 3 * index));
                scope.Rock(new(0.45f, 3 * index));
            }

            scope.Run(1);
            var counter = new int[1];
            scope.Physics.DispatchContactBegins<TestShip, TestRock, CountingHandler<StructHandlerWorld>>(new(counter)).Complete();

            Assert.AreEqual(50, counter[0]);
        }

        [TestMethod]
        public void DispatchContactBegins_AfterNextStep_PreviousEventsAreGone()
        {
            using TestPhysics<NextStepWorld> scope = new();
            scope.Ship(new(-0.45f, 0));
            scope.Rock(new(0.45f, 0));
            scope.Run(1);
            Assert.HasCount(1, new EventRecorder<NextStepWorld, TestShip, TestRock>().Collect(scope.Physics).Begins);

            scope.Run(1);

            Assert.IsEmpty(new EventRecorder<NextStepWorld, TestShip, TestRock>().Collect(scope.Physics).Begins);
        }

        [TestMethod]
        public void DispatchContactEnds_DeadEntity_HandleIsNotAlive()
        {
            using TestPhysics<DeadWorld> scope = new();
            Entity<DeadWorld, TestShip> ship = scope.Ship(new(-0.45f, 0));
            scope.Rock(new(0.45f, 0));
            scope.Run(1);

            Ecs.Destroy(ship);
            scope.Run(1);

            var end = new EventRecorder<DeadWorld, TestShip, TestRock>().Collect(scope.Physics).Ends.Single();
            Assert.IsFalse(end.A.IsAlive);
            Assert.IsTrue(end.B.IsAlive);
        }

        [TestMethod]
        public void DispatchSensorBegins_DeliversSensorThenVisitor()
        {
            using TestPhysics<SensorOrderWorld> scope = new();
            Entity<SensorOrderWorld, TestShip> ship = scope.Ship(new(-0.45f, 0));
            Entity<SensorOrderWorld, TestRock> sensor = scope.Rock(new(0.45f, 0));
            sensor.Get<TestShape>().Value.IsSensor = true;
            scope.Run(1);

            var begin = new EventRecorder<SensorOrderWorld, TestRock, TestShip>().Collect(scope.Physics).SensorBegins.Single();

            Assert.AreEqual(sensor, begin.Sensor);
            Assert.AreEqual(ship, begin.Visitor);
            Assert.IsEmpty(new EventRecorder<SensorOrderWorld, TestShip, TestRock>().Collect(scope.Physics).SensorBegins);
        }

        [TestMethod]
        public void DispatchCastHits_DeliversCasterThenTarget()
        {
            using TestPhysics<CastOrderWorld> scope = new();
            Entity<CastOrderWorld, TestShot> shot = scope.Shot(new(-5, 0), new(360, 0));
            Entity<CastOrderWorld, TestShip> ship = scope.Ship(Vector2.Zero);
            scope.Run(1);

            EventRecorder<CastOrderWorld, TestShot, TestShip> recorder = new();
            scope.Physics.DispatchCastHits<TestShot, TestShip, EventRecorder<CastOrderWorld, TestShot, TestShip>>(recorder).Complete();

            var hit = recorder.CastHits.Single();
            Assert.AreEqual(shot, hit.Caster);
            Assert.AreEqual(ship, hit.Target);
        }

        [TestMethod]
        public void DispatchCastHits_ManyEvents_DeliversAllInParallel()
        {
            using TestPhysics<ParallelCastWorld> scope = new();
            scope.Wall(new(0, 0), Shape2D.Polygon(TestOutlines.Box(0.05f, 500)));
            for (var index = 0; index < 400; index++)
            {
                scope.Shot(new(-3, index - 200), new(360, 0));
            }

            scope.Run(1);
            var counter = new int[1];
            scope.Physics.DispatchCastHits<TestShot, TestWall, CountingHandler<ParallelCastWorld>>(new(counter)).Complete();

            Assert.AreEqual(400, counter[0]);
        }

        [TestMethod]
        public void DispatchContactBegins_UnregisteredArchetype_Throws()
        {
            using TestPhysics<UnregisteredWorld> scope = new(register: false);
            scope.Physics.AddDynamicBodies<TestShip, TestPose, TestMotion, TestMass, TestShape>();

            Assert.ThrowsExactly<InvalidOperationException>(() =>
                scope.Physics.DispatchContactBegins<TestShip, TestRock, EventRecorder<UnregisteredWorld, TestShip, TestRock>>(new()));
        }
    }

    private readonly struct CountingHandler<TWorld>(int[] counter) : IContactBeginHandler<TWorld, TestShip, TestRock>, ICastHitHandler<TWorld, TestShot, TestWall>
    {
        public void OnContactBegin(Entity<TWorld, TestShip> a, Entity<TWorld, TestRock> b, in ContactBeginEvent contact) => Interlocked.Increment(ref counter[0]);

        public void OnCastHit(Entity<TWorld, TestShot> caster, Entity<TWorld, TestWall> target, in CastHitEvent hit) => Interlocked.Increment(ref counter[0]);
    }
}
