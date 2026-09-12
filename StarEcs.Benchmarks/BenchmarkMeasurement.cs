namespace StarEcs.Benchmarks;

internal readonly record struct BenchmarkMeasurement(TimeSpan Elapsed, int JobCount)
{
    internal double JobsPerSecond => JobCount / Elapsed.TotalSeconds;

    internal double NanosecondsPerJob => Elapsed.TotalNanoseconds / JobCount;
}
