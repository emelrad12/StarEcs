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
        _handles = new JobHandle[maximumJobCount];
        _emptyJobs = CreateJobs(maximumJobCount, BenchmarkWorkload.Empty);
        _unevenJobs = CreateJobs(maximumJobCount, BenchmarkWorkload.Uneven);
    }

    public BenchmarkMeasurement Run(int jobCount, BenchmarkWorkload workload)
    {
        var jobs = workload == BenchmarkWorkload.Empty ? _emptyJobs : _unevenJobs;
        var handles = _handles.AsSpan(0, jobCount);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var processAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var startedAt = Stopwatch.GetTimestamp();

        for (var index = 0; index < jobCount; index++)
        {
            handles[index] = _scheduler.Schedule(jobs[index]);
        }

        _scheduler.Flush(handles);
        _scheduler.Wait(handles);

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var processAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - processAllocatedBefore;
        return new(elapsed, allocatedBytes, processAllocatedBytes, jobCount);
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

    private sealed class ReusableJob(int index, BenchmarkWorkload workload) : IJob
    {
        public void Execute()
        {
            BenchmarkWork.Execute(index, workload);
        }
    }
}
