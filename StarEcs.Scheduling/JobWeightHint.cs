namespace StarEcs.Scheduling;

/// <summary>
/// How heavy one index of a job's work is (lock-free job completion spec C11); for a query, one entity's. The scheduler sizes the job's initial ranges and steal-poll blocks from it, so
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

    /// <summary>The largest query batch: one aligned 256-slot block, whose mask is one AVX2 operation (batched queries spec D1).</summary>
    internal const int MaximumQueryBatchSize = 256;

    /// <summary>
    /// The fewest entities a query runs between steal polls: 32 words of 64, the block every query used before weight hints, so no hint or batch size makes
    /// a query poll more often (lock-free job completion spec D19).
    /// </summary>
    internal const int MinimumQueryBlockEntities = 2_048;

    /// <summary>
    /// The granularity for a query with <paramref name="weight"/>, whose indices are batches of <paramref name="batchSize"/> entities (batched queries spec
    /// C2). The minimum range length is scaled from entities to batches, keeping at least one; the block is scaled too but never covers fewer than
    /// <see cref="MinimumQueryBlockEntities"/>.
    /// </summary>
    internal static JobGranularity ForQueryBatches(JobWeightHint weight, int batchSize)
    {
        if (batchSize <= 0 || batchSize > MaximumQueryBatchSize || !int.IsPow2(batchSize))
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "A query batch is a power of two from 1 to 256 entities.");
        }

        var elements = For(weight);
        return new(Math.Max(MinimumQueryBlockEntities, elements.BlockSize) / batchSize, Math.Max(1, elements.MinimumRangeLength / batchSize));
    }
}
