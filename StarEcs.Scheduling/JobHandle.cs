using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

public readonly struct JobHandle
{
    private readonly JobState _state;

    internal JobHandle(JobState state) => _state = state;

    public bool IsCompleted => _state.IsNull || _state.IsCompleted;

    public JobAwaiter GetAwaiter() => new(_state);

    public void Complete()
    {
        if (!_state.IsNull && _state.Consume(onlyUnobserved: false, ignoreReleased: false) is { } failure)
        {
            throw failure;
        }
    }
}

public readonly struct JobAwaiter : ICriticalNotifyCompletion
{
    private readonly JobState _state;
    private readonly TaskAwaiter _signal;

    internal JobAwaiter(JobState state)
    {
        _state = state;
        _signal = (state.IsNull ? Task.CompletedTask : state.GetCompletionTask()).GetAwaiter();
    }

    public bool IsCompleted => _signal.IsCompleted;

    public void OnCompleted(Action continuation) => _signal.OnCompleted(continuation);

    public void UnsafeOnCompleted(Action continuation) => _signal.UnsafeOnCompleted(continuation);

    public void GetResult()
    {
        _signal.GetResult();
        if (!_state.IsNull && _state.Consume(onlyUnobserved: false, ignoreReleased: false) is { } failure)
        {
            throw failure;
        }
    }
}
