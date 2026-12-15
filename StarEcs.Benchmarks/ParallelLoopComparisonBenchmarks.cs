using System.Collections.Concurrent;
using BenchmarkDotNet.Attributes;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

/// <summary>Which per-element work a loop comparison runs: <see cref="Light"/> adds one (memory-bound), <see cref="Heavy"/> runs <see cref="BenchmarkHelper.FixedLoad(uint)"/>.</summary>
public enum LoopWork
{
    Light,
    Heavy,
}

/// <summary>
/// The weight a loop declares: the one nearest its single-threaded runtime (runtime weight hints spec D1). Light work costs about a nanosecond an element and
/// heavy work about 50, so ten thousand light elements are Small, a million Large; ten thousand heavy elements are Large, a million Huge.
/// </summary>
internal static class LoopWorkWeights
{
    internal static JobWeightHint Of(LoopWork work, int count) => (work, count <= 10_000) switch
    {
        (LoopWork.Light, true) => JobWeightHint.Small,
        (LoopWork.Light, false) => JobWeightHint.Large,
        (_, true) => JobWeightHint.Large,
        _ => JobWeightHint.Huge,
    };
}

/// <summary>
/// The scheduler and the ECS against the .NET parallel loops on the same work: each case writes <c>output[i] = f(input[i])</c> for <see cref="Count"/> elements.
/// The pairs that match in shape are <see cref="ParallelFor"/> with <see cref="SchedulerParallelFor"/> (a delegate call per element) and
/// <see cref="ParallelForEachRanges"/> with <see cref="SchedulerRangeJob"/> (one loop per range); <see cref="EcsQuery"/> runs a generated query over
/// <see cref="Count"/> entities. Each case sets up only what it uses, so the .NET cases run without the scheduler's workers and the scheduler cases without
/// thread-pool work. Validated by <see cref="Validate"/>.
/// </summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
public class ParallelLoopComparisonBenchmarks
{
    private const string NetCases = nameof(ParallelFor) + "," + nameof(ParallelForEachRanges);
    private const string SchedulerCases = nameof(SchedulerParallelFor) + "," + nameof(SchedulerRangeJob);

    private LoopArrays _arrays = null!;
    private IDisposable? _world;
    private JobGroup? _group;
    private int _setupThreadId;

    [Params(10_000, 1_000_000)]
    public int Count { get; set; }

    [Params(LoopWork.Light, LoopWork.Heavy)]
    public LoopWork Work { get; set; }

    [GlobalSetup(Targets = [nameof(ParallelFor), nameof(ParallelForEachRanges)])]
    public void SetupNet() => _arrays = new(Count, Work);

    [GlobalSetup(Targets = [nameof(SchedulerParallelFor), nameof(SchedulerRangeJob)])]
    public void SetupScheduler()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        _arrays = new(Count, Work);
        Scheduler.Initialize(SchedulerThreadingMode.MultiThreaded);
        _group = Scheduler.CreateJobGroup();
    }

    [GlobalSetup(Target = nameof(EcsQuery))]
    public void SetupEcs()
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerThreadingMode.MultiThreaded);
        _world = Ecs.CreateWorld<LoopComparisonWorld>();
        EcsJobWorkload.Populate<LoopComparisonWorld>(Count);
    }

    [Benchmark(Baseline = true)]
    public uint ParallelFor()
    {
        Parallel.For(0, Count, _arrays.Body);
        return _arrays.Result;
    }

    [Benchmark]
    public uint ParallelForEachRanges()
    {
        Parallel.ForEach(Partitioner.Create(0, Count), _arrays.RangeBody);
        return _arrays.Result;
    }

    [Benchmark]
    public uint SchedulerParallelFor()
    {
        Scheduler.ParallelFor(0, Count, _arrays.Body, LoopWorkWeights.Of(Work, Count));
        return _arrays.Result;
    }

    [Benchmark]
    public uint SchedulerRangeJob()
    {
        Scheduler.ScheduleRange(_group!, new LoopRangeJob(_arrays), 0, Count, LoopWorkWeights.Of(Work, Count)).Complete();
        return _arrays.Result;
    }

    [Benchmark]
    public uint EcsQuery()
    {
        LoopComparisonQueries.Schedule(Work, Count).Complete();
        var output = GeneratedQuery.GetComponents<LoopComparisonWorld, SimpleJobEntity, SimpleJobOutput>();
        return output[0].Value + output[Count - 1].Value;
    }

    [GlobalCleanup(Targets = [nameof(SchedulerParallelFor), nameof(SchedulerRangeJob)])]
    public void CleanupScheduler()
    {
        ThrowIfOtherThread();
        _group!.CompleteAndClose();
        Scheduler.Dispose();
    }

    [GlobalCleanup(Target = nameof(EcsQuery))]
    public void CleanupEcs()
    {
        ThrowIfOtherThread();
        _world!.Dispose();
        Ecs.Dispose();
    }

    /// <summary>Every case, in every work kind, writes the same output for the same input.</summary>
    internal static void Validate()
    {
        foreach (var work in Enum.GetValues<LoopWork>())
        {
            foreach (var count in new[] { 1_000, 100_000 })
            {
                var expected = new LoopArrays(count, work).Expected();
                Check("Parallel.For", work, count, expected, arrays => Parallel.For(0, count, arrays.Body));
                Check("Parallel.ForEach ranges", work, count, expected, arrays => Parallel.ForEach(Partitioner.Create(0, count), arrays.RangeBody));
                Scheduler.Initialize(SchedulerThreadingMode.MultiThreaded);
                try
                {
                    var group = Scheduler.CreateJobGroup();
                    try
                    {
                        Check("Scheduler.ParallelFor", work, count, expected, arrays => Scheduler.ParallelFor(0, count, arrays.Body, LoopWorkWeights.Of(work, count)));
                        Check("scheduler range job", work, count, expected, arrays => Scheduler.ScheduleRange(group, new LoopRangeJob(arrays), 0, count, LoopWorkWeights.Of(work, count)).Complete());
                    }
                    finally { group.CompleteAndClose(); }
                }
                finally { Scheduler.Dispose(); }

                CheckEcs(work, count, expected);
            }
        }
    }

    private static void Check(string name, LoopWork work, int count, ulong expected, Action<LoopArrays> run)
    {
        var arrays = new LoopArrays(count, work);
        run(arrays);
        if (arrays.Checksum() != expected)
        {
            throw new InvalidOperationException($"{name} wrote the wrong output for {count} {work} elements: {arrays.Checksum()} != {expected}.");
        }
    }

    private static void CheckEcs(LoopWork work, int count, ulong expected)
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerThreadingMode.MultiThreaded);
        try
        {
            using var world = Ecs.CreateWorld<LoopComparisonWorld>();
            EcsJobWorkload.Populate<LoopComparisonWorld>(count);
            LoopComparisonQueries.Schedule(work, count).Complete();
            var output = GeneratedQuery.GetComponents<LoopComparisonWorld, SimpleJobEntity, SimpleJobOutput>();
            ulong checksum = 0;
            for (var index = 0; index < count; index++)
            {
                checksum += output[index].Value;
            }

            if (checksum != expected)
            {
                throw new InvalidOperationException($"The ECS query wrote the wrong output for {count} {work} elements: {checksum} != {expected}.");
            }
        }
        finally { Ecs.Dispose(); }
    }

    private void ThrowIfOtherThread()
    {
        if (_setupThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Benchmark setup and cleanup must run on the same thread.");
        }
    }
}

