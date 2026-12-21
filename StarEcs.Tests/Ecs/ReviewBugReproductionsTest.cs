using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.Scheduling;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class ReviewBugReproductionsTest
{
    [TestMethod]
    public void Get_ViaConstrainedIEntityOnTypedHandleLackingComponent_ThrowsInvalidOperationException()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConstrainedGetWorld>();
        var wall = global::StarEcs.Ecs.Spawn<ConstrainedGetWorld, GameWall>().Commit();

        Assert.ThrowsExactly<InvalidOperationException>(() => ReadRef<Entity<ConstrainedGetWorld, GameWall>, GameHealth>(wall));
    }

    [TestMethod]
    public void Find_OutOfRangeArchetypeIdInMultiWorldTable_ReturnsNullInsteadOfWrappingToNextWorld()
    {
        ArchetypeTable<DummyMember, int[]>.Attach(worldId: 1, archetypeId: 0, worldCount: 2, archetypeCount: 2, [42]);

        int[]? found = ArchetypeTable<DummyMember, int[]>.Find(worldId: 0, archetypeId: 2);

        Assert.IsNull(found);
    }

    [TestMethod]
    public void LaneMask_PieceShorterThanVector256Count_ThrowsArgumentOutOfRangeException() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new QueryBatch([0b1111UL], firstSlot: 0, length: 4, isFull: false).LaneMask<float>(0));

    [TestMethod]
    public void ImplicitWideningAndNarrowing_DefaultTypedHandleWithNonZeroIds_PreservesCanonicalDefaultEquality()
    {
        Assert.IsGreaterThan(0, ArchetypeId<GameWall>.Get());
        Entity<DefaultWideningWorld, GameWall> typedNone = default;
        Entity<DefaultWideningWorld> worldNone = typedNone;
        Entity plainNone = typedNone;

        Assert.IsTrue(worldNone.IsNone);
        Assert.AreEqual(default(Entity<DefaultWideningWorld>), worldNone);
        Assert.IsTrue(plainNone.IsNone);
        Assert.AreEqual(default(Entity), plainNone);
    }

    [TestMethod]
    public void GetEntity_UnmatchedDeadSlotAtNonZeroIndex_EqualsDefaultHandle()
    {
        var batch = global::StarEcs.GeneratedQuery.CreateBatch<BatchDeadSlotWorld, GameShip>(new QueryBatch([0b01UL], firstSlot: 0, length: 2, isFull: false), [1u, 0u]);

        var deadHandle = batch.GetEntity(1);

        Assert.IsTrue(deadHandle.IsNone);
        Assert.AreEqual(default(Entity<BatchDeadSlotWorld, GameShip>), deadHandle);
    }

    [TestMethod]
    public void IsAlive_DefaultTypedHandleWhenWorldIsInactive_ReturnsFalseLikeWorldAndPlainHandles()
    {
        Assert.IsFalse(default(Entity).IsAlive);
        Assert.IsFalse(default(Entity<InactiveDefaultWorld>).IsAlive);
        Assert.IsFalse(default(Entity<InactiveDefaultWorld, GameShip>).IsAlive);
    }

    [TestMethod]
    public void Dispose_InFlightJobRecordsBufferedSpawnWhileDraining_ThrowsForPendingCommands()
    {
        using var world = OffPathWorld.Create<DrainBufferWorld>();
        var jobs = WorldState<DrainBufferWorld>.Jobs;
        var stateField = typeof(JobGroup).GetField("_state", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using var workerEntered = new ManualResetEventSlim();
        using var allowWorkerToRecord = new ManualResetEventSlim();

        Scheduler.ScheduleRange(jobs, new CallbackRangeJob((start, _) =>
        {
            if (start == 1)
            {
                workerEntered.Set();
                allowWorkerToRecord.Wait(TimeSpan.FromSeconds(10));
                global::StarEcs.Ecs.SpawnBuffered<DrainBufferWorld, PlainArchetype>().Commit();
            }
        }), 0, 2, JobWeightHint.Huge);

        Assert.IsTrue(workerEntered.Wait(TimeSpan.FromSeconds(10)));

        var releaser = Task.Run(() =>
        {
            SpinWait.SpinUntil(() => (int)stateField.GetValue(jobs)! < 0, TimeSpan.FromSeconds(10));
            allowWorkerToRecord.Set();
        });

        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(world.Lifetime.Dispose);
        }
        finally
        {
            allowWorkerToRecord.Set();
            releaser.GetAwaiter().GetResult();
        }
    }

    [TestMethod]
    public void Create_ClassWithUpdatesInMethodButMissingIsManager_ThrowsInvalidOperationException()
    {
        Assembly[] assemblies = SchemaAssemblies.Load("""
            [IsStage] public sealed class S;
            public sealed class ForgottenAttrManager
            {
                public ForgottenAttrManager(ManagerBag b) { }
                [UpdatesIn(typeof(S))] private void Tick(UpdateContext c) { }
            }
            """);
        var discovered = UpdateRuntime.Discover(assemblies);
        var stageType = assemblies[0].GetType("S", throwOnError: true)!;

        Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            using var runtime = UpdateRuntime.CreateFromTypes(discovered.Stages, discovered.Managers, new UpdatesRules(stageType));
        });
    }

    [TestMethod]
    public void GetAllTypesImplementingIn_AssemblyWithOpenGenericClass_ExcludesUninstantiableOpenGenericType()
    {
        List<IDummyPlugin> instances = TypeHelper.InstantiateAllTypes<IDummyPlugin>(TypeHelper.GetAllTypesImplementingIn<IDummyPlugin>([typeof(ReviewBugReproductionsTest).Assembly]));

        Assert.IsEmpty(instances);
    }

    [TestMethod]
    public void HasAndGet_StaleHandlesAfterWorldDisposal_ThrowWorldNotActiveInsteadOfReturningFalseOrMissingComponent()
    {
        Entity<DisposedWorld, GameShip> ship;
        Entity<DisposedWorld> worldShip;
        using (var world = global::StarEcs.Ecs.CreateWorld<DisposedWorld>())
        {
            ship = global::StarEcs.Ecs.Spawn<DisposedWorld, GameShip>().Commit();
            worldShip = ship;
        }

        var getFailure = Assert.ThrowsExactly<InvalidOperationException>(() => _ = worldShip.Get<GameHealth>());
        StringAssert.Contains(getFailure.Message, "not active");
        Assert.ThrowsExactly<InvalidOperationException>(() => ship.Has<GameHealth>());
    }

    [TestMethod]
    public void UpdatesRules_SameBaseStageConstructedTwice_ReusesProfilerNameInsteadOfConsumingNewSlot()
    {
        var first = new UpdatesRules(typeof(SampleStage));
        var second = new UpdatesRules(typeof(SampleStage));

        Assert.AreEqual(first.ProfilerName, second.ProfilerName);
    }

    [TestClass]
    [DoNotParallelize]
    public sealed class NameCapacityReproTest
    {
        [TestMethod]
        public void UpdateTick_ConstructorFailsMidStageWhenNameTableFills_FreesAlreadyAllocatedGcHandles()
        {
            FieldInfo nameCountField = typeof(SchedulerProfiler).GetField("s_nameCount", BindingFlags.NonPublic | BindingFlags.Static)!;
            FieldInfo namesField = typeof(SchedulerProfiler).GetField("s_names", BindingFlags.NonPublic | BindingFlags.Static)!;
            FieldInfo bucketsField = typeof(SchedulerProfiler).GetField("s_nameBuckets", BindingFlags.NonPublic | BindingFlags.Static)!;
            int savedNameCount = (int)nameCountField.GetValue(null)!;
            string?[] names = (string?[])namesField.GetValue(null)!;
            Array buckets = (Array)bucketsField.GetValue(null)!;
            Type bucketType = buckets.GetType().GetElementType()!;
            FieldInfo bucketNameField = bucketType.GetField("Name", BindingFlags.NonPublic | BindingFlags.Instance)!;
            object emptyBucket = Activator.CreateInstance(bucketType)!;
            var plan = new StagePlan([typeof(CapacityReproStage)], [0, 1, 1], [[1], [2], []]);

            WeakReference weak;
            nameCountField.SetValue(null, SchedulerProfiler.NameCapacity - 2);
            try
            {
                weak = ConstructFailingUpdateTickAndReturnWeakTarget(plan);
            }
            finally
            {
                ClearTemporaryBucket(buckets, bucketNameField, emptyBucket, names[SchedulerProfiler.NameCapacity - 2]);
                ClearTemporaryBucket(buckets, bucketNameField, emptyBucket, names[SchedulerProfiler.NameCapacity - 1]);
                Volatile.Write(ref names[SchedulerProfiler.NameCapacity - 2], null);
                Volatile.Write(ref names[SchedulerProfiler.NameCapacity - 1], null);
                nameCountField.SetValue(null, savedNameCount);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.IsFalse(weak.IsAlive, "Leaked GCHandle kept UpdateMethod and its target alive.");
        }

        private static void ClearTemporaryBucket(Array buckets, FieldInfo bucketNameField, object emptyBucket, string? name)
        {
            if (name is null) return;
            int mask = buckets.Length - 1;
            int start = name.GetHashCode(StringComparison.Ordinal) & mask;
            for (int probe = 0; probe < buckets.Length; probe++)
            {
                int slot = (start + probe) & mask;
                object bucket = buckets.GetValue(slot)!;
                string? candidate = (string?)bucketNameField.GetValue(bucket);
                if (candidate is null) return;
                if (string.Equals(candidate, name, StringComparison.Ordinal))
                {
                    buckets.SetValue(emptyBucket, slot);
                    return;
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference ConstructFailingUpdateTickAndReturnWeakTarget(StagePlan plan)
        {
            var tracker = new object();
            Action<UpdateContext> first = _ => GC.KeepAlive(tracker);
            Action<UpdateContext> second = _ => GC.KeepAlive(tracker);
            Action<UpdateContext>[][] callbacks = [[first, second]];
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = new UpdateTick(plan, callbacks, default));
            return new WeakReference(tracker);
        }

        private sealed class CapacityReproStage;
    }

    private sealed class SampleStage;

    private static bool ReadRef<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct =>
        Unsafe.IsNullRef(ref entity.Get<TComponent>());

    private struct DummyMember;

    private readonly struct CallbackRangeJob(Action<int, int> callback) : IRangeJob
    {
        public void ExecuteRange(int start, int end) => callback(start, end);
    }

    public interface IDummyPlugin;

    public sealed class OpenGenericPlugin<T> : IDummyPlugin;

    private readonly struct ConstrainedGetWorld : IWorld;

    private readonly struct DefaultWideningWorld : IWorld;

    private readonly struct BatchDeadSlotWorld : IWorld;

    private readonly struct InactiveDefaultWorld : IWorld;

    private readonly struct DrainBufferWorld : IWorld;

    private readonly struct DisposedWorld : IWorld;
}
