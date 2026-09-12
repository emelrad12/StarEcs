using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using HistoricalScheduler = StarEcs.StarSchedulerVariants.DirectThread.DirectThreadScheduler;

namespace StarEcs.Benchmarks.Implementations.DirectThreadScheduler;

internal sealed unsafe class DirectThreadSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly HistoricalScheduler _scheduler;

    internal DirectThreadSchedulerBenchmark(int workerCount)
    {
        _scheduler = new(workerCount);
        WorkerThreadPriority.SetHighest(_scheduler, _scheduler.WorkerCount);
    }

    public int WorkerCount => _scheduler.WorkerCount;

    public string AffinityDescription => _scheduler.AffinityDescription;

    public BenchmarkMeasurement RunAndWait(int jobCount, BenchmarkWorkload workload)
    {
        var startedAt = Stopwatch.GetTimestamp();

        ScheduleIteration(jobCount, workload);
        _scheduler.CompleteAllScheduled();

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, jobCount);
    }

    public BenchmarkMeasurement RunInFlightWindow(int jobCount, BenchmarkWorkload workload, int trialCount)
    {
        var startedAt = Stopwatch.GetTimestamp();

        for (var trial = 0; trial < trialCount; trial++)
        {
            ScheduleIteration(jobCount, workload);
        }

        _scheduler.CompleteAllScheduled();

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, checked(jobCount * trialCount));
    }

    public void Dispose()
    {
        _scheduler.Dispose();
    }

    private static void Execute(nint state)
    {
        var index = (int)(state >> 1);
        var workload = (BenchmarkWorkload)(state & 1);
        BenchmarkWork.Execute(index, workload);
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

    private void ScheduleIteration(int jobCount, BenchmarkWorkload workload)
    {
        for (var index = 0; index < jobCount; index++)
        {
            var state = ((nint)index << 1) | (nint)workload;
            while (!_scheduler.TrySchedule(&Execute, state))
            {
                LowPowerPause();
            }
        }
    }
}
