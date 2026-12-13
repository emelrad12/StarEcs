namespace StarEcs.Scheduling;

/// <summary>
/// A scheduled job. Handles are not consumed (lock-free job completion spec X1): every copy reports completion once the job has finished, and a job's failure
/// is reported once, by the first of <see cref="Complete"/> on any copy, <see cref="JobGroup.ThrowPendingFailures"/> and group completion (X2). The default
/// handle is complete.
/// </summary>
public readonly struct JobHandle
{
    private readonly JobState _state;

    internal JobHandle(JobState state) => _state = state;

    /// <summary>Whether the job has finished, successfully or not.</summary>
    public bool IsCompleted => _state.IsNull || _state.IsCompleted;

    /// <summary>
    /// Waits for the job, running queued work meanwhile, and throws its failures as an <see cref="AggregateException"/> unless another observer has already
    /// reported them.
    /// </summary>
    public void Complete()
    {
        if (!_state.IsNull && _state.Complete() is { } failure)
        {
            throw failure;
        }
    }
}
