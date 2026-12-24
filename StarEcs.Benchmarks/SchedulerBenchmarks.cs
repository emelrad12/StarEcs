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
public class SchedulerBenchmarks
{
    private SchedulerBenchmarkScenario _scenario = null!;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup() => _scenario = new(SchedulerMode);

    [Benchmark]
    public void NoWorkJobs() => SchedulerBenchmarkScenario.NoWorkJobs();

    [Benchmark]
    public ulong UnevenWorkJobs() => _scenario.UnevenWorkJobs();

    [GlobalCleanup]
    public void Cleanup() => _scenario.Dispose();
}

internal sealed class SchedulerBenchmarkScenario : IDisposable
{
    private const int ItemCount = 65_536;
    private readonly uint[] _values = new uint[ItemCount];
    private readonly Action<int> _unevenWork;

    internal SchedulerBenchmarkScenario(BenchmarkSchedulerMode mode)
    {
        Scheduler.Initialize(mode.Features());
        mode.Validate(Scheduler.Engine);
        _unevenWork = index => _values[index] = BenchmarkHelper.UnevenLoad((uint)index);
    }

    internal static void NoWorkJobs() => Scheduler.ParallelFor(0, ItemCount, static _ => { });

    internal ulong UnevenWorkJobs()
    {
        Scheduler.ParallelFor(0, ItemCount, _unevenWork);
        return _values[0] ^ ((ulong)_values[ItemCount / 2] << 32) ^ _values[^1];
    }

    internal static ulong RunValidation(BenchmarkSchedulerMode mode)
    {
        using var scenario = new SchedulerBenchmarkScenario(mode);
        NoWorkJobs();
        scenario.UnevenWorkJobs();
        return scenario.Checksum();
    }

    public void Dispose() => Scheduler.Dispose();

    private ulong Checksum()
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var checksum = offset;
        foreach (var value in _values)
        {
            checksum = (checksum ^ value) * 1_099_511_628_211UL;
        }

        return checksum;
    }

}
