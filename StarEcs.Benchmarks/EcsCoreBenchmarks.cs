using BenchmarkDotNet.Attributes;

namespace StarEcs.Benchmarks;

[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
public class EcsCoreBenchmarks
{
    private const int EntityCount = 10_000;
    private readonly List<IDisposable> _worlds = [];
    private int _setupThreadId;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(StarEcs.Scheduling.Scheduler.Engine);
        CreateWorld<GeneratedDenseWorld>();
        CreateWorld<GeneratedSparseWorld>();
        CreateWorld<ManagedReferenceWorld>();
        CreateWorld<TagFilteredWorld>();
        PopulateDense<GeneratedDenseWorld>();
        PopulateSparse<GeneratedSparseWorld>();
        PopulateManaged<ManagedReferenceWorld>();
        PopulateTagged<TagFilteredWorld>();
        ValidateChecksums();
    }

    [Benchmark]
    public long GeneratedDenseQuery()
    {
        CoreBenchmarkQueries.AddQuery<GeneratedDenseWorld>().Complete();
        return GeneratedQuery.GetComponents<GeneratedDenseWorld, EntityWithNumericComponents, AccumulatedComponent>()[0].Value;
    }

    /// <summary>The dense query's archetype and size with a tag filter that half the entities pass, to show the per-slot tag test's cost.</summary>
    [Benchmark]
    public long TagFilteredDenseQuery()
    {
        CoreBenchmarkQueries.AddMarkedQuery<TagFilteredWorld>().Complete();
        return GeneratedQuery.GetComponents<TagFilteredWorld, EntityWithNumericComponents, AccumulatedComponent>()[0].Value;
    }

    [Benchmark]
    public long GeneratedSparseQuery()
    {
        CoreBenchmarkQueries.AddQuery<GeneratedSparseWorld>().Complete();
        return GeneratedQuery.GetComponents<GeneratedSparseWorld, EntityWithNumericComponents, AccumulatedComponent>()[1].Value;
    }

    [Benchmark]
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

        for (var index = _worlds.Count - 1; index >= 0; index--)
        {
            _worlds[index].Dispose();
        }

        Ecs.Dispose();
    }

    private void CreateWorld<TWorld>() where TWorld : struct, IWorld => _worlds.Add(Ecs.CreateWorld<TWorld>());

    private static void PopulateDense<TWorld>() where TWorld : struct, IWorld
    {
        for (var index = 0; index < EntityCount; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithNumericComponents>().Commit();
            entity.Get<AccumulatedComponent>().Value = index;
            entity.Get<AddedComponent>().Value = 3;
        }
    }

    /// <summary>The dense population with every even-indexed entity marked.</summary>
    private static void PopulateTagged<TWorld>() where TWorld : struct, IWorld
    {
        for (var index = 0; index < EntityCount; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithNumericComponents>().Commit();
            entity.Get<AccumulatedComponent>().Value = index;
            entity.Get<AddedComponent>().Value = 3;
            if (index % 2 == 0)
            {
                entity.SetTag<BenchmarkMarked>();
            }
        }
    }

    private static void PopulateSparse<TWorld>() where TWorld : struct, IWorld
    {
        var entities = new Entity<TWorld, EntityWithNumericComponents>[EntityCount];
        for (var index = 0; index < entities.Length; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithNumericComponents>().Commit();
            entity.Get<AccumulatedComponent>().Value = index;
            entity.Get<AddedComponent>().Value = 3;
            entities[index] = entity;
        }

        for (var index = 0; index < entities.Length; index += 3)
        {
            var entity = entities[index];
            if (entity.IsAlive) Ecs.Destroy(entity);
        }
    }

    private static void PopulateManaged<TWorld>() where TWorld : struct, IWorld
    {
        for (var index = 0; index < EntityCount; index++)
        {
            var entity = Ecs.Spawn<TWorld, EntityWithManagedReference>().Commit();
            entity.Get<ManagedReferenceComponent>().Value = "managed";
        }
    }

    private static long Checksum<TWorld>() where TWorld : struct, IWorld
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

    private static long ExpectedNumericChecksum(bool sparse)
    {
        long checksum = 0;
        for (var index = 0; index < EntityCount; index++)
        {
            if (!sparse || index % 3 != 0)
            {
                checksum += index + 3;
            }
        }

        return checksum;
    }

    private static void ValidateChecksums()
    {
        CoreBenchmarkQueries.AddQuery<GeneratedDenseWorld>().Complete();
        if (Checksum<GeneratedDenseWorld>() != ExpectedNumericChecksum(sparse: false))
        {
            throw new InvalidOperationException("Dense generated query checksum is invalid.");
        }

        CoreBenchmarkQueries.AddQuery<GeneratedSparseWorld>().Complete();
        if (Checksum<GeneratedSparseWorld>() != ExpectedNumericChecksum(sparse: true))
        {
            throw new InvalidOperationException("Sparse generated query checksum is invalid.");
        }

        CoreBenchmarkQueries.MeasureManagedQuery<ManagedReferenceWorld>().Complete();
        var generatedManaged = GeneratedQuery.GetComponents<ManagedReferenceWorld, EntityWithManagedReference, AccumulatedComponent>();
        if (generatedManaged[0].Value != "managed".Length)
        {
            throw new InvalidOperationException("Managed-reference query checksum is invalid.");
        }

        CoreBenchmarkQueries.AddMarkedQuery<TagFilteredWorld>().Complete();
        long expectedTagged = (long)EntityCount * (EntityCount - 1) / 2 + 3L * ((EntityCount + 1) / 2);
        if (Checksum<TagFilteredWorld>() != expectedTagged)
        {
            throw new InvalidOperationException("Tag-filtered query checksum is invalid.");
        }
    }
}

