using System.Diagnostics;

namespace StarEcs.Benchmarks.Implementations.StarScheduler;

internal sealed unsafe class StarSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly global::StarEcs.StarScheduler _scheduler;

    internal StarSchedulerBenchmark(int workerCount)
    {
        _scheduler = new(workerCount);
        WorkerThreadPriority.SetHighest(_scheduler, workerCount);
    }

    public BenchmarkMeasurement RunAndWait(int jobCount, BenchmarkWorkload workload)
    {
        var remainingJobs = jobCount;
        var startedAt = Stopwatch.GetTimestamp();

        ScheduleIteration(jobCount, workload, &remainingJobs);
        _scheduler.Complete(&remainingJobs);

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, jobCount);
    }

    public BenchmarkMeasurement RunInFlightWindow(int jobCount, BenchmarkWorkload workload, int trialCount)
    {
        var remainingJobs = stackalloc int[trialCount];
        var startedAt = Stopwatch.GetTimestamp();

        for (var trial = 0; trial < trialCount; trial++)
        {
            remainingJobs[trial] = jobCount;
            ScheduleIteration(jobCount, workload, &remainingJobs[trial]);
        }

        for (var trial = 0; trial < trialCount; trial++)
        {
            _scheduler.Complete(&remainingJobs[trial]);
        }

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, checked(jobCount * trialCount));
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
