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
    private const int Seed = 20261212;

    private readonly List<IDisposable> _worlds = [];
    private Entity<ContendedWorld, WalkEntity>[] _contended = [];
    private Action<int> _contendedBody = null!;
    private int _setupThreadId;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(Scheduler.Engine);
        Populate<DenseSmallWorld>(Small, alive: 1.0, WalkQueries.AddQuery<DenseSmallWorld>);
        Populate<DenseLargeWorld>(Large, alive: 1.0, WalkQueries.AddQuery<DenseLargeWorld>);
        Populate<SparseWorld>(Large, alive: 0.1, WalkQueries.AddQuery<SparseWorld>);
        TagFraction<IfTag1ScatteredWorld>(0.01, clustered: false);
        TagFraction<IfTag1ClusteredWorld>(0.01, clustered: true);
        TagFraction<IfTag50ScatteredWorld>(0.5, clustered: false);
        TagFraction<IfTag50ClusteredWorld>(0.5, clustered: true);
        TagFraction<IfTag90ScatteredWorld>(0.9, clustered: false);
        TagFraction<IfTag90ClusteredWorld>(0.9, clustered: true);
        TwoTags();
        Contended();
    }

    [Benchmark]
    public void Dense10k() => WalkQueries.AddQuery<DenseSmallWorld>().Complete();

    [Benchmark]
    public void Dense1M() => WalkQueries.AddQuery<DenseLargeWorld>().Complete();

    [Benchmark]
    public void Alive10Percent() => WalkQueries.AddQuery<SparseWorld>().Complete();

    [Benchmark]
    public void IfTag1Scattered() => WalkQueries.AddAQuery<IfTag1ScatteredWorld>().Complete();

    [Benchmark]
    public void IfTag1Clustered() => WalkQueries.AddAQuery<IfTag1ClusteredWorld>().Complete();

    [Benchmark]
    public void IfTag50Scattered() => WalkQueries.AddAQuery<IfTag50ScatteredWorld>().Complete();

    [Benchmark]
    public void IfTag50Clustered() => WalkQueries.AddAQuery<IfTag50ClusteredWorld>().Complete();

    [Benchmark]
    public void IfTag90Scattered() => WalkQueries.AddAQuery<IfTag90ScatteredWorld>().Complete();

    [Benchmark]
    public void IfTag90Clustered() => WalkQueries.AddAQuery<IfTag90ClusteredWorld>().Complete();

    [Benchmark]
    public void IfTagAndIfNotTag25() => WalkQueries.AddANotBQuery<TwoTagsWorld>().Complete();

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
            entities[index] = Ecs.Spawn<TWorld, WalkEntity>();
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

    /// <summary>Tags a fraction of a fresh population, scattered at random or clustered as the first slots, checked against the <c>[IfTag]</c> query.</summary>
    private void TagFraction<TWorld>(double pass, bool clustered) where TWorld : struct, IWorld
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

        Check<TWorld>(WalkQueries.AddAQuery<TWorld>, visits);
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
}

public struct WalkEntity : IArchetype;

[PartOf(typeof(WalkEntity))]
public struct WalkValue
{
    public long Value;
}

[PartOf(typeof(WalkEntity))]
public struct WalkStep
{
    public long Value;
}

[Tag, PartOf(typeof(WalkEntity))]
public struct WalkTagA;

[Tag, PartOf(typeof(WalkEntity))]
public struct WalkTagB;

public static partial class WalkQueries
{
    [Query(typeof(WalkEntity), Weight = JobWeightHint.Tiny)]
    private static void Add(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Tiny), IfTag(typeof(WalkTagA))]
    private static void AddA(ref WalkValue value, in WalkStep step) => value.Value += step.Value;

    [Query(typeof(WalkEntity), Weight = JobWeightHint.Tiny), IfTag(typeof(WalkTagA)), IfNotTag(typeof(WalkTagB))]
    private static void AddANotB(ref WalkValue value, in WalkStep step) => value.Value += step.Value;
}
