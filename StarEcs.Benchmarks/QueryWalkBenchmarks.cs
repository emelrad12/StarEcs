using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using BenchmarkDotNet.Attributes;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

/// <summary>
/// The query walk's cases (entity tags spec P17, C21): dense and sparse unfiltered queries, <c>[IfTag]</c> filters at several pass rates, a two-tag filter and
/// contended tag writes. Every query adds <see cref="WalkStep"/> (1) to <see cref="WalkValue"/> of each entity it visits; setup checks each query visits
/// exactly the entities it should. It runs on its own steady-state job, because the global job measures two single invocations.
/// </summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
public class QueryWalkBenchmarks
{
    private const int Large = 1_000_000;
    private const int Small = 10_000;
    private const int ContendedEntities = 4096;
    private const int ContendedPairs = 500_000;
    private const int HeavyEntities = 25;
    private const int Seed = 20261212;

    private readonly List<IDisposable> _worlds = [];
    private Entity<ContendedWorld, WalkEntity>[] _contended = [];
    private Action<int> _contendedBody = null!;
    private int _setupThreadId;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    private void InitEcs()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(Scheduler.Engine);
    }

    [GlobalSetup(Target = nameof(Dense10k))]
    public void SetupDense10k() { InitEcs(); Populate<DenseSmallWorld>(Small, alive: 1.0, WalkQueries.AddSmallQuery<DenseSmallWorld>); }

    [GlobalSetup(Targets = [nameof(Dense1M), nameof(Dense1MVector8), nameof(Dense1MVector64)])]
    public void SetupDense1M()
    {
        InitEcs();
        Populate<DenseLargeWorld>(Large, alive: 1.0, WalkQueries.AddQuery<DenseLargeWorld>);
        Check<DenseLargeWorld>(WalkQueries.AddVector8Query<DenseLargeWorld>, Large);
        Check<DenseLargeWorld>(WalkQueries.AddVector64Query<DenseLargeWorld>, Large);
    }

    [GlobalSetup(Target = nameof(Alive10Percent))]
    public void SetupAlive10Percent() { InitEcs(); Populate<SparseWorld>(Large, alive: 0.1, WalkQueries.AddQuery<SparseWorld>); }

    [GlobalSetup(Target = nameof(IfTag1Scattered))]
    public void SetupIfTag1Scattered() { InitEcs(); TagFraction<IfTag1ScatteredWorld>(0.01, clustered: false, WalkQueries.AddAMediumQuery<IfTag1ScatteredWorld>); }

    [GlobalSetup(Target = nameof(IfTag1Clustered))]
    public void SetupIfTag1Clustered() { InitEcs(); TagFraction<IfTag1ClusteredWorld>(0.01, clustered: true, WalkQueries.AddASmallQuery<IfTag1ClusteredWorld>); }

    [GlobalSetup(Targets = [nameof(IfTag50Scattered), nameof(IfTag50ScatteredVector8), nameof(IfTag50ScatteredVector64)])]
    public void SetupIfTag50Scattered() { InitEcs(); TagFraction<IfTag50ScatteredWorld>(0.5, clustered: false, WalkQueries.AddAQuery<IfTag50ScatteredWorld>); }

    [GlobalSetup(Target = nameof(IfTag50Clustered))]
    public void SetupIfTag50Clustered() { InitEcs(); TagFraction<IfTag50ClusteredWorld>(0.5, clustered: true, WalkQueries.AddAMediumQuery<IfTag50ClusteredWorld>); }

    [GlobalSetup(Target = nameof(IfTag90Scattered))]
    public void SetupIfTag90Scattered() { InitEcs(); TagFraction<IfTag90ScatteredWorld>(0.9, clustered: false, WalkQueries.AddAQuery<IfTag90ScatteredWorld>); }

    [GlobalSetup(Target = nameof(IfTag90Clustered))]
    public void SetupIfTag90Clustered() { InitEcs(); TagFraction<IfTag90ClusteredWorld>(0.9, clustered: true, WalkQueries.AddAQuery<IfTag90ClusteredWorld>); }

    [GlobalSetup(Target = nameof(IfTagAndIfNotTag25))]
    public void SetupTwoTags() { InitEcs(); TwoTags(); }

    [GlobalSetup(Target = nameof(HeavyFewOneThread))]
    public void SetupHeavyOneThread() { InitEcs(); Spawn<HeavyOneThreadWorld>(HeavyEntities); }

    [GlobalSetup(Target = nameof(HeavyFewHuge))]
    public void SetupHeavyHuge() { InitEcs(); Spawn<HeavyHugeWorld>(HeavyEntities); }

    [GlobalSetup(Target = nameof(ContendedSetAndClear))]
    public void SetupContended() { InitEcs(); Contended(); }

    [Benchmark]
    public void Dense10k() => WalkQueries.AddSmallQuery<DenseSmallWorld>().Complete();

    [Benchmark]
    public void Dense1M() => WalkQueries.AddQuery<DenseLargeWorld>().Complete();

    /// <summary>Dense1M through a vectorized query: pieces of 8 entities, added four lanes at a time (batched queries spec C11, D13).</summary>
    [Benchmark]
    public void Dense1MVector8() => WalkQueries.AddVector8Query<DenseLargeWorld>().Complete();

    /// <summary>Dense1M in pieces of 64 entities.</summary>
    [Benchmark]
    public void Dense1MVector64() => WalkQueries.AddVector64Query<DenseLargeWorld>().Complete();

    [Benchmark]
    public void Alive10Percent() => WalkQueries.AddQuery<SparseWorld>().Complete();

    [Benchmark]
    public void IfTag1Scattered() => WalkQueries.AddAMediumQuery<IfTag1ScatteredWorld>().Complete();

    [Benchmark]
    public void IfTag1Clustered() => WalkQueries.AddASmallQuery<IfTag1ClusteredWorld>().Complete();

    [Benchmark]
    public void IfTag50Scattered() => WalkQueries.AddAQuery<IfTag50ScatteredWorld>().Complete();

    /// <summary>IfTag50Scattered through a vectorized query in pieces of 8, blending the half of the lanes the filter skips (batched queries spec C11).</summary>
    [Benchmark]
    public void IfTag50ScatteredVector8() => WalkQueries.AddAVector8Query<IfTag50ScatteredWorld>().Complete();

    /// <summary>IfTag50Scattered in pieces of 64.</summary>
    [Benchmark]
    public void IfTag50ScatteredVector64() => WalkQueries.AddAVector64Query<IfTag50ScatteredWorld>().Complete();

    [Benchmark]
    public void IfTag50Clustered() => WalkQueries.AddAMediumQuery<IfTag50ClusteredWorld>().Complete();

    [Benchmark]
    public void IfTag90Scattered() => WalkQueries.AddAQuery<IfTag90ScatteredWorld>().Complete();

    [Benchmark]
    public void IfTag90Clustered() => WalkQueries.AddAQuery<IfTag90ClusteredWorld>().Complete();

    [Benchmark]
    public void IfTagAndIfNotTag25() => WalkQueries.AddANotBQuery<TwoTagsWorld>().Complete();

    /// <summary>25 entities whose callback costs about 20 µs each, marked Tiny so the calling thread runs them all: the single-threaded baseline.</summary>
    [Benchmark]
    public void HeavyFewOneThread() => WalkQueries.HeavyOneThreadQuery<HeavyOneThreadWorld>().Complete();

    /// <summary>The same 25 entities marked Huge, which cuts them into ranges of single entities over the workers (runtime weight hints spec C3, C7).</summary>
    [Benchmark]
    public void HeavyFewHuge() => WalkQueries.HeavyQuery<HeavyHugeWorld>().Complete();

    /// <summary>1,000,000 operations: each pair sets and clears one tag of one of 4,096 neighbouring entities, which share 64 tag words.</summary>
    [Benchmark]
    public void ContendedSetAndClear() => Scheduler.ParallelFor(0, ContendedPairs, _contendedBody);

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_setupThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Benchmark setup and cleanup must run on the same thread.");
        }

        for (var index = _worlds.Count - 1; index >= 0; index--)
        {
            _worlds[index].Dispose();
        }

        Ecs.Dispose();
    }

    private Entity<TWorld, WalkEntity>[] Spawn<TWorld>(int count) where TWorld : struct, IWorld
    {
        _worlds.Add(Ecs.CreateWorld<TWorld>());
        var entities = new Entity<TWorld, WalkEntity>[count];
        for (var index = 0; index < count; index++)
        {
            entities[index] = Ecs.Spawn<TWorld, WalkEntity>().Commit();
            entities[index].Get<WalkStep>().Value = 1;
        }

        return entities;
    }

    /// <summary>A population with the given fraction alive, scattered, checked against its unfiltered query.</summary>
    private void Populate<TWorld>(int count, double alive, Func<JobHandle> query) where TWorld : struct, IWorld
    {
        var entities = Spawn<TWorld>(count);
        var random = new Random(Seed);
        var visits = count;
        if (alive < 1.0)
        {
            visits = 0;
            foreach (var entity in entities)
            {
                if (random.NextDouble() < alive) visits++;
                else Ecs.Destroy(entity);
            }
        }

        Check<TWorld>(query, visits);
    }

    /// <summary>Tags a fraction of a fresh population, scattered at random or clustered as the first slots, checked against its <c>[IfTag]</c> queries.</summary>
    private void TagFraction<TWorld>(double pass, bool clustered, Func<JobHandle> query) where TWorld : struct, IWorld
    {
        var entities = Spawn<TWorld>(Large);
        var random = new Random(Seed);
        var visits = 0;
        for (var index = 0; index < entities.Length; index++)
        {
            if (clustered ? index < pass * entities.Length : random.NextDouble() < pass)
            {
                entities[index].SetTag<WalkTagA>();
                visits++;
            }
        }

        Check<TWorld>(query, visits);
        Check<TWorld>(WalkQueries.AddAVector8Query<TWorld>, visits);
        Check<TWorld>(WalkQueries.AddAVector64Query<TWorld>, visits);
    }

    private void TwoTags()
    {
        var entities = Spawn<TwoTagsWorld>(Large);
        var random = new Random(Seed);
        var visits = 0;
        foreach (var entity in entities)
        {
            var a = random.NextDouble() < 0.5;
            var b = random.NextDouble() < 0.5;
            if (a) entity.SetTag<WalkTagA>();
            if (b) entity.SetTag<WalkTagB>();
            if (a && !b) visits++;
        }

        Check<TwoTagsWorld>(WalkQueries.AddANotBQuery<TwoTagsWorld>, visits);
    }

    private void Contended()
    {
        _contended = Spawn<ContendedWorld>(ContendedEntities);
        var entities = _contended;
        _contendedBody = index =>
        {
            var entity = entities[index & (ContendedEntities - 1)];
            entity.SetTag<WalkTagA>();
            entity.ClearTag<WalkTagA>();
        };

        Scheduler.ParallelFor(0, ContendedPairs, _contendedBody);
        if (_contended.Any(entity => entity.HasTag<WalkTagA>()))
        {
            throw new InvalidOperationException("Contended writes left a tag set.");
        }
    }

    /// <summary>Runs the query once and requires the values to grow by exactly the number of entities it should visit.</summary>
    private static void Check<TWorld>(Func<JobHandle> query, int visits) where TWorld : struct, IWorld
    {
        var before = Checksum<TWorld>();
        query().Complete();
        var delta = Checksum<TWorld>() - before;
        if (delta != visits)
        {
            throw new InvalidOperationException($"A query over {typeof(TWorld).Name} visited {delta} entities, expected {visits}.");
        }
    }

    private static long Checksum<TWorld>() where TWorld : struct, IWorld
    {
        var generations = GeneratedQuery.GetGenerations<TWorld, WalkEntity>();
        var values = GeneratedQuery.GetComponents<TWorld, WalkEntity, WalkValue>();
        var length = GeneratedQuery.GetUsedLength<TWorld, WalkEntity>();
        long checksum = 0;
        for (var slot = 0; slot < length; slot++)
        {
            if (generations[slot] != 0)
            {
                checksum += values[slot].Value;
            }
        }

        return checksum;
    }

    private readonly struct DenseSmallWorld : IWorld;

    private readonly struct DenseLargeWorld : IWorld;

    private readonly struct SparseWorld : IWorld;

    private readonly struct IfTag1ScatteredWorld : IWorld;

    private readonly struct IfTag1ClusteredWorld : IWorld;

    private readonly struct IfTag50ScatteredWorld : IWorld;

    private readonly struct IfTag50ClusteredWorld : IWorld;

    private readonly struct IfTag90ScatteredWorld : IWorld;

    private readonly struct IfTag90ClusteredWorld : IWorld;

    private readonly struct TwoTagsWorld : IWorld;

    private readonly struct ContendedWorld : IWorld;

    private readonly struct HeavyOneThreadWorld : IWorld;

    private readonly struct HeavyHugeWorld : IWorld;
}

