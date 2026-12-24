using System.Diagnostics.CodeAnalysis;
using BenchmarkDotNet.Attributes;

namespace StarEcs.Benchmarks;

[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
public class HandwrittenJobBenchmarks
{
    private HandwrittenJobScenario _scenario = null!;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup() => _scenario = new(100_000);

    [Benchmark]
    public uint SimpleJob_1() => _scenario.Run(SchedulerMode, 1);

    [Benchmark]
    public uint SimpleJob_10() => _scenario.Run(SchedulerMode, 10);

    [Benchmark]
    public uint SimpleJob_100() => _scenario.Run(SchedulerMode, 100);

    [Benchmark]
    public uint SimpleJob_1_000() => _scenario.Run(SchedulerMode, 1_000);

    [Benchmark]
    public uint SimpleJob_10_000() => _scenario.Run(SchedulerMode, 10_000);

    [Benchmark]
    public uint SimpleJob_100_000() => _scenario.Run(SchedulerMode, 100_000);
}

[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
[MedianColumn]
public class EcsJobBenchmarks
{
    [SuppressMessage("Performance", "CA1859", Justification = "Each entity count has its own world type.")]
    private IDisposable _world = null!;
    private int _setupThreadId;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup(Target = nameof(SimpleJob_1))]
    public void Setup1() => Setup<SimpleJobWorld1>(1);

    [GlobalSetup(Target = nameof(SimpleJob_10))]
    public void Setup10() => Setup<SimpleJobWorld10>(10);

    [GlobalSetup(Target = nameof(SimpleJob_100))]
    public void Setup100() => Setup<SimpleJobWorld100>(100);

    [GlobalSetup(Target = nameof(SimpleJob_1_000))]
    public void Setup1_000() => Setup<SimpleJobWorld1_000>(1_000);

    [GlobalSetup(Target = nameof(SimpleJob_10_000))]
    public void Setup10_000() => Setup<SimpleJobWorld10_000>(10_000);

    [GlobalSetup(Target = nameof(SimpleJob_100_000))]
    public void Setup100_000() => Setup<SimpleJobWorld100_000>(100_000);

    [Benchmark]
    public uint SimpleJob_1() => EcsJobWorkload.Run<SimpleJobWorld1>(1);

    [Benchmark]
    public uint SimpleJob_10() => EcsJobWorkload.Run<SimpleJobWorld10>(10);

    [Benchmark]
    public uint SimpleJob_100() => EcsJobWorkload.Run<SimpleJobWorld100>(100);

    [Benchmark]
    public uint SimpleJob_1_000() => EcsJobWorkload.Run<SimpleJobWorld1_000>(1_000);

    [Benchmark]
    public uint SimpleJob_10_000() => EcsJobWorkload.Run<SimpleJobWorld10_000>(10_000);

    [Benchmark]
    public uint SimpleJob_100_000() => EcsJobWorkload.Run<SimpleJobWorld100_000>(100_000);

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_setupThreadId != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Benchmark setup and cleanup must run on the same thread.");
        }

        _world.Dispose();
        Ecs.Dispose();
    }

    private void Setup<TWorld>(int count) where TWorld : struct, IWorld
    {
        _setupThreadId = Environment.CurrentManagedThreadId;
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(StarEcs.Scheduling.Scheduler.Engine);
        _world = Ecs.CreateWorld<TWorld>();
        EcsJobWorkload.Populate<TWorld>(count);
    }
}

internal sealed class HandwrittenJobScenario
{
    private readonly uint[] _input;
    private readonly uint[] _output;
    private readonly Action<int> _parallelWork;

    internal HandwrittenJobScenario(int count)
    {
        _input = new uint[count];
        _output = new uint[count];
        _parallelWork = Process;
        for (var index = 0; index < count; index++)
        {
            _input[index] = (uint)index;
        }
    }

