using BenchmarkDotNet.Attributes;
using Perfolizer.Mathematics.OutlierDetection;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
[MinColumn]
[MaxColumn]
[Outliers(OutlierMode.DontRemove)]
public class EcsUsageBenchmarks
{
    private EcsUsageScenario _scenario = null!;
    private int _setupThreadId;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(StarEcs.Scheduling.Scheduler.Engine);
        _scenario = new();
    }

    [Benchmark]
    public long StableFrame() => _scenario.StableFrame();

    [Benchmark]
    public long ChurnFrame() => _scenario.ChurnFrame();

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_setupThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Benchmark setup and cleanup must run on the same thread.");
        }

        _scenario.Dispose();
        Ecs.Dispose();
    }
}

internal readonly record struct EcsUsageValidationResult(ulong StableHash, ulong ChurnHash, int LiveCount, int ReplacedCount);

internal sealed class EcsUsageScenario : IDisposable
{
    private const int EntityCount = 65_536;
    private const int ChurnBatchSize = 256;
    private readonly MutationBuffer<UsageWorld> _buffer;
    private readonly Entity<UsageWorld, BenchmarkEntity>[] _entities = new Entity<UsageWorld, BenchmarkEntity>[EntityCount];
    private readonly PendingEntity<UsageWorld, BenchmarkEntity>[] _pending = new PendingEntity<UsageWorld, BenchmarkEntity>[ChurnBatchSize];
    private readonly GenericBenchmarkSystem _system = new();
    private readonly WorldLifetime<UsageWorld> _world;
    private int _churnOffset;
    private uint _nextSeed = EntityCount + 1;

    internal EcsUsageScenario()
    {
        _world = Ecs.CreateWorld<UsageWorld>();
        _buffer = Ecs.CreateBuffer<UsageWorld>();
        for (var index = 0; index < _entities.Length; index++)
        {
            var entity = Ecs.Spawn<UsageWorld, BenchmarkEntity>().Commit();
            entity.Get<SeedComponent>().Value = (uint)index + 1;
            _entities[index] = entity;
        }
    }

    internal long StableFrame() => RunFrame();

    internal long ChurnFrame()
    {
        for (var index = 0; index < ChurnBatchSize; index++)
        {
            _buffer.Destroy(_entities[_churnOffset + index]);
            _buffer.Spawn<BenchmarkEntity>().Commit(out _pending[index]);
        }

        _buffer.Replay();
        for (var index = 0; index < ChurnBatchSize; index++)
        {
            var entity = _pending[index].Resolve();
            entity.Get<SeedComponent>().Value = _nextSeed++;
            _entities[_churnOffset + index] = entity;
        }

        _churnOffset += ChurnBatchSize;
        if (_churnOffset == EntityCount)
        {
            _churnOffset = 0;
        }

        return RunFrame();
    }

