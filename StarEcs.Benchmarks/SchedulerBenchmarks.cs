using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Perfolizer.Mathematics.OutlierDetection;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

[MemoryDiagnoser]
[MedianColumn]
[MinColumn]
[MaxColumn]
[Outliers(OutlierMode.DontRemove)]
[SimpleJob(RunStrategy.Monitoring, launchCount: 1, warmupCount: 2, iterationCount: 5, invocationCount: 1)]
public sealed class SchedulerBenchmarks
{
    private SchedulerBenchmarkScenario _scenario = null!;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup() => _scenario = new(SchedulerMode);

    [Benchmark]
    public void NoWorkJobs() => _scenario.NoWorkJobs();

    [Benchmark]
    public ulong UnevenWorkJobs() => _scenario.UnevenWorkJobs();

    [GlobalCleanup]
    public void Cleanup() => _scenario.Dispose();
}

internal sealed unsafe class SchedulerBenchmarkScenario : IDisposable
{
    private const int ItemCount = 65_536;
    private readonly Scheduler _scheduler;
    private readonly uint[] _values = GC.AllocateUninitializedArray<uint>(ItemCount, pinned: true);
    private readonly uint* _valuesPointer;

    internal SchedulerBenchmarkScenario(BenchmarkSchedulerMode mode)
    {
        _scheduler = new(mode.Features());
        mode.Validate(_scheduler);
        _valuesPointer = (uint*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_values));
    }

    internal void NoWorkJobs() => _scheduler.RunRange(0, ItemCount, &NoWork, 0);

    internal ulong UnevenWorkJobs()
    {
        _scheduler.RunRange(0, ItemCount, &UnevenWork, (nint)_valuesPointer);
        return _values[0] ^ ((ulong)_values[ItemCount / 2] << 32) ^ _values[^1];
    }

    internal static ulong RunValidation(BenchmarkSchedulerMode mode)
    {
        using var scenario = new SchedulerBenchmarkScenario(mode);
        scenario.NoWorkJobs();
        scenario.UnevenWorkJobs();
        return scenario.Checksum();
    }

    public void Dispose() => _scheduler.Dispose();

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

    private static void NoWork(int start, int end, nint context)
    {
    }

    private static void UnevenWork(int start, int end, nint context)
    {
        var values = (uint*)context;
        for (var index = start; index < end; index++)
        {
            values[index] = BenchmarkHelper.UnevenLoad((uint)index);
        }
    }
}
