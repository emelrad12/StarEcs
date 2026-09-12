using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using HistoricalScheduler = StarEcs.StarSchedulerVariants.DirectThread.DirectThreadScheduler;

namespace StarEcs.Benchmarks.Implementations.DirectThreadScheduler;

internal sealed unsafe class DirectThreadSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly HistoricalScheduler _scheduler;

    internal DirectThreadSchedulerBenchmark(int workerCount, int queueCapacity)
    {
        _scheduler = new(workerCount, queueCapacity);
        WorkerThreadPriority.SetHighest(_scheduler, _scheduler.WorkerCount);
    }

    public int WorkerCount => _scheduler.WorkerCount;

    internal int QueueCapacity => _scheduler.QueueCapacity;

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

    private static void LowPowerPause()
    {
        if (X86Base.IsSupported)
        {
            X86Base.Pause();
            return;
        }

        Thread.SpinWait(1);
    }

    private void ScheduleIteration(int jobCount, BenchmarkWorkload workload, int* remainingJobs)
    {
        for (var index = 0; index < jobCount; index++)
        {
            while (!_scheduler.TrySchedule(index, index + 1, &Execute, (nint)workload, remainingJobs))
            {
                LowPowerPause();
            }
        }
    }
}