[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
public class EcsMutationBenchmarks
{
    private const int MutationBatchSize = 256;
    [Alive] private readonly Entity<DirectMutationWorld, EntityWithNumericComponents>[] _directEntities = new Entity<DirectMutationWorld, EntityWithNumericComponents>[MutationBatchSize];
    [Alive] private readonly Entity<BufferedMutationWorld, EntityWithNumericComponents>[] _bufferedEntities = new Entity<BufferedMutationWorld, EntityWithNumericComponents>[MutationBatchSize];
    private readonly PendingEntity<BufferedMutationWorld, EntityWithNumericComponents>[] _pendingEntities = new PendingEntity<BufferedMutationWorld, EntityWithNumericComponents>[MutationBatchSize];
    private readonly List<IDisposable> _worlds = [];
    private MutationBuffer<BufferedMutationWorld> _buffer = null!;
    private int _setupThreadId;

    [GlobalSetup]
    public void Setup()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, BenchmarkSchedulerMode.SingleThreaded.Features());
        BenchmarkSchedulerMode.SingleThreaded.Validate(StarEcs.Scheduling.Scheduler.Engine);
        _worlds.Add(Ecs.CreateWorld<DirectMutationWorld>());
        _worlds.Add(Ecs.CreateWorld<BufferedMutationWorld>());
        _buffer = Ecs.CreateBuffer<BufferedMutationWorld>();
    }

    [Benchmark]
    public int DirectSpawnDestroyReuse()
    {
        for (var index = 0; index < MutationBatchSize; index++)
        {
            _directEntities[index] = Ecs.Spawn<DirectMutationWorld, EntityWithNumericComponents>().Commit();
        }

        for (var index = 0; index < MutationBatchSize; index++)
        {
            Ecs.Destroy(_directEntities[index]);
        }

        return _directEntities[0].IsAlive ? 1 : 0;
    }

    [Benchmark]
    public int BufferedSpawnReplay()
    {
        for (var index = 0; index < MutationBatchSize; index++)
        {
            _buffer.Spawn<EntityWithNumericComponents>().Commit(out _pendingEntities[index]);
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

        Ecs.Dispose();
    }
}

public readonly struct GeneratedDenseWorld : IWorld;
public readonly struct GeneratedSparseWorld : IWorld;
public readonly struct ManagedReferenceWorld : IWorld;
public readonly struct TagFilteredWorld : IWorld;
public readonly struct DirectMutationWorld : IWorld;
public readonly struct BufferedMutationWorld : IWorld;

public partial struct EntityWithNumericComponents : IArchetype;

public partial struct EntityWithManagedReference : IArchetype;

[Component, PartOf(typeof(EntityWithNumericComponents))]
[PartOf(typeof(EntityWithManagedReference))]
public struct AccumulatedComponent
{
    public long Value;
}

[Component, PartOf(typeof(EntityWithNumericComponents))]
public struct AddedComponent
{
    public long Value;
}

[Component, PartOf(typeof(EntityWithManagedReference))]
public struct ManagedReferenceComponent
{
    public string? Value;
}

[Tag, PartOf(typeof(EntityWithNumericComponents))]
public struct BenchmarkMarked;

public static partial class CoreBenchmarkQueries
{
    [Query(typeof(EntityWithNumericComponents))]
    private static void Add(ref AccumulatedComponent accumulated, in AddedComponent added) => accumulated.Value += added.Value;

    [Query(typeof(EntityWithNumericComponents)), IfTag(typeof(BenchmarkMarked))]
    private static void AddMarked(ref AccumulatedComponent accumulated, in AddedComponent added) => accumulated.Value += added.Value;

    [Query(typeof(EntityWithManagedReference))]
    private static void MeasureManaged(ref AccumulatedComponent accumulated, in ManagedReferenceComponent managed) => accumulated.Value += managed.Value!.Length;
}
