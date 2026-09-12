using System.Diagnostics;
using ExperimentalScheduler = StarEcs.StarSchedulerVariants.ConcurrentQueue.ConcurrentQueueScheduler;

namespace StarEcs.Benchmarks.Implementations.ConcurrentQueueScheduler;

internal sealed unsafe class ConcurrentQueueSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly ExperimentalScheduler _scheduler;

    internal ConcurrentQueueSchedulerBenchmark(int workerCount)
    {
        _scheduler = new(workerCount);
        WorkerThreadPriority.SetHighest(_scheduler, workerCount);
    }

    public BenchmarkMeasurement Run(int jobCount, BenchmarkWorkload workload)
    {
        var remainingJobs = jobCount;
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var processAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var startedAt = Stopwatch.GetTimestamp();

        for (var index = 0; index < jobCount; index++)
        {
            _scheduler.Schedule(index, index + 1, &Execute, (nint)workload, &remainingJobs);
        }

        _scheduler.Complete(&remainingJobs);

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var processAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - processAllocatedBefore;
        return new(elapsed, allocatedBytes, processAllocatedBytes, jobCount);
    }

    public void Dispose()
    {
        _scheduler.Dispose();
    }

    private static void Execute(int start, int end, nint context)
    {
        var workload = (BenchmarkWorkload)context;
        for (var index = start; index < end; index++)
        {
            BenchmarkWork.Execute(index, workload);
        }
    }
}
