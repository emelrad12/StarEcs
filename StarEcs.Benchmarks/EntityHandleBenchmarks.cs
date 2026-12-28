using BenchmarkDotNet.Attributes;

namespace StarEcs.Benchmarks;

/// <summary>Reads one component through each entity handle over the same entities, so the cost of each layer is on record.</summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
public class EntityHandleBenchmarks
{
    private const int EntityCount = 10_000;
    [Alive] private readonly Entity<HandleWorld, EntityWithNumericComponents>[] _typed = new Entity<HandleWorld, EntityWithNumericComponents>[EntityCount];
    [Alive] private readonly Entity<HandleWorld>[] _world = new Entity<HandleWorld>[EntityCount];
    [Alive] private readonly Entity[] _plain = new Entity[EntityCount];
    private WorldLifetime<HandleWorld> _lifetime = null!;
    private int _setupThreadId;

    [GlobalSetup]
    public void Setup()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, BenchmarkSchedulerMode.SingleThreaded.Features());
        _lifetime = Ecs.CreateWorld<HandleWorld>();
        for (var index = 0; index < EntityCount; index++)
        {
            var entity = Ecs.Spawn<HandleWorld, EntityWithNumericComponents>().Commit();
            entity.Get<AccumulatedComponent>().Value = index;
            _typed[index] = entity;
            _world[index] = entity;
            _plain[index] = entity;
        }
    }

    [Benchmark]
    public long TypedGet()
    {
        long sum = 0;
        foreach (var entity in _typed)
        {
            sum += entity.Get<AccumulatedComponent>().Value;
        }

        return sum;
    }

    [Benchmark]
    public long WorldGet()
    {
        long sum = 0;
        foreach (var entity in _world)
        {
            sum += entity.Get<AccumulatedComponent>().Value;
        }

        return sum;
    }

    [Benchmark]
    public long PlainGet()
    {
        long sum = 0;
        foreach (var entity in _plain)
        {
            sum += entity.Get<AccumulatedComponent>().Value;
        }

        return sum;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_setupThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Benchmark setup and cleanup must run on the same thread.");
        }

        _lifetime.Dispose();
        Ecs.Dispose();
    }
}

public readonly struct HandleWorld : IWorld;
