using BenchmarkDotNet.Attributes;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

/// <summary>Whether the scheduler profiler records while a benchmark runs (scheduler profiler spec P17).</summary>
public enum BenchmarkProfilerMode
{
    Off,
    Live,
}

/// <summary>
/// The scheduler's parallel loops with the profiler off and in live mode, whose rings overwrite and are never read here (scheduler profiler spec P17:
/// live mode within 5% of off). Compare the Off rows with <see cref="SchedulerBenchmarks"/> on a build without the profiler for its off cost.
/// </summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
public class SchedulerProfilerBenchmarks
{
    private SchedulerBenchmarkScenario _scenario = null!;

    [Params(BenchmarkProfilerMode.Off, BenchmarkProfilerMode.Live)]
    public BenchmarkProfilerMode Profiler { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _scenario = new(BenchmarkSchedulerMode.Parallel);
        if (Profiler == BenchmarkProfilerMode.Live) SchedulerProfiler.StartLive();
    }

    [Benchmark]
    public void NoWorkJobs() => _scenario.NoWorkJobs();

    [Benchmark]
    public ulong UnevenWorkJobs() => _scenario.UnevenWorkJobs();

    [GlobalCleanup]
    public void Cleanup() => _scenario.Dispose();
}
