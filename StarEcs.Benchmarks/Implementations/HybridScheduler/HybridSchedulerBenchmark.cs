using System.Diagnostics;
using ExperimentalScheduler = StarEcs.StarSchedulerVariants.Hybrid.HybridScheduler;

namespace StarEcs.Benchmarks.Implementations.HybridScheduler;

internal sealed unsafe class HybridSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly ExperimentalScheduler _scheduler;

    internal HybridSchedulerBenchmark(int workerCount, int directQueueCapacity)
    {
        _scheduler = new(workerCount, directQueueCapacity);
        WorkerThreadPriority.SetHighest(_scheduler.Direct, _scheduler.DirectWorkerCount);
        WorkerThreadPriority.SetHighest(_scheduler.Overflow, _scheduler.OverflowWorkerCount);
    }

    public int WorkerCount => _scheduler.WorkerCount;

    internal int DirectQueueCapacity => _scheduler.DirectQueueCapacity;

    public string AffinityDescription => _scheduler.AffinityDescription;

    public BenchmarkMeasurement RunAndWait(int jobCount, BenchmarkWorkload workload)
    {
        var remainingJobs = jobCount;
        var startedAt = Stopwatch.GetTimestamp();

        ScheduleIteration(jobCount, workload, &remainingJobs);
        _scheduler.Complete(&remainingJobs);

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, jobCount);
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

    private void ScheduleIteration(int jobCount, BenchmarkWorkload workload, int* remainingJobs)
    {
        for (var index = 0; index < jobCount; index++)
        {
            _scheduler.Schedule(index, index + 1, &Execute, (nint)workload, remainingJobs);
        }
    }
}