    internal uint Run(BenchmarkSchedulerMode mode, int count)
    {
        if (mode == BenchmarkSchedulerMode.SingleThreaded)
        {
            for (var index = 0; index < count; index++)
            {
                Process(index);
            }
        }
        else
        {
            Parallel.For(0, count, _parallelWork);
        }

        return _output[0] + _output[count - 1];
    }

    internal ulong Checksum(int count)
    {
        ulong checksum = 0;
        for (var index = 0; index < count; index++)
        {
            checksum += _output[index];
        }

        return checksum;
    }

    private void Process(int index) => _output[index] = _input[index] + 1;
}

internal static class EcsJobWorkload
{
    internal static void Populate<TWorld>(int count) where TWorld : struct, IWorld
    {
        for (var index = 0; index < count; index++)
        {
            var entity = Ecs.Spawn<TWorld, SimpleJobEntity>().Commit();
            entity.Get<SimpleJobInput>().Value = (uint)index;
        }
    }

    internal static uint Run<TWorld>(int count) where TWorld : struct, IWorld
    {
        SimpleJobQueries.TransformQuery<TWorld>().Complete();
        var output = GeneratedQuery.GetComponents<TWorld, SimpleJobEntity, SimpleJobOutput>();
        return output[0].Value + output[count - 1].Value;
    }

    internal static ulong Checksum<TWorld>(int count) where TWorld : struct, IWorld
    {
        var output = GeneratedQuery.GetComponents<TWorld, SimpleJobEntity, SimpleJobOutput>();
        ulong checksum = 0;
        for (var index = 0; index < count; index++)
        {
            checksum += output[index].Value;
        }

        return checksum;
    }
}

internal static class JobStartBenchmarkValidation
{
    internal static ulong RunHandwritten(BenchmarkSchedulerMode mode, int count)
    {
        var scenario = new HandwrittenJobScenario(count);
        scenario.Run(mode, count);
        return scenario.Checksum(count);
    }

    internal static ulong RunEcs(BenchmarkSchedulerMode mode, int count) => count switch
    {
        1 => RunEcs<SimpleJobWorld1>(mode, count),
        10 => RunEcs<SimpleJobWorld10>(mode, count),
        100 => RunEcs<SimpleJobWorld100>(mode, count),
        1_000 => RunEcs<SimpleJobWorld1_000>(mode, count),
        10_000 => RunEcs<SimpleJobWorld10_000>(mode, count),
        100_000 => RunEcs<SimpleJobWorld100_000>(mode, count),
        _ => throw new ArgumentOutOfRangeException(nameof(count), count, null),
    };

    private static ulong RunEcs<TWorld>(BenchmarkSchedulerMode mode, int count) where TWorld : struct, IWorld
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, mode.Features());
        try
        {
            mode.Validate(StarEcs.Scheduling.Scheduler.Engine);
            using var world = Ecs.CreateWorld<TWorld>();
            EcsJobWorkload.Populate<TWorld>(count);
            EcsJobWorkload.Run<TWorld>(count);
            return EcsJobWorkload.Checksum<TWorld>(count);
        }
        finally { Ecs.Dispose(); }
    }
}

public readonly struct SimpleJobWorld1 : IWorld;
public readonly struct SimpleJobWorld10 : IWorld;
public readonly struct SimpleJobWorld100 : IWorld;
public readonly struct SimpleJobWorld1_000 : IWorld;
public readonly struct SimpleJobWorld10_000 : IWorld;
public readonly struct SimpleJobWorld100_000 : IWorld;

public partial struct SimpleJobEntity : IArchetype;

[Component, PartOf(typeof(SimpleJobEntity))]
public struct SimpleJobInput
{
    public uint Value;
}

[Component, PartOf(typeof(SimpleJobEntity))]
public struct SimpleJobOutput
{
    public uint Value;
}

public static partial class SimpleJobQueries
{
    [Query(typeof(SimpleJobEntity))]
    private static void Transform(in SimpleJobInput input, ref SimpleJobOutput output) => output.Value = input.Value + 1;
}