    internal static EcsUsageValidationResult RunValidation(BenchmarkSchedulerMode mode)
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, mode.Features());
        try
        {
            mode.Validate(StarEcs.Scheduling.Scheduler.Engine);
            using var scenario = new EcsUsageScenario();
            var initialGenerations = GeneratedQuery.GetGenerations<UsageWorld, BenchmarkEntity>().ToArray();
            var stableResult = scenario.StableFrame();
            var stableHash = scenario.StateHash(stableResult, initialGenerations);
            var replacedEntities = scenario._entities[..ChurnBatchSize].ToArray();
            var churnResult = scenario.ChurnFrame();
            var replacedCount = 0;
            for (var index = 0; index < replacedEntities.Length; index++)
            {
                var replacement = scenario._entities[index];
                if (!replacedEntities[index].IsAlive && replacement.IsAlive && replacedEntities[index].Generation != replacement.Generation)
                {
                    replacedCount++;
                }
            }

            return new(stableHash, scenario.StateHash(churnResult, initialGenerations), GeneratedQuery.GetActiveCount<UsageWorld, BenchmarkEntity>(), replacedCount);
        }
        finally { Ecs.Dispose(); }
    }

    public void Dispose()
    {
        _buffer.Dispose();
        _world.Dispose();
    }

    private long RunFrame()
    {
        _system.Reset();
        var fixedLoad = GenericBenchmarkSystem.FixedLoadQuery<UsageWorld>();
        var unevenLoad = GenericBenchmarkSystem.UnevenLoadQuery<UsageWorld>();
        fixedLoad.Complete();
        unevenLoad.Complete();
        GenericBenchmarkSystem.CombineQuery<UsageWorld>().Complete();
        _system.InterlockedFightingQuery<UsageWorld>().Complete();
        return _system.Result;
    }

    private ulong StateHash(long reduction, ReadOnlySpan<uint> initialGenerations)
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var generations = GeneratedQuery.GetGenerations<UsageWorld, BenchmarkEntity>();
        var seeds = GeneratedQuery.GetComponents<UsageWorld, BenchmarkEntity, SeedComponent>();
        var fixedResults = GeneratedQuery.GetComponents<UsageWorld, BenchmarkEntity, FixedResultComponent>();
        var unevenResults = GeneratedQuery.GetComponents<UsageWorld, BenchmarkEntity, UnevenResultComponent>();
        var combinedResults = GeneratedQuery.GetComponents<UsageWorld, BenchmarkEntity, CombinedResultComponent>();
        var length = GeneratedQuery.GetUsedLength<UsageWorld, BenchmarkEntity>();
        var hash = AddHash(AddHash(offset, (ulong)reduction), (uint)length);
        for (var index = 0; index < length; index++)
        {
            // World recreation preserves generation history; compare occupancy and advances within this scenario.
            hash = AddHash(hash, generations[index] == 0 ? 0 : generations[index] - initialGenerations[index] + 1);
            hash = AddHash(hash, seeds[index].Value);
            hash = AddHash(hash, fixedResults[index].Value);
            hash = AddHash(hash, unevenResults[index].Value);
            hash = AddHash(hash, combinedResults[index].Value);
        }

        return hash;
    }

    private static ulong AddHash(ulong hash, ulong value) => (hash ^ value) * 1_099_511_628_211UL;
}

internal readonly struct UsageWorld : IWorld;

public partial struct BenchmarkEntity : IArchetype;

[Component, PartOf(typeof(BenchmarkEntity))]
public struct SeedComponent
{
    public uint Value;
}

[Component, PartOf(typeof(BenchmarkEntity))]
public struct FixedResultComponent
{
    public uint Value;
}

[Component, PartOf(typeof(BenchmarkEntity))]
public struct UnevenResultComponent
{
    public uint Value;
}

[Component, PartOf(typeof(BenchmarkEntity))]
public struct CombinedResultComponent
{
    public uint Value;
}

public partial class GenericBenchmarkSystem
{
    private readonly BenchmarkHelper _helper = new();

    internal long Result => _helper.Contention;

    internal void Reset() => _helper.Reset();

    // Each query declares the weight nearest its single-threaded runtime over 65,536 entities (runtime weight hints spec D1): the two loads, about 50 ns an
    // entity, are Huge; combining, about a nanosecond, Medium; the contended add, a few nanoseconds, Large.
    [Query(typeof(BenchmarkEntity), Weight = JobWeightHint.Huge)]
    private static void FixedLoad(in SeedComponent seed, ref FixedResultComponent result) => BenchmarkHelper.FixedLoad(seed.Value, ref result.Value);

    [Query(typeof(BenchmarkEntity), Weight = JobWeightHint.Huge)]
    private static void UnevenLoad(in SeedComponent seed, ref UnevenResultComponent result) => BenchmarkHelper.UnevenLoad(seed.Value, ref result.Value);

    [Query(typeof(BenchmarkEntity), Weight = JobWeightHint.Medium)]
    private static void Combine(in FixedResultComponent first, in UnevenResultComponent second, ref CombinedResultComponent result) =>
        BenchmarkHelper.Combine(first.Value, second.Value, ref result.Value);

    [Query(typeof(BenchmarkEntity), Weight = JobWeightHint.Large)]
    private void InterlockedFighting(in CombinedResultComponent result) => _helper.InterlockedFighting(result.Value);
}
