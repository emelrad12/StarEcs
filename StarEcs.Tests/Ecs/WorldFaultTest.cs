using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>A world faulted by a fatal error: every checked operation throws naming the error, and disposal releases it quietly. Each test uses its own world.</summary>
[TestClass]
public sealed class WorldFaultTest
{
    [TestMethod]
    public void CheckedOperations_AfterADestructorThrew_ThrowNamingTheFirstError()
    {
        var world = global::StarEcs.Ecs.CreateWorld<OperationsWorld>();
        var survivor = global::StarEcs.Ecs.Spawn<OperationsWorld, PlainArchetype>().Commit();
        var failure = Fault<OperationsWorld>();

        AssertFaulted(failure, () => global::StarEcs.Ecs.Spawn<OperationsWorld, PlainArchetype>().Commit());
        AssertFaulted(failure, () => survivor.IsAlive);
        AssertFaulted(failure, () => global::StarEcs.Ecs.CreateBuffer<OperationsWorld>());
        AssertFaulted(failure, global::StarEcs.Ecs.Replay<OperationsWorld>);
        AssertFaulted(failure, () => global::StarEcs.Ecs.Destroy(survivor));
        AssertFaulted(failure, () => global::StarEcs.Ecs.SpawnBuffered<OperationsWorld, PlainArchetype>().Commit());
        world.Dispose();
    }

    [TestMethod]
    public void Dispose_FaultedWorldWithAnOpenReservationAndBufferedCommands_ReleasesWithoutThrowing()
    {
        var world = global::StarEcs.Ecs.CreateWorld<ReleasedWorld>();
        var target = global::StarEcs.Ecs.Spawn<ReleasedWorld, PlainArchetype>().Commit();
        global::StarEcs.Ecs.DestroyBuffered(target);
        var reservation = global::StarEcs.Ecs.Spawn<ReleasedWorld, PlainArchetype>();
        Fault<ReleasedWorld>();

        reservation.Dispose();
        world.Dispose();

        using var recreated = global::StarEcs.Ecs.CreateWorld<ReleasedWorld>();
        Assert.AreEqual(0, ArchetypeState<ReleasedWorld, PlainArchetype>.ActiveCount);
        Assert.IsTrue(global::StarEcs.Ecs.Spawn<ReleasedWorld, PlainArchetype>().Commit().IsAlive);
    }

    [TestMethod]
    public void Dispose_OpenBufferedSpawnOnAFaultedWorld_DoesNothing()
    {
        var world = global::StarEcs.Ecs.CreateWorld<BufferedWorld>();
        var spawn = global::StarEcs.Ecs.SpawnBuffered<BufferedWorld, PlainArchetype>();
        Fault<BufferedWorld>();

        spawn.Dispose();

        world.Dispose();
    }

    /// <summary>Faults the world by destroying an entity whose destructor throws, and returns the exception.</summary>
    private static DestructorFailure Fault<TWorld>() where TWorld : struct, IWorld
    {
        var failing = Destructors.Spawn(Destructors.ThrowOnce<TWorld>());
        return Assert.ThrowsExactly<DestructorFailure>(() => global::StarEcs.Ecs.Destroy(failing));
    }

    private static void AssertFaulted(Exception failure, Action operation)
    {
        var thrown = Assert.ThrowsExactly<InvalidOperationException>(operation);
        Assert.AreSame(failure, thrown.InnerException);
        StringAssert.Contains(thrown.Message, "is faulted");
    }

    private static void AssertFaulted(Exception failure, Func<object?> operation) => AssertFaulted(failure, () => { operation(); });

    private readonly struct OperationsWorld : IWorld;

    private readonly struct ReleasedWorld : IWorld;

    private readonly struct BufferedWorld : IWorld;
}
