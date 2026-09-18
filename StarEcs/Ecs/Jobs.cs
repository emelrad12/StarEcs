namespace StarEcs;

public readonly struct JobHandle
{
    private readonly JobState? _state;

    internal JobHandle(JobState state)
    {
        _state = state;
    }

    public bool IsCompleted => throw new NotSupportedException("Phase 3 job handles are not implemented.");

    public void Complete() => throw new NotSupportedException("Phase 3 job handles are not implemented.");

    public ValueTask Async() => throw new NotSupportedException("Phase 3 job handles are not implemented.");
}

internal abstract class JobState
{
}

internal abstract class JobState<TWorld> : JobState
{
    protected JobState(PermissionRequest[] permissions)
    {
        Permissions = permissions;
    }

    internal bool HasAsyncCompletion => throw new NotSupportedException("Phase 3 asynchronous completion is not implemented.");

    internal PermissionRequest[] Permissions { get; }

    protected abstract void ExecuteRange(int start, int end);
}

internal static class JobScheduler
{
    internal static JobHandle Schedule<TWorld>(JobState<TWorld> state, int start, int end, int stealPollInterval = Scheduling.Scheduler.DefaultStealPollInterval) =>
        throw new NotSupportedException("Phase 3 job scheduling is not implemented.");
}
