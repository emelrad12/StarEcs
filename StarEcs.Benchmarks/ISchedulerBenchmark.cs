namespace StarEcs.Benchmarks;

internal interface ISchedulerBenchmark : IDisposable
{
    BenchmarkMeasurement RunAndWait(int jobCount, BenchmarkWorkload workload);

    BenchmarkMeasurement RunInFlightWindow(int jobCount, BenchmarkWorkload workload, int trialCount);
}
