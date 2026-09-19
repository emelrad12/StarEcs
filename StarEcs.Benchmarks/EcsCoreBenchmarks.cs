using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

namespace StarEcs.Benchmarks;

[MemoryDiagnoser]
[MedianColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public partial class EcsCoreBenchmarks
{
    private const int EntityCount = 10_000;
    private const int MutationBatchSize = 256;
    private readonly Entity<DirectMutationWorld, EntityWithNumericComponents>[] _directEntities = new Entity<DirectMutationWorld, EntityWithNumericComponents>[MutationBatchSize];
    private readonly Entity<BufferedMutationWorld, EntityWithNumericComponents>[] _bufferedEntities = new Entity<BufferedMutationWorld, EntityWithNumericComponents>[MutationBatchSize];
    private readonly PendingEntity<BufferedMutationWorld, EntityWithNumericComponents>[] _pendingEntities = new PendingEntity<BufferedMutationWorld, EntityWithNumericComponents>[MutationBatchSize];
    private readonly List<IDisposable> _worlds = [];
    private MutationBuffer<BufferedMutationWorld> _buffer = null!;
    private EcsLifetime _ecs = null!;
    private int _setupThreadId;

    [GlobalSetup]
    public void Setup()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        _ecs = Ecs.Initialize();
        CreateWorld<GeneratedDenseWorld>();
        CreateWorld<HandwrittenDenseWorld>();
        CreateWorld<GeneratedSparseWorld>();
        CreateWorld<HandwrittenSparseWorld>();
        CreateWorld<ManagedReferenceWorld>();
        CreateWorld<HandwrittenManagedReferenceWorld>();
        CreateWorld<DirectMutationWorld>();
        CreateWorld<BufferedMutationWorld>();
        PopulateDense<GeneratedDenseWorld>();
        PopulateDense<HandwrittenDenseWorld>();
        PopulateSparse<GeneratedSparseWorld>();
        PopulateSparse<HandwrittenSparseWorld>();
        PopulateManaged<ManagedReferenceWorld>();
        PopulateManaged<HandwrittenManagedReferenceWorld>();
        _buffer = Ecs.CreateBuffer<BufferedMutationWorld>();
        ValidateChecksums();
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("DenseQuery")]
    public long HandwrittenDenseQuery()
    {
        RunHandwritten<HandwrittenDenseWorld>();
        return GeneratedQuery.GetComponents<HandwrittenDenseWorld, EntityWithNumericComponents, AccumulatedComponent>()[0].Value;
    }

    [Benchmark]
    [BenchmarkCategory("DenseQuery")]
    public long GeneratedDenseQuery()
    {
        CoreBenchmarkQueries.AddQuery<GeneratedDenseWorld>().Complete();
        return GeneratedQuery.GetComponents<GeneratedDenseWorld, EntityWithNumericComponents, AccumulatedComponent>()[0].Value;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("SparseQuery")]
    public long HandwrittenSparseQuery()
    {
        RunHandwritten<HandwrittenSparseWorld>();
        return GeneratedQuery.GetComponents<HandwrittenSparseWorld, EntityWithNumericComponents, AccumulatedComponent>()[1].Value;
    }

    [Benchmark]
    [BenchmarkCategory("SparseQuery")]
    public long GeneratedSparseQuery()
    {
        CoreBenchmarkQueries.AddQuery<GeneratedSparseWorld>().Complete();
        return GeneratedQuery.GetComponents<GeneratedSparseWorld, EntityWithNumericComponents, AccumulatedComponent>()[1].Value;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Mutation")]
    public int DirectSpawnDestroyReuse()
    {
        for (var index = 0; index < MutationBatchSize; index++)
        {
            _directEntities[index] = Ecs.Spawn<DirectMutationWorld, EntityWithNumericComponents>();
        }

        for (var index = 0; index < MutationBatchSize; index++)
        {
            Ecs.Destroy(_directEntities[index]);
        }

        return _directEntities[0].IsAlive ? 1 : 0;
    }

    [Benchmark]
    [BenchmarkCategory("Mutation")]
    public int BufferedSpawnReplay()
    {
        for (var index = 0; index < MutationBatchSize; index++)
        {
            _buffer.Spawn<EntityWithNumericComponents>(out _pendingEntities[index]);
        }

        _buffer.Replay();
        for (var index = 0; index < MutationBatchSize; index++)
        {
            _bufferedEntities[index] = _pendingEntities[index].Resolve();
            _buffer.Destroy(_bufferedEntities[index]);
        }

        _buffer.Replay();
        return _bufferedEntities[0].IsAlive ? 1 : 0;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("ManagedReferenceQuery")]
    public long HandwrittenManagedReferenceQuery()
    {
        RunHandwrittenManaged<HandwrittenManagedReferenceWorld>();
        return GeneratedQuery.GetComponents<HandwrittenManagedReferenceWorld, EntityWithManagedReference, AccumulatedComponent>()[0].Value;
    }

    [Benchmark]
    [BenchmarkCategory("ManagedReferenceQuery")]
    public long ManagedReferenceQuery()
    {
        CoreBenchmarkQueries.MeasureManagedQuery<ManagedReferenceWorld>().Complete();
        return GeneratedQuery.GetComponents<ManagedReferenceWorld, EntityWithManagedReference, AccumulatedComponent>()[0].Value;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_setupThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Benchmark setup and cleanup must run on the same thread.");
        }

        _buffer.Dispose();
        for (var index = _worlds.Count - 1; index >= 0; index--)
        {
            _worlds[index].Dispose();
        }

        _ecs.Dispose();
    }

    private void CreateWorld<TWorld>() => _worlds.Add(Ecs.CreateWorld<TWorld>());

    private static void PopulateDense<TWorld>()
    {
        for (var index = 0; index < EntityCount; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithNumericComponents>();
            entity.Get<AccumulatedComponent>().Value = index;
            entity.Get<AddedComponent>().Value = 3;
        }
    }

    private static void PopulateSparse<TWorld>()
    {
        var entities = new Entity<TWorld, EntityWithNumericComponents>[EntityCount];
        for (var index = 0; index < entities.Length; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithNumericComponents>();
            entity.Get<AccumulatedComponent>().Value = index;
            entity.Get<AddedComponent>().Value = 3;
            entities[index] = entity;
        }

        for (var index = 0; index < entities.Length; index += 3)
        {
            Ecs.Destroy(entities[index]);
        }
    }

    private static void PopulateManaged<TWorld>()
    {
        for (var index = 0; index < EntityCount; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithManagedReference>();
            entity.Get<ManagedReferenceComponent>().Value = "managed";
        }
    }

    private static void RunHandwritten<TWorld>()
    {
        var generations = GeneratedQuery.GetGenerations<TWorld, EntityWithNumericComponents>();
        var accumulated = GeneratedQuery.GetComponents<TWorld, EntityWithNumericComponents, AccumulatedComponent>();
        var added = GeneratedQuery.GetComponents<TWorld, EntityWithNumericComponents, AddedComponent>();
        var length = GeneratedQuery.GetUsedLength<TWorld, EntityWithNumericComponents>();
        for (var index = 0; index < length; index++)
        {
            if (generations[index] != 0)
            {
                accumulated[index].Value += added[index].Value;
            }
        }
    }

    private static long Checksum<TWorld>()
    {
        var generations = GeneratedQuery.GetGenerations<TWorld, EntityWithNumericComponents>();
        var values = GeneratedQuery.GetComponents<TWorld, EntityWithNumericComponents, AccumulatedComponent>();
        var length = GeneratedQuery.GetUsedLength<TWorld, EntityWithNumericComponents>();
        long checksum = 0;
        for (var index = 0; index < length; index++)
        {
            if (generations[index] != 0)
            {
                checksum += values[index].Value;
            }
        }

        return checksum;
    }

    private static void RunHandwrittenManaged<TWorld>()
    {
        var generations = GeneratedQuery.GetGenerations<TWorld, EntityWithManagedReference>();
        var accumulated = GeneratedQuery.GetComponents<TWorld, EntityWithManagedReference, AccumulatedComponent>();
        var managed = GeneratedQuery.GetComponents<TWorld, EntityWithManagedReference, ManagedReferenceComponent>();
        var length = GeneratedQuery.GetUsedLength<TWorld, EntityWithManagedReference>();
        for (var index = 0; index < length; index++)
        {
            if (generations[index] != 0)
            {
                accumulated[index].Value += managed[index].Value!.Length;
            }
        }
    }

    private static void ValidateChecksums()
    {
        CoreBenchmarkQueries.AddQuery<GeneratedDenseWorld>().Complete();
        RunHandwritten<HandwrittenDenseWorld>();
        if (Checksum<GeneratedDenseWorld>() != Checksum<HandwrittenDenseWorld>())
        {
            throw new InvalidOperationException("Dense generated and handwritten query checksums differ.");
        }

        CoreBenchmarkQueries.AddQuery<GeneratedSparseWorld>().Complete();
        RunHandwritten<HandwrittenSparseWorld>();
        if (Checksum<GeneratedSparseWorld>() != Checksum<HandwrittenSparseWorld>())
        {
            throw new InvalidOperationException("Sparse generated and handwritten query checksums differ.");
        }

        CoreBenchmarkQueries.MeasureManagedQuery<ManagedReferenceWorld>().Complete();
        RunHandwrittenManaged<HandwrittenManagedReferenceWorld>();
        var generatedManaged = GeneratedQuery.GetComponents<ManagedReferenceWorld, EntityWithManagedReference, AccumulatedComponent>();
        var handwrittenManaged = GeneratedQuery.GetComponents<HandwrittenManagedReferenceWorld, EntityWithManagedReference, AccumulatedComponent>();
        if (generatedManaged[0].Value != "managed".Length || generatedManaged[0].Value != handwrittenManaged[0].Value)
        {
            throw new InvalidOperationException("Managed-reference query checksum is invalid.");
        }
    }
}

