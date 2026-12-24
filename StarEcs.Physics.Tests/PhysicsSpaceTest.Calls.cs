using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Physics.Tests;

/// <summary>The order of the step calls, their world, the tick length and shape ids.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class StepCalls
    {
        private readonly PhysicsSpace _space = new();

        [TestMethod]
        [DataRow(0.0199)]
        [DataRow(0.2001)]
        [DataRow(0.0)]
        [DataRow(-0.1)]
        [DataRow(double.NaN)]
        [DataRow(double.PositiveInfinity)]
        public void StepBodies_TickOutsideRange_ThrowsArgumentOutOfRange(double seconds) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _space.StepBodies<RangeWorld>(seconds));

        [TestMethod]
        public void StepBodies_TickAtEitherEndOfRangeOrBetween_RunsWholeTicks()
        {
            using WorldLifetime<EdgeWorld> world = Ecs.CreateWorld<EdgeWorld>();
            TestBodies.Ship<EdgeWorld>(_space.Shapes.Sphere(1));

            foreach (double seconds in new[] { PhysicsSpace.MinStepSeconds, 0.1, PhysicsSpace.MaxStepSeconds }) RunTick<EdgeWorld>(seconds);
        }

        [TestMethod]
        public void StepInterceptors_BeforeAnyStepBodies_ThrowsInvalidOperation()
        {
            using WorldLifetime<FirstWorld> world = Ecs.CreateWorld<FirstWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(_space.StepInterceptors<FirstWorld>);
            Assert.ThrowsExactly<InvalidOperationException>(_space.StepParticles<FirstWorld>);
        }

        [TestMethod]
        public void StepCall_OutOfOrder_ThrowsInvalidOperation()
        {
            using WorldLifetime<OrderWorld> world = Ecs.CreateWorld<OrderWorld>();
            _space.StepBodies<OrderWorld>(0.1);

            Assert.ThrowsExactly<InvalidOperationException>(() => _space.StepBodies<OrderWorld>(0.1));
            Assert.ThrowsExactly<InvalidOperationException>(_space.StepParticles<OrderWorld>);
            _space.StepInterceptors<OrderWorld>();
            Assert.ThrowsExactly<InvalidOperationException>(_space.StepInterceptors<OrderWorld>);
            Assert.ThrowsExactly<InvalidOperationException>(() => _space.StepBodies<OrderWorld>(0.1));
            _space.StepParticles<OrderWorld>();
            Assert.ThrowsExactly<InvalidOperationException>(_space.StepInterceptors<OrderWorld>);
            Assert.ThrowsExactly<InvalidOperationException>(_space.StepParticles<OrderWorld>);
        }

        [TestMethod]
        public void StepCall_OutOfOrder_LeavesTheTickWhereItWas()
        {
            using WorldLifetime<KeepWorld> world = Ecs.CreateWorld<KeepWorld>();
            _space.StepBodies<KeepWorld>(0.1);

            Assert.ThrowsExactly<InvalidOperationException>(_space.StepParticles<KeepWorld>);

            _space.StepInterceptors<KeepWorld>();
            _space.StepParticles<KeepWorld>();
        }

        [TestMethod]
        public void StepCall_SecondWorldType_ThrowsInvalidOperation()
        {
            using WorldLifetime<FirstWorld2> first = Ecs.CreateWorld<FirstWorld2>();
            using WorldLifetime<SecondWorld> second = Ecs.CreateWorld<SecondWorld>();
            RunTick<FirstWorld2>(0.1);

            InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => _space.StepBodies<SecondWorld>(0.1));

            Assert.Contains(nameof(SecondWorld), failure.Message);
            RunTick<FirstWorld2>(0.1);
        }

        [TestMethod]
        public void StepBodies_ShipWithUnknownShapeId_ThrowsNamingTheEntity()
        {
            using WorldLifetime<UnknownWorld> world = Ecs.CreateWorld<UnknownWorld>();
            _space.Shapes.Sphere(1);
            TestBodies.Ship<UnknownWorld>(1);
            Entity bad = TestBodies.Ship<UnknownWorld>(2);

            InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => _space.StepBodies<UnknownWorld>(0.1));

            Assert.Contains(bad.ToString(), failure.Message);
            Assert.Contains("shape id 2", failure.Message);
        }

        [TestMethod]
        public void StepBodies_ShapeOnWhatIsNoBody_IsNeitherCheckedNorCounted()
        {
            using WorldLifetime<BlueprintWorld> world = Ecs.CreateWorld<BlueprintWorld>();
            TestBodies.Ship<BlueprintWorld>(_space.Shapes.Sphere(1));
            SpawnReservation<BlueprintWorld, TestBlueprint> blueprint = Ecs.Spawn<BlueprintWorld, TestBlueprint>();
            blueprint.Set(new ShapeComponent { Id = 9 });
            blueprint.Commit();

            RunTick<BlueprintWorld>(0.1);

            Assert.AreEqual(1, _space.Counter);
            Assert.AreEqual(1, _space.BodyCount);
        }

        [TestMethod]
        public void Spawn_RockWithShapeIdZero_ThrowsSpawnValidationException()
        {
            using OffPathWorld.Scope<ZeroWorld> world = OffPathWorld.Create<ZeroWorld>();

            SpawnValidationException failure = Assert.ThrowsExactly<SpawnValidationException>(SpawnRock);

            Assert.AreEqual(typeof(ShapeComponent), failure.Failures.Single().Owner);

            static void SpawnRock()
            {
                SpawnReservation<ZeroWorld, TestRock> rock = Ecs.Spawn<ZeroWorld, TestRock>();
                rock.Set(new RotationComponent { W = 1 });
                rock.Set(new ShapeComponent { Id = 0 });
                rock.Commit();
            }
        }

        [TestMethod]
        public void StepBodies_UnknownShapeId_ThrowsBeforeMovingAnything()
        {
            using WorldLifetime<StillWorld> world = Ecs.CreateWorld<StillWorld>();
            Entity<StillWorld, TestShip> good = TestBodies.Ship<StillWorld>(_space.Shapes.Sphere(1), new Vector3D(1, 2, 3), new Vector3(10, 0, 0));
            good.Set(new WrenchComponent { ForceX = 5, TorqueZ = 2 });
            good.Set(new AngularVelocityComponent { Y = 1 });
            TestBodies.Ship<StillWorld>(9);

            Assert.ThrowsExactly<InvalidOperationException>(() => _space.StepBodies<StillWorld>(0.1));

            Assert.AreEqual(new PositionComponent { X = 1, Y = 2, Z = 3 }, good.Read<PositionComponent>());
            Assert.AreEqual(new RotationComponent { W = 1 }, good.Read<RotationComponent>());
            Assert.AreEqual(new LinearVelocityComponent { X = 10 }, good.Read<LinearVelocityComponent>());
            Assert.AreEqual(new AngularVelocityComponent { Y = 1 }, good.Read<AngularVelocityComponent>());
            Assert.AreEqual(new WrenchComponent { ForceX = 5, TorqueZ = 2 }, good.Read<WrenchComponent>());
        }

        private void RunTick<TWorld>(double seconds) where TWorld : struct, IWorld
        {
            _space.StepBodies<TWorld>(seconds);
            _space.StepInterceptors<TWorld>();
            _space.StepParticles<TWorld>();
        }

        private readonly struct RangeWorld : IWorld;

        private readonly struct EdgeWorld : IWorld;

        private readonly struct FirstWorld : IWorld;

        private readonly struct OrderWorld : IWorld;

        private readonly struct KeepWorld : IWorld;

        private readonly struct FirstWorld2 : IWorld;

        private readonly struct SecondWorld : IWorld;

        private readonly struct UnknownWorld : IWorld;

        private readonly struct BlueprintWorld : IWorld;

        private readonly struct ZeroWorld : IWorld;

        private readonly struct StillWorld : IWorld;
    }
}
