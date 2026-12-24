using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Motion without contacts: <see cref="PhysicsSpace.StepBodies{TWorld}"/> moves every rigid body exactly as
/// <see cref="RigidMotion.Step"/> does, the expectations of the game's <c>PhysicsManagerTest</c>, and the particle phases move each particle along its
/// velocity. Bodies are kept far apart, so nothing touches.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class BodyMotion
    {
        private readonly PhysicsSpace _space = new();

        private void RunTick<TWorld>(double seconds) where TWorld : struct, IWorld
        {
            _space.StepBodies<TWorld>(seconds);
            _space.StepInterceptors<TWorld>();
            _space.StepParticles<TWorld>();
        }

        [TestMethod]
        public void StepBodies_ShipsAndCrates_MoveByTheirVelocityOverOneTick()
        {
            using WorldLifetime<VelocityWorld> world = Ecs.CreateWorld<VelocityWorld>();
            int shape = _space.Shapes.Sphere(1);
            Entity<VelocityWorld> ship = TestBodies.Ship<VelocityWorld>(shape, new Vector3D(0, 0, 0), new Vector3(10, 0, 0));
            SpawnReservation<VelocityWorld, TestCrate> crateReservation = Ecs.Spawn<VelocityWorld, TestCrate>();
            crateReservation.Set(new PositionComponent { Y = 1000 });
            crateReservation.Set(new RotationComponent { W = 1 });
            crateReservation.Set(new LinearVelocityComponent { Z = -10 });
            crateReservation.Set(new MassComponent { Kilograms = 5 });
            crateReservation.Set(new InertiaComponent { X = 1, Y = 1, Z = 1 });
            crateReservation.Set(new ShapeComponent { Id = shape });
            crateReservation.Set(new CollisionFilterComponent { Layers = 1, Mask = 1 });
            Entity<VelocityWorld, TestCrate> crate = crateReservation.Commit();

            RunTick<VelocityWorld>(0.1);

            Assert.AreEqual(1.0, PositionComponent.Of(ship).X, 1e-9);
            Assert.AreEqual(-1.0, PositionComponent.Of(crate).Z, 1e-9);
            Assert.AreEqual(1000.0, PositionComponent.Of(crate).Y);
        }

        [TestMethod]
        public void StepBodies_AppliedWrench_IsIntegratedThenCleared()
        {
            using WorldLifetime<WrenchWorld> world = Ecs.CreateWorld<WrenchWorld>();
            Entity<WrenchWorld, TestShip> ship = TestBodies.Ship<WrenchWorld>(_space.Shapes.Sphere(1), mass: 1000);
            ship.Set(new WrenchComponent { ForceY = -1000, TorqueZ = 100 });

            RunTick<WrenchWorld>(0.1);

            Assert.IsLessThan(0f, ship.Read<LinearVelocityComponent>().Y);
            Assert.IsGreaterThan(0f, ship.Read<AngularVelocityComponent>().Z);
            Assert.AreEqual(default, ship.Read<WrenchComponent>());
        }

        [TestMethod]
        public void StepBodies_ShipAtRestWithNothingApplied_StaysExactlyPut()
        {
            using WorldLifetime<RestWorld> world = Ecs.CreateWorld<RestWorld>();
            Entity<RestWorld, TestShip> ship = TestBodies.Ship<RestWorld>(_space.Shapes.Sphere(1), new Vector3D(1, 2, 3));

            RunTick<RestWorld>(0.1);

            Assert.AreEqual(new PositionComponent { X = 1, Y = 2, Z = 3 }, ship.Read<PositionComponent>());
            Assert.AreEqual(new RotationComponent { W = 1 }, ship.Read<RotationComponent>());
        }

        [TestMethod]
        public void StepBodies_ImmovableBody_IsLeftByteForByteUnchanged()
        {
            using WorldLifetime<StillWorld> world = Ecs.CreateWorld<StillWorld>();
            Quaternion turned = Quaternion.Normalize(new Quaternion(0.1f, -0.7f, 0.3f, 0.6f));
            Entity<StillWorld, TestRock> rock = TestBodies.Rock<StillWorld>(_space.Shapes.Sphere(5), new Vector3D(1e9 + 0.1, -2.5, 7), layers: 3, mask: 5, group: 9);
            rock.Set(new RotationComponent { X = turned.X, Y = turned.Y, Z = turned.Z, W = turned.W });
            PositionComponent position = rock.Read<PositionComponent>();
            RotationComponent rotation = rock.Read<RotationComponent>();
            ShapeComponent shape = rock.Read<ShapeComponent>();
            CollisionFilterComponent filter = rock.Read<CollisionFilterComponent>();
            TestBodies.Ship<StillWorld>(_space.Shapes.Sphere(1), new Vector3D(-1e6, 0, 0), new Vector3(100, 0, 0));

            foreach (double seconds in new[] { 0.02, 0.1, 0.2 }) RunTick<StillWorld>(seconds);

            Assert.AreEqual(position, rock.Read<PositionComponent>());
            Assert.AreEqual(rotation, rock.Read<RotationComponent>());
            Assert.AreEqual(shape, rock.Read<ShapeComponent>());
            Assert.AreEqual(filter, rock.Read<CollisionFilterComponent>());
        }

        [TestMethod]
        public void StepBodies_SeededBodiesWithHolesInTwoArchetypes_MatchRigidMotionStepBitForBit()
        {
            using WorldLifetime<SeededWorld> world = Ecs.CreateWorld<SeededWorld>();
            int shape = _space.Shapes.Sphere(0.5f);
            var random = new Random(20261221);
            var ships = new Entity<SeededWorld, TestShip>[200];
            for (int index = 0; index < ships.Length; index++) ships[index] = SpawnDefaultRigid<SeededWorld, TestShip>(shape);
            var live = new List<Entity<SeededWorld>>();
            for (int index = 0; index < ships.Length; index++)
            {
                // Holes in full pieces, a group of eight lanes with one live body (64 to 71), a group with none (128 to 135), and a partial last piece.
                bool hole = index % 7 == 2 || (index >= 64 && index < 71) || (index >= 128 && index < 136);
                if (hole) Ecs.Destroy(ships[index]);
                else live.Add(ships[index]);
            }

            for (int index = 0; index < 13; index++) live.Add(SpawnDefaultRigid<SeededWorld, TestCrate>(shape));

            foreach (double seconds in new[] { PhysicsSpace.MinStepSeconds, 0.1, PhysicsSpace.MaxStepSeconds })
            {
                MotionState[] expected = [.. live.Select(body => Randomize(body, random, shape, seconds))];

                RunTick<SeededWorld>(seconds);

                for (int index = 0; index < live.Count; index++) AssertMovedExactly(expected[index], live[index], $"{seconds} s, body {index}");
            }
        }

        [TestMethod]
        public void StepBodies_SeededBodiesWithoutAColliderAmongOthers_MatchRigidMotionStepBitForBit()
        {
            using WorldLifetime<DriftWorld> world = Ecs.CreateWorld<DriftWorld>();
            int shape = _space.Shapes.Sphere(0.5f);
            var random = new Random(20261223);
            var live = new List<Entity<DriftWorld>>();
            for (int index = 0; index < 200; index++)
            {
                Entity<DriftWorld> drifter = TestBodies.Drifter<DriftWorld>();
                // Holes in full pieces, a group of eight lanes with one live body (64 to 71), a group with none (128 to 135), and a partial last piece.
                if (index % 7 == 2 || (index >= 64 && index < 71) || (index >= 128 && index < 136)) Ecs.Destroy(drifter);
                else live.Add(drifter);
            }

            for (int index = 0; index < 13; index++) live.Add(SpawnDefaultRigid<DriftWorld, TestShip>(shape));

            foreach (double seconds in new[] { PhysicsSpace.MinStepSeconds, 0.1, PhysicsSpace.MaxStepSeconds })
            {
                MotionState[] expected = [.. live.Select(body => Randomize(body, random, shape, seconds))];

                RunTick<DriftWorld>(seconds);

                for (int index = 0; index < live.Count; index++) AssertMovedExactly(expected[index], live[index], $"{seconds} s, body {index}");
            }
        }

        [TestMethod]
        public void StepBodies_DestroyedSlotsBetweenLiveBodies_AreNotWritten()
        {
            using WorldLifetime<HoleWorld> world = Ecs.CreateWorld<HoleWorld>();
            int shape = _space.Shapes.Sphere(0.5f);
            var random = new Random(99);
            var ships = new (Entity Ship, Entity Drifter)[150];
            for (int index = 0; index < ships.Length; index++)
            {
                SpawnReservation<HoleWorld, TestShip> ship = Ecs.Spawn<HoleWorld, TestShip>();
                SpawnReservation<HoleWorld, TestDrifter> drifter = Ecs.Spawn<HoleWorld, TestDrifter>();
                Randomize<HoleWorld>(ship.Entity, random, shape, 0.1);
                Randomize<HoleWorld>(drifter.Entity, random, shape, 0.1);
                ships[index] = (ship.Commit(), drifter.Commit());
            }

            for (int index = 0; index < ships.Length; index++)
            {
                if (index % 7 != 2 && (index < 64 || index >= 71)) continue;
                Ecs.Destroy(ships[index].Ship);
                Ecs.Destroy(ships[index].Drifter);
            }

            const float floatSentinel = 12345.5f;
            const double doubleSentinel = 987654.25;
            MotionTestQueries.WriteDeadSentinelsQuery<HoleWorld>(doubleSentinel, floatSentinel).Complete();

            RunTick<HoleWorld>(0.1);

            var violations = new List<int>();
            MotionTestQueries.CheckDeadSentinelsQuery<HoleWorld>(doubleSentinel, floatSentinel, violations).Complete();
            Assert.IsEmpty(violations, $"Destroyed slots changed: {string.Join(", ", violations)}");
        }

        private static Entity<TWorld, TArchetype> SpawnDefaultRigid<TWorld, TArchetype>(int shape) where TWorld : struct, IWorld where TArchetype : struct, IArchetype
        {
            SpawnReservation<TWorld, TArchetype> reservation = Ecs.Spawn<TWorld, TArchetype>();
            Entity<TWorld> entity = reservation.Entity;
            entity.Set(new RotationComponent { W = 1 });
            entity.Set(new MassComponent { Kilograms = 1 });
            entity.Set(new InertiaComponent { X = 1, Y = 1, Z = 1 });
            entity.Set(new ShapeComponent { Id = shape });
            return reservation.Commit();
        }

        /// <summary>Gives <paramref name="body"/> random state far from the others, and returns where <see cref="RigidMotion.Step"/> takes it.</summary>
        private static MotionState Randomize<TWorld>(Entity<TWorld> body, Random random, int shape, double seconds) where TWorld : struct, IWorld
        {
            float Range(float min, float max) => min + (max - min) * random.NextSingle();
            double mass = 10 + random.NextDouble() * 1e6;
            var inertia = new Vector3(Range(5, 5000), Range(5, 5000), Range(5, 5000));
            var linearDrag = new Vector3(random.Next(4) == 0 ? 0 : Range(0, 5), random.Next(4) == 0 ? 0 : Range(0, 5), random.Next(4) == 0 ? 0 : Range(0, 5));
            // Some spin far faster than their drag lets a body spin for long.
            float spin = random.Next(4) == 0 ? 3e4f : 3;
            var angularDrag = new Vector3(random.Next(4) == 0 ? 0 : Range(0, 50), random.Next(4) == 0 ? 0 : Range(0, 50), random.Next(4) == 0 ? 0 : Range(0, 50));
            var state = new MotionState
            {
                X = (random.NextDouble() * 2 - 1) * 1e7,
                Y = (random.NextDouble() * 2 - 1) * 1e7,
                Z = (random.NextDouble() * 2 - 1) * 1e7,
                Rotation = Quaternion.Normalize(new Quaternion(Range(-1, 1), Range(-1, 1), Range(-1, 1), Range(-1, 1))),
                Linear = new Vector3(Range(-200, 200), Range(-200, 200), Range(-200, 200)),
                Angular = new Vector3(Range(-spin, spin), Range(-spin, spin), Range(-spin, spin)),
            };
            var applied = new Wrench(new Vector3(Range(-5e4f, 5e4f), Range(-5e4f, 5e4f), Range(-5e4f, 5e4f)), new Vector3(Range(-5e3f, 5e3f), Range(-5e3f, 5e3f), Range(-5e3f, 5e3f)));

            body.Set(new PositionComponent { X = state.X, Y = state.Y, Z = state.Z });
            body.Set(new RotationComponent { X = state.Rotation.X, Y = state.Rotation.Y, Z = state.Rotation.Z, W = state.Rotation.W });
            body.Set(new LinearVelocityComponent { X = state.Linear.X, Y = state.Linear.Y, Z = state.Linear.Z });
            body.Set(new AngularVelocityComponent { X = state.Angular.X, Y = state.Angular.Y, Z = state.Angular.Z });
            body.Set(new MassComponent { Kilograms = mass });
            body.Set(new InertiaComponent { X = inertia.X, Y = inertia.Y, Z = inertia.Z });
            body.Set(new DragComponent { LinearX = linearDrag.X, LinearY = linearDrag.Y, LinearZ = linearDrag.Z, AngularX = angularDrag.X, AngularY = angularDrag.Y, AngularZ = angularDrag.Z });
            body.Set(new WrenchComponent
            {
                ForceX = applied.Force.X, ForceY = applied.Force.Y, ForceZ = applied.Force.Z, TorqueX = applied.Torque.X, TorqueY = applied.Torque.Y, TorqueZ = applied.Torque.Z,
            });
            if (body.Has<ShapeComponent>())
            {
                body.Set(new ShapeComponent { Id = shape });
                body.Set(new CollisionFilterComponent { Layers = TestBodies.AllLayers, Mask = TestBodies.AllLayers });
            }

            RigidMotion.Step(ref state, new BodyProperties(mass, inertia, linearDrag, angularDrag), applied, seconds);
            return state;
        }

        private static void AssertMovedExactly<TWorld>(in MotionState expected, Entity<TWorld> body, string what) where TWorld : struct, IWorld
        {
            Assert.IsTrue(float.IsFinite(expected.Angular.Length()), $"{what}: the spin is {expected.Angular}");
            Assert.AreEqual(new PositionComponent { X = expected.X, Y = expected.Y, Z = expected.Z }, body.Read<PositionComponent>(), $"{what}: position");
            Assert.AreEqual(new RotationComponent { X = expected.Rotation.X, Y = expected.Rotation.Y, Z = expected.Rotation.Z, W = expected.Rotation.W }, body.Read<RotationComponent>(),
                $"{what}: rotation");
            Assert.AreEqual(new LinearVelocityComponent { X = expected.Linear.X, Y = expected.Linear.Y, Z = expected.Linear.Z }, body.Read<LinearVelocityComponent>(), $"{what}: linear velocity");
            Assert.AreEqual(new AngularVelocityComponent { X = expected.Angular.X, Y = expected.Angular.Y, Z = expected.Angular.Z }, body.Read<AngularVelocityComponent>(),
                $"{what}: angular velocity");
            Assert.AreEqual(default, body.Read<WrenchComponent>(), $"{what}: wrench");
        }

        private readonly struct VelocityWorld : IWorld;

        private readonly struct WrenchWorld : IWorld;

        private readonly struct RestWorld : IWorld;

        private readonly struct StillWorld : IWorld;

        private readonly struct SeededWorld : IWorld;

        private readonly struct DriftWorld : IWorld;

        private readonly struct HoleWorld : IWorld;
    }

    [TestClass]
    public class ParticleMotion
    {
        private readonly PhysicsSpace _space = new();

        [TestMethod]
        public void StepParticles_EachTickLength_MovesByTheFloatPathWidened()
        {
            using WorldLifetime<PathWorld> world = Ecs.CreateWorld<PathWorld>();
            var velocity = new Vector3(1234.5678f, -0.001f, 98765.4f);
            var bullets = new (Entity<PathWorld, TestBullet> Bullet, Vector3D Start)[]
            {
                (TestBodies.Bullet<PathWorld>(new Vector3D(0.1, 0.2, 0.3), velocity, 0.05f), new Vector3D(0.1, 0.2, 0.3)),
                (TestBodies.Bullet<PathWorld>(new Vector3D(1e9 + 0.37, -1e9, 3e9), velocity, 0.05f), new Vector3D(1e9 + 0.37, -1e9, 3e9)),
                (TestBodies.Bullet<PathWorld>(new Vector3D(-1e9, 5e8, 1e9), Vector3.Zero), new Vector3D(-1e9, 5e8, 1e9)),
            };

            foreach (double seconds in new[] { PhysicsSpace.MinStepSeconds, PhysicsSpace.MaxStepSeconds })
            {
                foreach ((Entity<PathWorld, TestBullet> bullet, Vector3D start) in bullets) bullet.Set(new PositionComponent { X = start.X, Y = start.Y, Z = start.Z });
                _space.StepBodies<PathWorld>(seconds);
                _space.StepInterceptors<PathWorld>();
                _space.StepParticles<PathWorld>();

                foreach ((Entity<PathWorld, TestBullet> bullet, Vector3D start) in bullets)
                {
                    Vector3 path = bullet.Read<LinearVelocityComponent>() is var v ? new Vector3(v.X, v.Y, v.Z) * (float)seconds : default;
                    Assert.AreEqual(new PositionComponent { X = start.X + path.X, Y = start.Y + path.Y, Z = start.Z + path.Z }, bullet.Read<PositionComponent>(), $"{seconds} s from {start}");
                }
            }

            Assert.AreEqual(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z }, bullets[0].Bullet.Read<LinearVelocityComponent>());
            Assert.AreEqual(new PositionComponent { X = -1e9, Y = 5e8, Z = 1e9 }, bullets[2].Bullet.Read<PositionComponent>());
        }

        [TestMethod]
        public void StepInterceptors_InterceptorsAndOrdinaryParticles_MovesOnlyTheInterceptors()
        {
            using WorldLifetime<PhaseWorld> world = Ecs.CreateWorld<PhaseWorld>();
            Entity<PhaseWorld, TestBullet> interceptor = TestBodies.Bullet<PhaseWorld>(new Vector3D(0, 0, 0), new Vector3(100, 0, 0), interceptor: true);
            Entity<PhaseWorld, TestBullet> ordinary = TestBodies.Bullet<PhaseWorld>(new Vector3D(0, 1000, 0), new Vector3(0, 0, 100));

            _space.StepBodies<PhaseWorld>(0.1);
            _space.StepInterceptors<PhaseWorld>();

            Assert.AreEqual(new PositionComponent { X = 10 }, interceptor.Read<PositionComponent>());
            Assert.AreEqual(new PositionComponent { Y = 1000 }, ordinary.Read<PositionComponent>());

            _space.StepParticles<PhaseWorld>();

            Assert.AreEqual(new PositionComponent { X = 10 }, interceptor.Read<PositionComponent>());
            Assert.AreEqual(new PositionComponent { Y = 1000, Z = 10 }, ordinary.Read<PositionComponent>());
            Assert.AreEqual(0, _space.Contacts.Count);
        }

        [TestMethod]
        public void StepParticles_ParticlesBesideDistantBodies_MoveTheirWholePathWithoutContacts()
        {
            using WorldLifetime<CrowdWorld> world = Ecs.CreateWorld<CrowdWorld>();
            TestBodies.Rock<CrowdWorld>(_space.Shapes.Sphere(10), new Vector3D(0, 500, 0));
            TestBodies.Ship<CrowdWorld>(_space.Shapes.Sphere(10), new Vector3D(0, -500, 0));
            var bullets = new Entity<CrowdWorld, TestBullet>[300];
            for (int index = 0; index < bullets.Length; index++) bullets[index] = TestBodies.Bullet<CrowdWorld>(new Vector3D(index * 3, 0, 0), new Vector3(0, 0, 1000 + index), 0.1f);

            _space.StepBodies<CrowdWorld>(0.1);
            _space.StepInterceptors<CrowdWorld>();
            _space.StepParticles<CrowdWorld>();

            for (int index = 0; index < bullets.Length; index++)
                Assert.AreEqual(new PositionComponent { X = index * 3, Z = (1000f + index) * 0.1f }, bullets[index].Read<PositionComponent>(), $"bullet {index}");
            Assert.AreEqual(0, _space.Contacts.Count);
        }

        private readonly struct PathWorld : IWorld;

        private readonly struct PhaseWorld : IWorld;

        private readonly struct CrowdWorld : IWorld;
    }
}

