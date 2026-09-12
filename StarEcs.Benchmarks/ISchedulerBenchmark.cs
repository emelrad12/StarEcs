namespace StarEcs.Benchmarks;

internal interface ISchedulerBenchmark : IDisposable
{
    int WorkerCount { get; }

    string AffinityDescription { get; }

    BenchmarkMeasurement RunAndWait(int jobCount, BenchmarkWorkload workload);

    BenchmarkMeasurement RunInFlightWindow(int jobCount, BenchmarkWorkload workload, int trialCount);
}
