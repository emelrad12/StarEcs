using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StarEcs.Scheduling;
using ProductionScheduler = StarEcs.Scheduling.Scheduler;

namespace StarEcs.Benchmarks.Workloads;

public enum FrameScenarioKind
{
    MovementAndPhysics,
    CrowdedCombat,
    AgentAi,
    Economy,
    RenderPreparation,
}

internal readonly unsafe struct FrameStage
{
    private readonly delegate* managed<int, int, nint, void> _execute;

    internal FrameStage(
        string name,
        int itemCount,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int stealPollInterval = ProductionScheduler.DefaultStealPollInterval)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (itemCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itemCount));
        }

        if (execute == null)
        {
            throw new ArgumentNullException(nameof(execute));
        }

        if (stealPollInterval <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stealPollInterval));
        }

        Name = name;
        ItemCount = itemCount;
        _execute = execute;
        Context = context;
        StealPollInterval = stealPollInterval;
    }

    internal string Name { get; }

    internal int ItemCount { get; }

    internal nint Context { get; }

    internal int StealPollInterval { get; }

    internal nint ExecuteAddress => (nint)_execute;

    internal delegate* managed<int, int, nint, void> Execute => _execute;
}

internal abstract unsafe class FrameScenario
{
    internal abstract FrameScenarioKind Kind { get; }

    internal abstract ReadOnlySpan<FrameStage> Stages { get; }

    internal abstract int StateSizeInBytes { get; }

    internal int ItemsPerFrame
    {
        get
        {
            var total = 0;
            foreach (var stage in Stages)
            {
                total = checked(total + stage.ItemCount);
            }

            return total;
        }
    }

    internal abstract ulong Sample();

    internal abstract ulong StateHash();
}

internal static unsafe class FrameRunner
{
    internal static ulong Run(ProductionScheduler scheduler, FrameScenario scenario)
    {
        foreach (var stage in scenario.Stages)
        {
            scheduler.RunRange(
                0,
                stage.ItemCount,
                stage.Execute,
                stage.Context,
                stage.StealPollInterval);
        }

        return scenario.Sample();
    }
}

internal static class FrameScenarioFactory
{
    internal static FrameScenario Create(FrameScenarioKind kind)
    {
        return kind switch
        {
            FrameScenarioKind.MovementAndPhysics => new MovementAndPhysicsScenario(),
            FrameScenarioKind.CrowdedCombat => new CrowdedCombatScenario(),
            FrameScenarioKind.AgentAi => new AgentAiScenario(),
            FrameScenarioKind.Economy => new EconomyScenario(),
            FrameScenarioKind.RenderPreparation => new RenderPreparationScenario(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }
}

internal static unsafe class BenchmarkData
{
    internal static T[] Allocate<T>(int length)
        where T : unmanaged
    {
        return GC.AllocateUninitializedArray<T>(length, pinned: true);
    }

    internal static T* Pointer<T>(T[] values)
        where T : unmanaged
    {
        return (T*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(values));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Unit(int index, uint salt)
    {
        var value = unchecked(((uint)index * 0x9E37_79B9u) + salt);
        value ^= value >> 16;
        value *= 0x7FEB_352Du;
        value ^= value >> 15;
        value *= 0x846C_A68Bu;
        value ^= value >> 16;
        return (value & 0x00FF_FFFF) * (1f / 16_777_215f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Signed(int index, uint salt) => (Unit(index, salt) * 2f) - 1f;

    internal static ulong Hash<T>(ulong hash, T* values, int length)
        where T : unmanaged
    {
        var bytes = new ReadOnlySpan<byte>(values, checked(length * sizeof(T)));
        foreach (var value in bytes)
        {
            hash = (hash ^ value) * 1_099_511_628_211UL;
        }

        return hash;
    }

    internal static ulong Sample(float* values, int length)
    {
        var first = (uint)BitConverter.SingleToInt32Bits(values[0]);
        var middle = (uint)BitConverter.SingleToInt32Bits(values[length / 2]);
        var last = (uint)BitConverter.SingleToInt32Bits(values[length - 1]);
        return first | ((ulong)middle << 21) ^ ((ulong)last << 42);
    }
}