/// <summary>Writes and checks sentinel values in the destroyed slots of test ships and drifters, to show the step writes only live slots.</summary>
internal static partial class MotionTestQueries
{
    [VectorizedQuery(typeof(TestShip), typeof(TestDrifter), VectorSize = 64)]
    public static void WriteDeadSentinels<TWorld>(QueryBatch batch, PositionComponent.Columns positions, RotationComponent.Columns rotations, LinearVelocityComponent.Columns linear,
        AngularVelocityComponent.Columns angular, WrenchComponent.Columns wrenches, double doubleValue, float floatValue) where TWorld : struct, IWorld
    {
        for (int index = 0; index < batch.Length; index++)
        {
            if (batch.IsSelected(index)) continue;
            positions.X.Span[index] = positions.Y.Span[index] = positions.Z.Span[index] = doubleValue;
            rotations.X.Span[index] = rotations.Y.Span[index] = rotations.Z.Span[index] = rotations.W.Span[index] = floatValue;
            linear.X.Span[index] = linear.Y.Span[index] = linear.Z.Span[index] = floatValue;
            angular.X.Span[index] = angular.Y.Span[index] = angular.Z.Span[index] = floatValue;
            wrenches.ForceX.Span[index] = wrenches.ForceY.Span[index] = wrenches.ForceZ.Span[index] = floatValue;
            wrenches.TorqueX.Span[index] = wrenches.TorqueY.Span[index] = wrenches.TorqueZ.Span[index] = floatValue;
        }
    }

