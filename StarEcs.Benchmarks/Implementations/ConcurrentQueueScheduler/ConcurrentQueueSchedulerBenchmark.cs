using System.Diagnostics;
using ExperimentalScheduler = StarEcs.StarSchedulerVariants.ConcurrentQueue.ConcurrentQueueScheduler;

namespace StarEcs.Benchmarks.Implementations.ConcurrentQueueScheduler;

internal sealed unsafe class ConcurrentQueueSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly ExperimentalScheduler _scheduler;

    internal ConcurrentQueueSchedulerBenchmark(int workerCount)
    {
        _scheduler = new(workerCount);
        WorkerThreadPriority.SetHighest(_scheduler, _scheduler.WorkerCount);
        WorkerCount = _scheduler.WorkerCount;
    }

    public int WorkerCount { get; }

    public string AffinityDescription => "Unrestricted";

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
