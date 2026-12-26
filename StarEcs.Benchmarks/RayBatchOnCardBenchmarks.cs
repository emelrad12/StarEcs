using BenchmarkDotNet.Attributes;

namespace StarEcs.Benchmarks;

/// <summary>
/// The batch of <see cref="PhysicsBenchmarks.RayBatch"/> on the graphics card. The bodies stand still, so they are sent once and not measured. A card always
/// goes with the parallel scheduler, so there is no second mode to compare.
/// </summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
public class RayBatchOnCardBenchmarks
{
    private readonly PhysicsBenchmarks _scene = new() { SchedulerMode = BenchmarkSchedulerMode.Parallel, UseAccelerator = true };

    [GlobalSetup]
    public void Setup()
    {
        _scene.SetupRayCasts();
        if (Ecs.Accelerator is null) throw new InvalidOperationException("This benchmark needs a graphics card that traces rays.");
    }

    [Benchmark]
    public void RayBatch() => _scene.RayBatch();

    [GlobalCleanup]
    public void Cleanup() => _scene.Cleanup();
}
