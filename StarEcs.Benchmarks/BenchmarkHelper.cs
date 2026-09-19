using System.Numerics;
using System.Runtime.CompilerServices;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

public enum BenchmarkSchedulerMode
{
    SingleThreaded,
    Parallel,
}

internal sealed class BenchmarkHelper
{
    private long _contention;

    internal long Contention => Volatile.Read(ref _contention);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FixedLoad(uint input, ref uint output) => output = FixedLoad(input);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static uint FixedLoad(uint input)
    {
        var value = input;
        for (var iteration = 0; iteration < 24; iteration++)
        {
            value = Mix(value + (uint)iteration);
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void UnevenLoad(uint input, ref uint output) => output = UnevenLoad(input);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static uint UnevenLoad(uint input)
    {
        var value = input;
        var iterations = UnevenLoadIterations(input);
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            value = Mix(value + (uint)iteration);
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int UnevenLoadIterations(uint input)
    {
        var cluster = (int)((input >> 10) & 63);
        return cluster < 48 ? 4 : 4 + ((cluster - 47) * 32);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Combine(uint first, uint second, ref uint output) => output = first ^ BitOperations.RotateLeft(second, 13);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void InterlockedFighting(uint value) => Interlocked.Add(ref _contention, value & 1_023u);

    internal void Reset() => Volatile.Write(ref _contention, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Mix(uint value)
    {
        value ^= value >> 16;
        value *= 0x7FEB_352Du;
        value ^= value >> 15;
        value *= 0x846C_A68Bu;
        return value ^ (value >> 16);
    }
}

internal static class BenchmarkSchedulerModeExtensions
{
    internal static SchedulerFeatures Features(this BenchmarkSchedulerMode mode) => mode switch
    {
        BenchmarkSchedulerMode.SingleThreaded => SchedulerFeatures.SingleThreaded,
        BenchmarkSchedulerMode.Parallel => SchedulerFeatures.Direct | SchedulerFeatures.Concurrent,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    internal static void Validate(this BenchmarkSchedulerMode mode, Scheduler scheduler)
    {
        if (mode == BenchmarkSchedulerMode.SingleThreaded ? scheduler.WorkerCount != 0 : scheduler.WorkerCount == 0)
        {
            throw new InvalidOperationException($"Scheduler mode {mode} created {scheduler.WorkerCount} workers.");
        }
    }
}
