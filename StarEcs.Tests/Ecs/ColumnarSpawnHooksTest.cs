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

        var failure = Assert.ThrowsExactly<SpawnValidationException>(CommitNegativeMass);

        Assert.AreEqual(typeof(CheckedBody), failure.Failures.Single().Owner);
        Assert.Contains("Mass -2 must be positive.", failure.Failures.Single().Message);

        static void CommitNegativeMass()
        {
            var reservation = global::StarEcs.Ecs.Spawn<ColumnarFailureWorld, HookedArchetype>();
            Hooked.WriteValid(reservation);
            reservation.Set(new CheckedBody { Mass = -2 });
            reservation.Commit();
        }
    }

    [TestMethod]
    public void Commit_ColumnarOnSpawned_ReceivesTheLiveEntity()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ColumnarSpawnedWorld>();
        Entity<ColumnarSpawnedWorld> seen = default;
        var reservation = global::StarEcs.Ecs.Spawn<ColumnarSpawnedWorld, HookedArchetype>();
        Hooked.WriteValid(reservation);
        reservation.Set(new CheckedBody { Mass = 2, Spawned = (SpawnedAction<ColumnarSpawnedWorld>)(entity => seen = entity) });

        Entity<ColumnarSpawnedWorld> spawned = reservation.Commit();

        Assert.AreEqual(spawned, seen);
    }

    private readonly struct ColumnarFailureWorld : IWorld;

    private readonly struct ColumnarSpawnedWorld : IWorld;
}
