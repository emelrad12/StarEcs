using System.Runtime.CompilerServices;
using ConcurrentScheduler = StarEcs.StarSchedulerVariants.ConcurrentQueue.ConcurrentQueueScheduler;
using DirectScheduler = StarEcs.StarSchedulerVariants.DirectThread.DirectThreadScheduler;
using StarEcs.StarSchedulerVariants.DirectThread;

namespace StarEcs.StarSchedulerVariants.Hybrid;

internal sealed unsafe class HybridScheduler : IDisposable
{
    private readonly DirectScheduler _direct;
    private readonly ConcurrentScheduler _overflow;
    private readonly ThreadAffinityTarget? _overflowAffinityTarget;

    internal HybridScheduler(
        int workerCount,
        int directQueueCapacity = DirectMailboxStorage.DefaultCapacity)
        : this(workerCount, directQueueCapacity, overflowWorkerCountOverride: null)
    {
    }

    internal HybridScheduler(
        int directWorkerCount,
        int directQueueCapacity,
        int overflowWorkerCount)
        : this(directWorkerCount, directQueueCapacity, (int?)overflowWorkerCount)
    {
    }

    private HybridScheduler(
        int directWorkerCount,
        int directQueueCapacity,
        int? overflowWorkerCountOverride)
    {
        if (overflowWorkerCountOverride < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(overflowWorkerCountOverride));
        }

        _direct = new(directWorkerCount, directQueueCapacity);

        try
        {
            _overflowAffinityTarget = overflowWorkerCountOverride.HasValue
                ? null
                : _direct.OverflowAffinityTarget;

            var overflowWorkerCount = overflowWorkerCountOverride
                ?? _overflowAffinityTarget?.LogicalProcessorCount
                ?? 0;

            _overflow = new(
                overflowWorkerCount == 0 ? -1 : overflowWorkerCount,
                _overflowAffinityTarget);
            _direct.AttachOverflow(_overflow);
        }
        catch
        {
            _direct.Dispose();
            throw;
        }
    }

    internal DirectScheduler Direct => _direct;

    internal ConcurrentScheduler Overflow => _overflow;

    internal int DirectWorkerCount => _direct.WorkerCount;

    internal int DirectQueueCapacity => _direct.QueueCapacity;

    internal int OverflowWorkerCount => _overflow.WorkerCount;

    internal int WorkerCount => DirectWorkerCount + OverflowWorkerCount;

    internal int OverflowPendingJobCount => _overflow.PendingJobCount;

    internal string AffinityDescription => _overflowAffinityTarget is { } target
        ? $"direct [{_direct.AffinityDescription}]; overflow group {target.Group}, mask 0x{target.ProcessorMask:X}"
        : $"direct [{_direct.AffinityDescription}]; overflow has no dedicated workers";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Schedule(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int* remainingJobs)
    {
        if (_direct.TrySchedule(start, end, execute, context, remainingJobs))
        {
            return;
        }

        _overflow.Schedule(start, end, execute, context, remainingJobs);
    }

    internal void Complete(int* remainingJobs)
    {
        List<Exception>? exceptions = null;

        try
        {
            _overflow.Complete(remainingJobs);
        }
        catch (AggregateException exception)
        {
            exceptions = [.. exception.InnerExceptions];
        }

        try
        {
            _direct.Complete(remainingJobs);
        }
        catch (AggregateException exception)
        {
            exceptions ??= [];
            exceptions.AddRange(exception.InnerExceptions);
        }

        if (exceptions is not null)
        {
            throw new AggregateException(exceptions);
        }
    }

    public void Dispose()
    {
        try
        {
            _overflow.Dispose();
        }
        finally
        {
            _direct.Dispose();
        }
    }
}
