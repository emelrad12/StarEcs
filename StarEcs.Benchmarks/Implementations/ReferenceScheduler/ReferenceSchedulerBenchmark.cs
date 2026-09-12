using System.Diagnostics;
using Schedulers;
using Schedulers.Utils;

namespace StarEcs.Benchmarks.Implementations.ReferenceScheduler;

internal sealed class ReferenceSchedulerBenchmark : ISchedulerBenchmark
{
    private readonly JobHandle[] _handles;
    private readonly ReusableJob[] _emptyJobs;
    private readonly JobScheduler _scheduler;
    private readonly ReusableJob[] _unevenJobs;

    internal ReferenceSchedulerBenchmark(int workerCount, int maximumJobCount)
    {
        _scheduler = new(workerCount);
        WorkerThreadPriority.SetHighest(_scheduler, workerCount);
        _handles = new JobHandle[checked(maximumJobCount * BenchmarkPlan.InFlightTrialCount)];
        _emptyJobs = CreateJobs(maximumJobCount, BenchmarkWorkload.Empty);
        _unevenJobs = CreateJobs(maximumJobCount, BenchmarkWorkload.Uneven);
    }

    public BenchmarkMeasurement RunAndWait(int jobCount, BenchmarkWorkload workload)
    {
        var jobs = workload == BenchmarkWorkload.Empty ? _emptyJobs : _unevenJobs;
        var handles = _handles.AsSpan(0, jobCount);
        var startedAt = Stopwatch.GetTimestamp();

        ScheduleAndFlush(jobs, handles);
        _scheduler.Wait(handles);

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, jobCount);
    }

    public BenchmarkMeasurement RunInFlightWindow(int jobCount, BenchmarkWorkload workload, int trialCount)
    {
        var jobs = workload == BenchmarkWorkload.Empty ? _emptyJobs : _unevenJobs;
        var startedAt = Stopwatch.GetTimestamp();

        for (var trial = 0; trial < trialCount; trial++)
        {
            var handles = _handles.AsSpan(trial * jobCount, jobCount);
            ScheduleAndFlush(jobs, handles);
        }

        for (var trial = 0; trial < trialCount; trial++)
        {
            _scheduler.Wait(_handles.AsSpan(trial * jobCount, jobCount));
        }

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        return new(elapsed, checked(jobCount * trialCount));
    }

    public void Dispose()
    {
        _scheduler.Dispose();
    }

    private static ReusableJob[] CreateJobs(int count, BenchmarkWorkload workload)
    {
        var jobs = new ReusableJob[count];
        for (var index = 0; index < count; index++)
        {
            jobs[index] = new(index, workload);
        }

        return jobs;
    }

    private void ScheduleAndFlush(ReusableJob[] jobs, Span<JobHandle> handles)
    {
        for (var index = 0; index < handles.Length; index++)
        {
            handles[index] = _scheduler.Schedule(jobs[index]);
        }

        _scheduler.Flush(handles);
    }

    private sealed class ReusableJob(int index, BenchmarkWorkload workload) : IJob
    {
        public void Execute()
        {
            BenchmarkWork.Execute(index, workload);
        }
    }
}
