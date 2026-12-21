using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Validators and <c>OnSpawned</c> hooks of components and archetypes, on direct commits and on replays. Each test uses its own world.</summary>
[TestClass]
public sealed class SpawnHooksTest
{
    [TestClass]
    public sealed class Validate
    {
        [TestMethod]
        public void Commit_EveryValidatorPasses_ReturnsALiveEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<PassingWorld>();

            Assert.IsTrue(Hooked.Spawn<PassingWorld>().IsAlive);
        }

        [TestMethod]
        public void Commit_SeveralValidatorsFail_AbortsAndThrowsListingEachFailure()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FailingWorld>();

            var failure = Assert.ThrowsExactly<SpawnValidationException>(CommitInvalid);

            CollectionAssert.AreEquivalent(new[] { typeof(CheckedValue), typeof(CheckedBody), typeof(HookedArchetype) }, failure.Failures.Select(item => item.Owner).ToArray());
            Assert.IsTrue(failure.Failures.All(item => item.Archetype == typeof(HookedArchetype)));
            StringAssert.Contains(failure.Message, "Value must not be negative.");
            Assert.AreEqual(0, ArchetypeState<FailingWorld, HookedArchetype>.ActiveCount);
            Assert.AreEqual(0, ArchetypeState<FailingWorld, HookedArchetype>.OpenReservations);
            Assert.IsTrue(Hooked.Spawn<FailingWorld>().IsAlive);
        }

        [TestMethod]
        public void Commit_FailedValidation_FreesTheSlotWithTheNextGeneration()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FreedWorld>();
            Entity<FreedWorld, HookedArchetype> rejected = default;
            Assert.ThrowsExactly<SpawnValidationException>(() =>
            {
                using var reservation = global::StarEcs.Ecs.Spawn<FreedWorld, HookedArchetype>();
                rejected = reservation.Entity;
                reservation.Commit();
            });

            var next = Hooked.Spawn<FreedWorld>();

            Assert.AreEqual(rejected.Slot, next.Slot);
            Assert.AreEqual(rejected.Generation + 1, next.Generation);
        }

        [TestMethod]
        public void Validate_ReadOnlyEntity_SeesTheWrittenValuesAndTags()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ViewWorld>();
            string? name = null;
            var hasPayload = false;
            var tagged = false;
            using var reservation = global::StarEcs.Ecs.Spawn<ViewWorld, HookedArchetype>();
            Hooked.WriteValid(reservation, payload: 3);
            reservation.Get<HookPayload>().Name = "written";
            reservation.SetTag<HookTag>();
            reservation.Get<CheckedValue>().Validate = (ValidateAction<ViewWorld>)((entity, _) =>
            {
                name = entity.Read<HookPayload>().Name;
                hasPayload = entity.Has<HookPayload>();
                tagged = entity.HasTag<HookTag>();
            });

            reservation.Commit();

            Assert.AreEqual("written", name);
            Assert.IsTrue(hasPayload);
            Assert.IsTrue(tagged);
        }

        [TestMethod]
        public void Commit_ValidatorThrows_PropagatesWithTheReservationOpenUntilItIsDisposed()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ThrowingValidatorWorld>();
            var openDuringUnwind = -1;

            Assert.ThrowsExactly<HookFailure>(() =>
            {
                using var reservation = global::StarEcs.Ecs.Spawn<ThrowingValidatorWorld, HookedArchetype>();
                Hooked.WriteValid(reservation);
                reservation.Get<CheckedValue>().Validate = (ValidateAction<ThrowingValidatorWorld>)((_, _) => throw new HookFailure());
                try
                {
                    reservation.Commit();
                }
                finally
                {
                    openDuringUnwind = ArchetypeState<ThrowingValidatorWorld, HookedArchetype>.OpenReservations;
                }
            });

            Assert.AreEqual(1, openDuringUnwind);
            Assert.AreEqual(0, ArchetypeState<ThrowingValidatorWorld, HookedArchetype>.OpenReservations);
            Assert.IsTrue(Hooked.Spawn<ThrowingValidatorWorld>().IsAlive);
        }

        [TestMethod]
        public void Validate_DirectSpawnInItsWorld_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GuardedValidatorWorld>();
            Exception? attempt = null;
            using var reservation = global::StarEcs.Ecs.Spawn<GuardedValidatorWorld, HookedArchetype>();
            Hooked.WriteValid(reservation);
            reservation.Get<CheckedValue>().Validate = (ValidateAction<GuardedValidatorWorld>)((_, _) =>
            {
                try { global::StarEcs.Ecs.Spawn<GuardedValidatorWorld, PlainArchetype>().Commit(); }
                catch (Exception exception) { attempt = exception; }
            });

            reservation.Commit();

            Assert.IsInstanceOfType<InvalidOperationException>(attempt);
            Assert.IsTrue(global::StarEcs.Ecs.Spawn<GuardedValidatorWorld, PlainArchetype>().Commit().IsAlive);
        }

        [TestMethod]
        public void Fail_DefaultContext_Throws() => Assert.ThrowsExactly<InvalidOperationException>(() => default(ValidationContext).Fail("problem"));

        private static void CommitInvalid()
        {
            using var reservation = global::StarEcs.Ecs.Spawn<FailingWorld, HookedArchetype>();
            reservation.Set(new CheckedValue { Value = -1 });
            reservation.SetTag<HookTag>();
            reservation.Commit();
        }

        private readonly struct PassingWorld : IWorld;

        private readonly struct FailingWorld : IWorld;

        private readonly struct FreedWorld : IWorld;

        private readonly struct ViewWorld : IWorld;

        private readonly struct ThrowingValidatorWorld : IWorld;

        private readonly struct GuardedValidatorWorld : IWorld;
    }

    [TestClass]
    public sealed class OnSpawned
    {
        [TestMethod]
        public void Commit_ValidEntity_RunsEveryHookOnceWithTheLiveEntityAfterValidation()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RunWorld>();
            var calls = new List<string>();
            using var reservation = global::StarEcs.Ecs.Spawn<RunWorld, HookedArchetype>();
            Hooked.WriteValid(reservation);
            reservation.Get<CheckedValue>().Validate = (ValidateAction<RunWorld>)((_, _) => calls.Add("validate"));
            reservation.Get<CheckedValue>().Spawned = (SpawnedAction<RunWorld>)(entity => calls.Add($"component {entity.IsAlive}"));
            reservation.Set(new CheckedBody { Mass = 1, Spawned = (SpawnedAction<RunWorld>)(entity => calls.Add($"columnar {entity.IsAlive}")) });
            reservation.Get<ArchetypeHooks>().Spawned = (SpawnedAction<RunWorld>)(entity => calls.Add($"archetype {entity.IsAlive}"));

            var spawned = reservation.Commit();

            Assert.AreEqual("validate", calls[0]);
            CollectionAssert.AreEquivalent(new[] { "component True", "columnar True", "archetype True" }, calls.Skip(1).ToArray());
            Assert.IsTrue(spawned.IsAlive);
        }

        [TestMethod]
        public void Commit_OnSpawnedThrows_FaultsTheWorldAndPropagates()
        {
            var world = global::StarEcs.Ecs.CreateWorld<FaultingWorld>();
            var thrown = new HookFailure();

            var failure = Assert.ThrowsExactly<HookFailure>(() =>
            {
                using var reservation = global::StarEcs.Ecs.Spawn<FaultingWorld, HookedArchetype>();
                Hooked.WriteValid(reservation);
                reservation.Get<ArchetypeHooks>().Spawned = (SpawnedAction<FaultingWorld>)(_ => throw thrown);
                reservation.Commit();
            });

            Assert.AreSame(thrown, failure);
            Assert.AreEqual(1, ArchetypeState<FaultingWorld, HookedArchetype>.ActiveCount);
            var faulted = Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<FaultingWorld, PlainArchetype>().Commit());
            Assert.AreSame(thrown, faulted.InnerException);
            world.Dispose();
        }

        [TestMethod]
        public void OnSpawned_DirectDestroyInItsWorld_ThrowsWhileRecordingIntoABufferWorks()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GuardedHookWorld>();
            Exception? direct = null;
            using var reservation = global::StarEcs.Ecs.Spawn<GuardedHookWorld, HookedArchetype>();
            Hooked.WriteValid(reservation);
            reservation.Get<CheckedValue>().Spawned = (SpawnedAction<GuardedHookWorld>)(entity =>
            {
                try { global::StarEcs.Ecs.Destroy(entity); }
                catch (Exception exception) { direct = exception; }
                global::StarEcs.Ecs.DestroyBuffered(entity);
            });

            var spawned = reservation.Commit();
            var aliveBeforeReplay = spawned.IsAlive;
            global::StarEcs.Ecs.Replay<GuardedHookWorld>();

            Assert.IsInstanceOfType<InvalidOperationException>(direct);
            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(spawned.IsAlive);
        }

        [TestMethod]
        public void OnSpawned_DisposeItsWorld_ThrowsAndLeavesTheWorldUsableAndDisposable()
        {
            var world = global::StarEcs.Ecs.CreateWorld<DisposingHookWorld>();
            Exception? disposal = null;
            using (var reservation = global::StarEcs.Ecs.Spawn<DisposingHookWorld, HookedArchetype>())
            {
                Hooked.WriteValid(reservation);
                reservation.Get<CheckedValue>().Spawned = (SpawnedAction<DisposingHookWorld>)(_ =>
                {
                    try { world.Dispose(); }
                    catch (Exception exception) { disposal = exception; }
                });
                reservation.Commit();
            }

            Assert.IsInstanceOfType<InvalidOperationException>(disposal);
            Assert.IsTrue(global::StarEcs.Ecs.Spawn<DisposingHookWorld, PlainArchetype>().Commit().IsAlive);
            world.Dispose();
        }

        private readonly struct RunWorld : IWorld;

        private readonly struct FaultingWorld : IWorld;

        private readonly struct GuardedHookWorld : IWorld;

        private readonly struct DisposingHookWorld : IWorld;
    }

    [TestClass]
    public sealed class Replay
    {
        [TestMethod]
        public void Replay_SpawnsWithHooks_ValidateEachAndRunOnSpawnedInCommandOrderOnceAllAreAlive()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OrderWorld>();
            var calls = new List<(int Payload, int Active)>();
            for (var payload = 1; payload <= 3; payload++)
            {
                var recorded = payload;
                using var spawn = global::StarEcs.Ecs.SpawnBuffered<OrderWorld, HookedArchetype>();
                spawn.Set(new CheckedBody { Mass = 1 });
                spawn.Set(new HookPayload { Value = payload });
                spawn.Set(new CheckedValue
                {
                    Spawned = (SpawnedAction<OrderWorld>)(_ => calls.Add((recorded, ArchetypeState<OrderWorld, HookedArchetype>.ActiveCount))),
                });
                spawn.Commit();
            }

            global::StarEcs.Ecs.Replay<OrderWorld>();

            CollectionAssert.AreEqual(new[] { (1, 3), (2, 3), (3, 3) }, calls.ToArray());
        }

        [TestMethod]
        public void Replay_SpawnFailsValidation_ThrowsAndFaultsTheWorld()
        {
            var world = global::StarEcs.Ecs.CreateWorld<InvalidReplayWorld>();
            using (var spawn = global::StarEcs.Ecs.SpawnBuffered<InvalidReplayWorld, HookedArchetype>())
            {
                spawn.Set(new HookPayload { Value = 1 });
                spawn.Commit();
            }

            var failure = Assert.ThrowsExactly<SpawnValidationException>(global::StarEcs.Ecs.Replay<InvalidReplayWorld>);

            Assert.AreEqual(typeof(CheckedBody), failure.Failures.Single().Owner);
            var faulted = Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<InvalidReplayWorld, PlainArchetype>().Commit());
            Assert.AreSame(failure, faulted.InnerException);
            world.Dispose();
        }

        [TestMethod]
        public void Replay_ValidatorThrows_FaultsTheWorldWithoutActivatingTheEntityAndPropagates()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ThrowingValidatorReplayWorld>();
            var thrown = new HookFailure();
            using (var spawn = global::StarEcs.Ecs.SpawnBuffered<ThrowingValidatorReplayWorld, HookedArchetype>())
            {
                spawn.Set(new CheckedBody { Mass = 1 });
                spawn.Set(new HookPayload { Value = 1 });
                spawn.Set(new CheckedValue { Validate = (ValidateAction<ThrowingValidatorReplayWorld>)((_, _) => throw thrown) });
                spawn.Commit();
            }

            var failure = Assert.ThrowsExactly<HookFailure>(global::StarEcs.Ecs.Replay<ThrowingValidatorReplayWorld>);

            Assert.AreSame(thrown, failure);
            Assert.AreEqual(0, ArchetypeState<ThrowingValidatorReplayWorld, HookedArchetype>.ActiveCount);
            var faulted = Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<ThrowingValidatorReplayWorld, PlainArchetype>().Commit());
            Assert.AreSame(thrown, faulted.InnerException);
            world.Dispose();
        }

        [TestMethod]
        public void Replay_OnSpawnedThrows_FaultsTheWorldWithTheEntityAliveAndPropagates()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ThrowingSpawnedReplayWorld>();
            var thrown = new HookFailure();
            using (var spawn = global::StarEcs.Ecs.SpawnBuffered<ThrowingSpawnedReplayWorld, HookedArchetype>())
            {
                spawn.Set(new CheckedBody { Mass = 1 });
                spawn.Set(new HookPayload { Value = 1 });
                spawn.Set(new CheckedValue { Spawned = (SpawnedAction<ThrowingSpawnedReplayWorld>)(_ => throw thrown) });
                spawn.Commit();
            }

            var failure = Assert.ThrowsExactly<HookFailure>(global::StarEcs.Ecs.Replay<ThrowingSpawnedReplayWorld>);

            Assert.AreSame(thrown, failure);
            Assert.AreEqual(1, ArchetypeState<ThrowingSpawnedReplayWorld, HookedArchetype>.ActiveCount);
            var faulted = Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<ThrowingSpawnedReplayWorld, PlainArchetype>().Commit());
            Assert.AreSame(thrown, faulted.InnerException);
            world.Dispose();
        }

        private readonly struct OrderWorld : IWorld;

        private readonly struct InvalidReplayWorld : IWorld;

        private readonly struct ThrowingValidatorReplayWorld : IWorld;

        private readonly struct ThrowingSpawnedReplayWorld : IWorld;
    }
}