public readonly struct GeneratedDenseWorld;
public readonly struct HandwrittenDenseWorld;
public readonly struct GeneratedSparseWorld;
public readonly struct HandwrittenSparseWorld;
public readonly struct ManagedReferenceWorld;
public readonly struct HandwrittenManagedReferenceWorld;
public readonly struct DirectMutationWorld;
public readonly struct BufferedMutationWorld;

[Archetype]
public partial struct EntityWithNumericComponents;

[Archetype]
public partial struct EntityWithManagedReference;

[ComponentOf<EntityWithNumericComponents>]
[ComponentOf<EntityWithManagedReference>]
public struct AccumulatedComponent
{
    public long Value;
}

[ComponentOf<EntityWithNumericComponents>]
public struct AddedComponent
{
    public long Value;
}

[ComponentOf<EntityWithManagedReference>]
public struct ManagedReferenceComponent
{
    public string? Value;
}

public static partial class CoreBenchmarkQueries
{
    [Query<EntityWithNumericComponents>]
    private static void Add(ref AccumulatedComponent accumulated, in AddedComponent added) => accumulated.Value += added.Value;

    [Query<EntityWithManagedReference>]
    private static void MeasureManaged(ref AccumulatedComponent accumulated, in ManagedReferenceComponent managed) => accumulated.Value += managed.Value!.Length;
}
