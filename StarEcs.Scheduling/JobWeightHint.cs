namespace StarEcs.Scheduling;

/// <summary>
/// How long a whole job is expected to take on one thread (runtime weight hints spec D1): for a query, its callback over every matched entity; for a loop,
/// the whole loop. The scheduler splits the job from that runtime alone, so a weight is only a name for a number (D2, C1). Unset, a job is <see cref="Huge"/>
/// (D3), so a heavy job is never kept on too few threads; a quick one that says <see cref="Tiny"/> runs on the calling thread.
/// </summary>
public enum JobWeightHint
{
    /// <summary>About 0.5 µs: runs on the calling thread.</summary>
    Tiny,

    /// <summary>About 8 µs.</summary>
    Small,

    /// <summary>About 60 µs.</summary>
    Medium,

    /// <summary>About 600 µs.</summary>
    Large,

    /// <summary>About 5 ms or more. The default.</summary>
    Huge,
}

/// <summary>
/// How a job is cut up, from its expected single-threaded runtime in nanoseconds (runtime weight hints spec C2–C4). <see cref="Runtime"/> is the only place a
/// weight is read; everything else takes the number, so a measured runtime can replace the table later (D4).
/// </summary>
internal static class JobSplit
{
    /// <summary>The cost of handing one range to another thread, fitted over 2–30 ranges on the development machine (C3, stage 0).</summary>
    internal const double HandoffNanoseconds = 300;

    /// <summary>The work a range runs between checks for steal requests (C4).</summary>
    internal const double PollNanoseconds = 1_000;

    /// <summary>The expected runtime a weight names (C1).</summary>
    internal static long Runtime(JobWeightHint weight) => weight switch
    {
        JobWeightHint.Tiny => 500,
        JobWeightHint.Small => 8_000,
        JobWeightHint.Medium => 60_000,
        JobWeightHint.Large => 600_000,
        JobWeightHint.Huge => 5_000_000,
        _ => throw new ArgumentOutOfRangeException(nameof(weight), weight, "Unknown job weight hint."),
    };

    /// <summary>
    /// The ranges a job of <paramref name="length"/> indices and <paramref name="nanoseconds"/> of work starts with: the count that minimizes
    /// <c>runtime / ranges + handoff × ranges</c>, rounded, from one up to the indices and the threads that can run them (C3). One range runs on the calling
    /// thread.
    /// </summary>
    internal static int GetRangeCount(long length, long nanoseconds, int threads)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nanoseconds);
        var best = Math.Round(Math.Sqrt(nanoseconds / HandoffNanoseconds), MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(best, 1, Math.Min(threads, length));
    }

    /// <summary>The indices a range runs between steal polls: about <see cref="PollNanoseconds"/> of work at the job's runtime per index, and at least one (C4).</summary>
    internal static int GetStealPollInterval(long length, long nanoseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nanoseconds);
        var indices = Math.Round(PollNanoseconds * length / nanoseconds, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(indices, 1, int.MaxValue);
    }
}