/// <summary>The input and output arrays of the non-ECS loop cases, and their per-element and per-range bodies.</summary>
internal sealed class LoopArrays
{
    private readonly uint[] _input;
    private readonly uint[] _output;
    private readonly bool _heavy;

    internal LoopArrays(int count, LoopWork work)
    {
        _input = new uint[count];
        _output = new uint[count];
        _heavy = work == LoopWork.Heavy;
        for (var index = 0; index < count; index++)
        {
            _input[index] = (uint)index;
        }

        Body = _heavy ? index => _output[index] = BenchmarkHelper.FixedLoad(_input[index]) : index => _output[index] = _input[index] + 1;
        RangeBody = range => Run(range.Item1, range.Item2);
    }

    internal Action<int> Body { get; }

    internal Action<Tuple<int, int>> RangeBody { get; }

    internal uint Result => _output[0] + _output[^1];

    internal void Run(int start, int end)
    {
        var input = _input;
        var output = _output;
        if (_heavy)
        {
            for (var index = start; index < end; index++) output[index] = BenchmarkHelper.FixedLoad(input[index]);
        }
        else
        {
            for (var index = start; index < end; index++) output[index] = input[index] + 1;
        }
    }

    internal ulong Expected()
    {
        ulong checksum = 0;
        foreach (var value in _input)
        {
            checksum += _heavy ? BenchmarkHelper.FixedLoad(value) : value + 1;
        }

        return checksum;
    }

    internal ulong Checksum()
    {
        ulong checksum = 0;
        foreach (var value in _output)
        {
            checksum += value;
        }

        return checksum;
    }
}

internal readonly struct LoopRangeJob(LoopArrays arrays) : IRangeJob
{
    public void ExecuteRange(int start, int end) => arrays.Run(start, end);
}

public readonly struct LoopComparisonWorld : IWorld;

/// <summary>The loop work as queries, one per weight <see cref="LoopWorkWeights"/> gives it, since a query's weight is a constant of its attribute.</summary>
public static partial class LoopComparisonQueries
{
    internal static JobHandle Schedule(LoopWork work, int count) => LoopWorkWeights.Of(work, count) switch
    {
        JobWeightHint.Small => LightSmallQuery<LoopComparisonWorld>(),
        JobWeightHint.Large when work == LoopWork.Light => LightLargeQuery<LoopComparisonWorld>(),
        JobWeightHint.Large => HeavyLargeQuery<LoopComparisonWorld>(),
        _ => HeavyHugeQuery<LoopComparisonWorld>(),
    };

    [Query(typeof(SimpleJobEntity), Weight = JobWeightHint.Small)]
    private static void LightSmall(in SimpleJobInput input, ref SimpleJobOutput output) => output.Value = input.Value + 1;

    [Query(typeof(SimpleJobEntity), Weight = JobWeightHint.Large)]
    private static void LightLarge(in SimpleJobInput input, ref SimpleJobOutput output) => output.Value = input.Value + 1;

    [Query(typeof(SimpleJobEntity), Weight = JobWeightHint.Large)]
    private static void HeavyLarge(in SimpleJobInput input, ref SimpleJobOutput output) => output.Value = BenchmarkHelper.FixedLoad(input.Value);

    [Query(typeof(SimpleJobEntity), Weight = JobWeightHint.Huge)]
    private static void HeavyHuge(in SimpleJobInput input, ref SimpleJobOutput output) => output.Value = BenchmarkHelper.FixedLoad(input.Value);
}