public struct WalkEntity : IArchetype;

[Component, PartOf(typeof(WalkEntity))]
public struct WalkValue
{
    public long Value;
}

[Component, PartOf(typeof(WalkEntity))]
public struct WalkStep
{
    public long Value;
}

[Tag, PartOf(typeof(WalkEntity))]
public struct WalkTagA;

[Tag, PartOf(typeof(WalkEntity))]
public struct WalkTagB;

/// <summary>
/// The walk queries, each declaring the weight nearest its single-threaded runtime (runtime weight hints spec D1): Small for the 10,000-entity walk and the 1%
/// clustered tag walk, Medium for the 1% scattered and 50% clustered tag walks, Large for the other million-slot walks (fast run, 2.5 GHz, 2026-12-15).
/// </summary>
public static partial class WalkQueries
{
    [Query(typeof(WalkEntity), Weight = JobWeightHint.Small)]
    private static void AddSmall(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Large)]
    private static void Add(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Small), IfTag(typeof(WalkTagA))]
    private static void AddASmall(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Medium), IfTag(typeof(WalkTagA))]
    private static void AddAMedium(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Large), IfTag(typeof(WalkTagA))]
    private static void AddA(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Large), IfTag(typeof(WalkTagA)), IfNotTag(typeof(WalkTagB))]
    private static void AddANotB(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [VectorizedQuery(typeof(WalkEntity), VectorSize = 8, Weight = JobWeightHint.Large)]
    private static void AddVector8(QueryBatch batch, Span<WalkValue> values, ReadOnlySpan<WalkStep> steps) => AddLanes(batch, values, steps);

    [VectorizedQuery(typeof(WalkEntity), VectorSize = 64, Weight = JobWeightHint.Large)]
    private static void AddVector64(QueryBatch batch, Span<WalkValue> values, ReadOnlySpan<WalkStep> steps) => AddLanes(batch, values, steps);

    [VectorizedQuery(typeof(WalkEntity), VectorSize = 8, Weight = JobWeightHint.Large), IfTag(typeof(WalkTagA))]
    private static void AddAVector8(QueryBatch batch, Span<WalkValue> values, ReadOnlySpan<WalkStep> steps) => AddLanes(batch, values, steps);

    [VectorizedQuery(typeof(WalkEntity), VectorSize = 64, Weight = JobWeightHint.Large), IfTag(typeof(WalkTagA))]
    private static void AddAVector64(QueryBatch batch, Span<WalkValue> values, ReadOnlySpan<WalkStep> steps) => AddLanes(batch, values, steps);

    /// <summary><see cref="Add"/> four lanes at a time, blending where a vector is only partly matched (batched queries spec C7).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddLanes(QueryBatch batch, Span<WalkValue> values, ReadOnlySpan<WalkStep> steps)
    {
        var sums = MemoryMarshal.Cast<WalkValue, long>(values);
        var addends = MemoryMarshal.Cast<WalkStep, long>(steps);
        for (var index = 0; index < batch.Length; index += Vector256<long>.Count)
        {
            var original = Vector256.Create<long>(sums.Slice(index, Vector256<long>.Count));
            var updated = original + Vector256.Create<long>(addends.Slice(index, Vector256<long>.Count));
            if (!batch.IsFull)
            {
                updated = Vector256.ConditionalSelect(batch.LaneMask<long>(index), updated, original);
            }

            updated.CopyTo(sums.Slice(index, Vector256<long>.Count));
        }
    }

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Tiny)]
    private static void HeavyOneThread(ref WalkValue value) => value.Value = Spin(value.Value);

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Huge)]
    private static void Heavy(ref WalkValue value) => value.Value = Spin(value.Value);

    /// <summary>About 20 µs of dependent integer work, stored so the JIT keeps it.</summary>
    private static long Spin(long seed)
    {
        var state = (ulong)seed | 1;
        for (var step = 0; step < 20_000; step++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
        }

        return (long)state;
    }
}