    [VectorizedQuery(typeof(TestShip), typeof(TestDrifter), VectorSize = 64)]
    public static void CheckDeadSentinels<TWorld>(QueryBatch batch, PositionComponent.ReadOnlyColumns positions, RotationComponent.ReadOnlyColumns rotations,
        LinearVelocityComponent.ReadOnlyColumns linear, AngularVelocityComponent.ReadOnlyColumns angular, WrenchComponent.ReadOnlyColumns wrenches, double doubleValue, float floatValue,
        List<int> violations) where TWorld : struct, IWorld
    {
        for (int index = 0; index < batch.Length; index++)
        {
            if (batch.IsSelected(index)) continue;
            bool kept = positions.X.Span[index] == doubleValue && positions.Y.Span[index] == doubleValue && positions.Z.Span[index] == doubleValue
                && rotations.X.Span[index] == floatValue && rotations.Y.Span[index] == floatValue && rotations.Z.Span[index] == floatValue && rotations.W.Span[index] == floatValue
                && linear.X.Span[index] == floatValue && linear.Y.Span[index] == floatValue && linear.Z.Span[index] == floatValue
                && angular.X.Span[index] == floatValue && angular.Y.Span[index] == floatValue && angular.Z.Span[index] == floatValue
                && wrenches.ForceX.Span[index] == floatValue && wrenches.ForceY.Span[index] == floatValue && wrenches.ForceZ.Span[index] == floatValue
                && wrenches.TorqueX.Span[index] == floatValue && wrenches.TorqueY.Span[index] == floatValue && wrenches.TorqueZ.Span[index] == floatValue;
            if (!kept)
            {
                lock (violations) violations.Add(batch.FirstSlot + index);
            }
        }
    }
}
