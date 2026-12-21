using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>A columnar component's hooks receive its own read-only view of the entity's columns.</summary>
[TestClass]
public sealed class ColumnarSpawnHooksTest
{
    [TestMethod]
    public void Commit_ColumnarValidatorReadsTheWrittenColumns_ReportsTheValueItSaw()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ColumnarFailureWorld>();

        var failure = Assert.ThrowsExactly<SpawnValidationException>(() =>
        {
            using var reservation = global::StarEcs.Ecs.Spawn<ColumnarFailureWorld, HookedArchetype>();
            Hooked.WriteValid(reservation);
            reservation.Set(new CheckedBody { Mass = -2 });
            reservation.Commit();
        });

        Assert.AreEqual(typeof(CheckedBody), failure.Failures.Single().Owner);
        StringAssert.Contains(failure.Failures.Single().Message, "Mass -2 must be positive.");
    }

    [TestMethod]
    public void Commit_ColumnarOnSpawned_ReceivesTheLiveEntity()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ColumnarSpawnedWorld>();
        Entity<ColumnarSpawnedWorld> seen = default;
        using var reservation = global::StarEcs.Ecs.Spawn<ColumnarSpawnedWorld, HookedArchetype>();
        Hooked.WriteValid(reservation);
        reservation.Set(new CheckedBody { Mass = 2, Spawned = (SpawnedAction<ColumnarSpawnedWorld>)(entity => seen = entity) });

        Entity<ColumnarSpawnedWorld> spawned = reservation.Commit();

        Assert.AreEqual(spawned, seen);
    }

    [TestMethod]
    public void Replay_StagedColumnarValue_ReachesTheValidatorAndTheColumns()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ColumnarReplayWorld>();
        PendingEntity<ColumnarReplayWorld, HookedArchetype> pending;
        using (var spawn = global::StarEcs.Ecs.SpawnBuffered<ColumnarReplayWorld, HookedArchetype>())
        {
            spawn.Set(new CheckedBody { Mass = 4 });
            spawn.Set(new HookPayload { Value = 1 });
            spawn.Commit(out pending);
        }

        global::StarEcs.Ecs.Replay<ColumnarReplayWorld>();

        Assert.AreEqual(4, pending.Resolve().Read<CheckedBody>().Mass);
    }

    private readonly struct ColumnarFailureWorld : IWorld;

    private readonly struct ColumnarSpawnedWorld : IWorld;

    private readonly struct ColumnarReplayWorld : IWorld;
}
