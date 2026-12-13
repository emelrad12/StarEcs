namespace StarEcs.Scheduling;

/// <summary>
/// How heavy one index of a job's work is (lock-free job completion spec C11). The scheduler sizes the job's initial ranges and steal-poll blocks from it, so
/// that light work is handed over in large pieces and heavy work in small ones. Nothing is measured at runtime.
/// </summary>
public enum JobWeightHint
{
    /// <summary>A few instructions per index, such as adding one.</summary>
    Tiny,

    Small,

    /// <summary>The default.</summary>
    Medium,

    Large,

    /// <summary>Expensive work per index.</summary>
    Huge,
}

/// <summary>
/// How a job is cut up: the indices a worker runs between checks for steal requests, and the fewest indices an initial range may have. A job gets
/// <c>clamp(indices / MinimumRangeLength, 1, workers)</c> initial ranges, and a job with one range runs on the calling thread (C11, D10).
/// </summary>
internal readonly record struct JobGranularity(int BlockSize, int MinimumRangeLength)
{
    /// <summary>One index per range and per block, whatever the weight: for jobs whose indices are tickets, one per worker.</summary>
    internal static JobGranularity PerIndex => new(1, 1);

    /// <summary>The granularity for <paramref name="weight"/>, in elements.</summary>
    internal static JobGranularity For(JobWeightHint weight) => weight switch
    {
        JobWeightHint.Tiny => new(2_048, 1_000),
        JobWeightHint.Small => new(512, 200),
        JobWeightHint.Medium => new(32, 25),
        JobWeightHint.Large => new(8, 5),
        JobWeightHint.Huge => new(1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(weight), weight, "Unknown job weight hint."),
    };

    /// <summary>Entities in one word of a query's bit arrays; a query's indices are words.</summary>
    internal const int EntitiesPerQueryWord = 64;

    /// <summary>The fewest words a query runs between steal polls, which is the block every query used before weight hints, so no hint makes a query poll more often.</summary>
    internal const int MinimumQueryBlockWords = 32;

    /// <summary>
    /// The granularity for a query with <paramref name="weight"/>, whose indices are 64-entity words. The minimum range length is scaled from entities to
    /// words, keeping at least one; the block is scaled too but never falls below <see cref="MinimumQueryBlockWords"/>.
    /// </summary>
    internal static JobGranularity ForQueryWords(JobWeightHint weight)
    {
        var elements = For(weight);
        return new(Math.Max(MinimumQueryBlockWords, elements.BlockSize / EntitiesPerQueryWord), Math.Max(1, elements.MinimumRangeLength / EntitiesPerQueryWord));
    }
}
