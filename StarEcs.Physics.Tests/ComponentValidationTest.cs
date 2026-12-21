using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Input contracts enforced on commit by the physics components' <see cref="IColumnarValidator{TReadOnlyRef}"/> implementations: invalid values fail at
/// commit or replay before the entity ever becomes alive. Off-path cases use <see cref="OffPathWorld"/> so no world is reused or disposed normally after a
/// failed validation.
/// </summary>
[TestClass]
public class ComponentValidationTest
{
    private static SpawnReservation<TWorld, TestShip> ReserveValidShip<TWorld>() where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestShip> reservation = Ecs.Spawn<TWorld, TestShip>();
        reservation.Set(new RotationComponent { W = 1 });
        reservation.Set(new MassComponent { Kilograms = 1 });
        reservation.Set(new InertiaComponent { X = 1, Y = 1, Z = 1 });
        reservation.Set(new ShapeComponent { Id = 1 });
        return reservation;
    }

    private static SpawnReservation<TWorld, TestRock> ReserveValidRock<TWorld>() where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestRock> reservation = Ecs.Spawn<TWorld, TestRock>();
        reservation.Set(new RotationComponent { W = 1 });
        reservation.Set(new ShapeComponent { Id = 1 });
        return reservation;
    }

    private static SpawnReservation<TWorld, TestBullet> ReserveValidBullet<TWorld>() where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestBullet> reservation = Ecs.Spawn<TWorld, TestBullet>();
        reservation.Set(new MassComponent { Kilograms = 1 });
        return reservation;
    }

    [TestClass]
    public class RigidAndImmovableBodies
    {
        [TestMethod]
        public void Commit_DefaultRigidBodyWithoutRequiredFields_ThrowsListingEveryFailureAndLeavesEntityDead()
        {
            using OffPathWorld.Scope<DefaultShipWorld> world = OffPathWorld.Create<DefaultShipWorld>();
            SpawnReservation<DefaultShipWorld, TestShip> reservation = Ecs.Spawn<DefaultShipWorld, TestShip>();
            Entity<DefaultShipWorld, TestShip> handle = reservation.Entity;

            SpawnValidationException failure = CommitExpectingFailure(reservation);

            Assert.IsFalse(handle.IsAlive);
            Type[] owners = [.. failure.Failures.Select(item => item.Owner)];
            CollectionAssert.Contains(owners, typeof(RotationComponent));
            CollectionAssert.Contains(owners, typeof(MassComponent));
            CollectionAssert.Contains(owners, typeof(InertiaComponent));
            CollectionAssert.Contains(owners, typeof(ShapeComponent));
        }

        [TestMethod]
        public void Commit_ValidDefaultsWithOnlyRequiredFields_Succeeds()
        {
            using WorldLifetime<ValidShipWorld> world = Ecs.CreateWorld<ValidShipWorld>();
            Entity<ValidShipWorld, TestShip> ship = ReserveValidShip<ValidShipWorld>().Commit();
            Entity<ValidShipWorld, TestRock> rock = ReserveValidRock<ValidShipWorld>().Commit();

            Assert.IsTrue(ship.IsAlive);
            Assert.IsTrue(rock.IsAlive);
        }

        [TestMethod]
        public void Commit_NonFinitePosition_FailsValidation()
        {
            PositionComponent[] invalid =
            [
                new() { X = double.NaN },
                new() { Y = double.PositiveInfinity },
                new() { Z = double.NegativeInfinity },
            ];
            foreach (PositionComponent value in invalid)
            {
                using OffPathWorld.Scope<PositionWorld> world = OffPathWorld.Create<PositionWorld>();
                SpawnReservation<PositionWorld, TestRock> reservation = ReserveValidRock<PositionWorld>();
                reservation.Set(value);
                AssertFails<PositionWorld, TestRock, PositionComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_InvalidRotation_FailsValidation()
        {
            RotationComponent[] invalid =
            [
                default,
                new() { W = 2 },
                new() { X = 1, Y = 1 },
                new() { X = float.NaN, W = 1 },
                new() { Y = float.PositiveInfinity, W = 1 },
            ];
            foreach (RotationComponent value in invalid)
            {
                using OffPathWorld.Scope<RotationWorld> world = OffPathWorld.Create<RotationWorld>();
                SpawnReservation<RotationWorld, TestRock> reservation = ReserveValidRock<RotationWorld>();
                reservation.Set(value);
                AssertFails<RotationWorld, TestRock, RotationComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_NonFiniteLinearVelocity_FailsValidation()
        {
            LinearVelocityComponent[] invalid =
            [
                new() { X = float.NaN },
                new() { Y = float.PositiveInfinity },
                new() { Z = float.NegativeInfinity },
            ];
            foreach (LinearVelocityComponent value in invalid)
            {
                using OffPathWorld.Scope<LinearWorld> world = OffPathWorld.Create<LinearWorld>();
                SpawnReservation<LinearWorld, TestShip> reservation = ReserveValidShip<LinearWorld>();
                reservation.Set(value);
                AssertFails<LinearWorld, TestShip, LinearVelocityComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_NonFiniteAngularVelocity_FailsValidation()
        {
            AngularVelocityComponent[] invalid =
            [
                new() { X = float.NaN },
                new() { Y = float.PositiveInfinity },
                new() { Z = float.NegativeInfinity },
            ];
            foreach (AngularVelocityComponent value in invalid)
            {
                using OffPathWorld.Scope<AngularWorld> world = OffPathWorld.Create<AngularWorld>();
                SpawnReservation<AngularWorld, TestShip> reservation = ReserveValidShip<AngularWorld>();
                reservation.Set(value);
                AssertFails<AngularWorld, TestShip, AngularVelocityComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_InvalidMass_FailsValidation()
        {
            foreach (double kilograms in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e46, 1e-40 })
            {
                using OffPathWorld.Scope<MassWorld> world = OffPathWorld.Create<MassWorld>();
                SpawnReservation<MassWorld, TestShip> reservation = ReserveValidShip<MassWorld>();
                reservation.Set(new MassComponent { Kilograms = kilograms });
                AssertFails<MassWorld, TestShip, MassComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_InvalidInertia_FailsValidation()
        {
            InertiaComponent[] invalid =
            [
                new() { X = 0, Y = 1, Z = 1 },
                new() { X = 1, Y = -1, Z = 1 },
                new() { X = 1, Y = 1, Z = float.NaN },
                new() { X = float.PositiveInfinity, Y = 1, Z = 1 },
                new() { X = 1e-40f, Y = 1, Z = 1 },
            ];
            foreach (InertiaComponent value in invalid)
            {
                using OffPathWorld.Scope<InertiaWorld> world = OffPathWorld.Create<InertiaWorld>();
                SpawnReservation<InertiaWorld, TestShip> reservation = ReserveValidShip<InertiaWorld>();
                reservation.Set(value);
                AssertFails<InertiaWorld, TestShip, InertiaComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_InvalidDrag_FailsValidation()
        {
            DragComponent[] invalid =
            [
                new() { LinearX = -0.1f },
                new() { LinearY = -0.1f },
                new() { LinearZ = -0.1f },
                new() { AngularX = -0.1f },
                new() { AngularY = -0.1f },
                new() { AngularZ = -0.1f },
                new() { LinearX = float.NaN },
                new() { AngularX = float.PositiveInfinity },
            ];
            foreach (DragComponent value in invalid)
            {
                using OffPathWorld.Scope<DragWorld> world = OffPathWorld.Create<DragWorld>();
                SpawnReservation<DragWorld, TestShip> reservation = ReserveValidShip<DragWorld>();
                reservation.Set(value);
                AssertFails<DragWorld, TestShip, DragComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_NonFiniteWrench_FailsValidation()
        {
            WrenchComponent[] invalid =
            [
                new() { ForceX = float.NaN },
                new() { ForceY = float.PositiveInfinity },
                new() { TorqueY = float.NegativeInfinity },
            ];
            foreach (WrenchComponent value in invalid)
            {
                using OffPathWorld.Scope<WrenchWorld> world = OffPathWorld.Create<WrenchWorld>();
                SpawnReservation<WrenchWorld, TestShip> reservation = ReserveValidShip<WrenchWorld>();
                reservation.Set(value);
                AssertFails<WrenchWorld, TestShip, WrenchComponent>(reservation);
            }
        }

        [TestMethod]
        public void Commit_NonPositiveShapeId_FailsValidation()
        {
            foreach (int id in new[] { 0, -1 })
            {
                using OffPathWorld.Scope<ShapeWorld> world = OffPathWorld.Create<ShapeWorld>();
                SpawnReservation<ShapeWorld, TestRock> reservation = ReserveValidRock<ShapeWorld>();
                reservation.Set(new ShapeComponent { Id = id });
                AssertFails<ShapeWorld, TestRock, ShapeComponent>(reservation);
            }
        }

        private readonly struct DefaultShipWorld : IWorld;

        private readonly struct ValidShipWorld : IWorld;

        private readonly struct PositionWorld : IWorld;

        private readonly struct RotationWorld : IWorld;

        private readonly struct LinearWorld : IWorld;

        private readonly struct AngularWorld : IWorld;

        private readonly struct MassWorld : IWorld;

        private readonly struct InertiaWorld : IWorld;

        private readonly struct DragWorld : IWorld;

        private readonly struct WrenchWorld : IWorld;

        private readonly struct ShapeWorld : IWorld;
    }

    [TestClass]
    public class Particles
    {
        [TestMethod]
        public void Commit_DefaultParticleWithoutMass_FailsValidation()
        {
            using OffPathWorld.Scope<DefaultParticleWorld> world = OffPathWorld.Create<DefaultParticleWorld>();
            SpawnReservation<DefaultParticleWorld, TestBullet> reservation = Ecs.Spawn<DefaultParticleWorld, TestBullet>();

            AssertFails<DefaultParticleWorld, TestBullet, MassComponent>(reservation);
        }

        [TestMethod]
        public void Commit_ValidParticleWithMassOnly_Succeeds()
        {
            using WorldLifetime<ValidParticleWorld> world = Ecs.CreateWorld<ValidParticleWorld>();
            Entity<ValidParticleWorld, TestBullet> bullet = ReserveValidBullet<ValidParticleWorld>().Commit();

            Assert.IsTrue(bullet.IsAlive);
        }

        [TestMethod]
        public void Commit_InvalidParticleProperties_FailsValidation()
        {
            ParticleComponent[] invalid =
            [
                new() { Radius = -0.1f },
                new() { Radius = float.NaN },
                new() { Radius = float.PositiveInfinity },
                new() { Restitution = -0.1f },
                new() { Restitution = 1.1f },
                new() { Restitution = float.NaN },
                new() { Friction = -0.1f },
                new() { Friction = float.NaN },
                new() { Friction = float.PositiveInfinity },
            ];
            foreach (ParticleComponent value in invalid)
            {
                using OffPathWorld.Scope<ParticlePropsWorld> world = OffPathWorld.Create<ParticlePropsWorld>();
                SpawnReservation<ParticlePropsWorld, TestBullet> reservation = ReserveValidBullet<ParticlePropsWorld>();
                reservation.Set(value);
                AssertFails<ParticlePropsWorld, TestBullet, ParticleComponent>(reservation);
            }
        }

        [TestMethod]
        public void Replay_BufferedSpawnWithValidValues_SpawnsAliveParticle()
        {
            using WorldLifetime<BufferedParticleWorld> world = Ecs.CreateWorld<BufferedParticleWorld>();
            BufferedSpawn<BufferedParticleWorld, TestBullet> spawn = Ecs.SpawnBuffered<BufferedParticleWorld, TestBullet>();
            spawn.Set(new MassComponent { Kilograms = 2 });
            spawn.Set(new ParticleComponent { Radius = 0.5f, Restitution = 0.25f, Friction = 0.1f });
            spawn.Commit(out PendingEntity<BufferedParticleWorld, TestBullet> pending);

            Ecs.Replay<BufferedParticleWorld>();

            Entity<BufferedParticleWorld, TestBullet> bullet = pending.Resolve();
            Assert.IsTrue(bullet.IsAlive);
            Assert.AreEqual(2, bullet.Read<MassComponent>().Kilograms);
        }

        [TestMethod]
        public void Replay_BufferedSpawnWithInvalidMass_ThrowsAndLeavesPendingUnresolved()
        {
            using OffPathWorld.Scope<InvalidBufferedParticleWorld> world = OffPathWorld.Create<InvalidBufferedParticleWorld>();
            BufferedSpawn<InvalidBufferedParticleWorld, TestBullet> spawn = Ecs.SpawnBuffered<InvalidBufferedParticleWorld, TestBullet>();
            spawn.Set(new MassComponent { Kilograms = double.PositiveInfinity });
            spawn.Commit(out PendingEntity<InvalidBufferedParticleWorld, TestBullet> pending);

            SpawnValidationException failure = Assert.ThrowsExactly<SpawnValidationException>(Ecs.Replay<InvalidBufferedParticleWorld>);

            Assert.AreEqual(typeof(MassComponent), failure.Failures.Single().Owner);
            Assert.ThrowsExactly<InvalidOperationException>(() => pending.Resolve());
        }

        private readonly struct DefaultParticleWorld : IWorld;

        private readonly struct ValidParticleWorld : IWorld;

        private readonly struct ParticlePropsWorld : IWorld;

        private readonly struct BufferedParticleWorld : IWorld;

        private readonly struct InvalidBufferedParticleWorld : IWorld;
    }

    private static void AssertFails<TWorld, TArchetype, TComponent>(SpawnReservation<TWorld, TArchetype> reservation)
        where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        Entity<TWorld, TArchetype> handle = reservation.Entity;

        SpawnValidationException failure = CommitExpectingFailure(reservation);

        Assert.IsFalse(handle.IsAlive);
        Assert.AreEqual(typeof(TComponent), failure.Failures.Single().Owner);
    }

    private static SpawnValidationException CommitExpectingFailure<TWorld, TArchetype>(SpawnReservation<TWorld, TArchetype> reservation)
        where TWorld : struct, IWorld where TArchetype : struct, IArchetype
    {
        try
        {
            reservation.Commit();
        }
        catch (SpawnValidationException failure)
        {
            return failure;
        }

        Assert.Fail($"Expected {nameof(SpawnValidationException)}.");
        return null!;
    }
}
