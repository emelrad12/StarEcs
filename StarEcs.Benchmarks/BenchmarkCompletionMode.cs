namespace StarEcs.Benchmarks;

internal enum BenchmarkCompletionMode
{
    WaitEveryTrial,
    FireTenThenWait,
}

internal static class BenchmarkPlan
{
    internal const int InFlightTrialCount = 10;
}
