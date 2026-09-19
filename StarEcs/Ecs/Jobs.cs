using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StarEcs.Scheduling;

namespace StarEcs;

public readonly struct JobHandle
{
    private readonly JobState? _state;

    internal JobHandle(JobState state)
    {
        _state = state;
    }

    public bool IsCompleted => _state?.IsCompleted ?? true;

    public void Complete() => _state?.Complete();

    public ValueTask Async() => _state?.Async() ?? ValueTask.CompletedTask;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class JobState
{
    private TaskCompletionSource<object?>? _asyncCompletion;
    private GCHandle _contextHandle;
    private AggregateException? _failure;
    private List<Exception>? _failures;
    private int _completed;
    private int _failureObserved;
    private int _remainingRanges = 1;

    internal JobState? ActiveNext;
    internal JobState? ActivePrevious;
    internal JobState? FailedNext;
    internal JobState? FailedPrevious;
    internal bool IsActiveTracked;
    internal bool IsFailureTracked;

    internal bool HasAsyncCompletion => Volatile.Read(ref _asyncCompletion) is not null;

    internal bool IsCompleted => Volatile.Read(ref _completed) != 0;

    internal bool IsFailureObserved => Volatile.Read(ref _failureObserved) != 0;

    internal nint Start()
    {
        try
        {
            _contextHandle = GCHandle.Alloc(this);
            var context = GCHandle.ToIntPtr(_contextHandle);
            RegisterWithWorld();
            return context;
        }
        catch
        {
            if (_contextHandle.IsAllocated)
            {
                _contextHandle.Free();
            }

            ReleasePermissions();
            throw;
        }
    }

    internal void RetainRange() => Interlocked.Increment(ref _remainingRanges);

    internal void RecordFailure(Exception exception)
    {
        lock (this)
        {
            (_failures ??= []).Add(exception);
        }
    }

    internal void CompleteRange(Exception? exception)
    {
        if (exception is not null)
        {
            RecordFailure(exception);
        }

        if (Interlocked.Decrement(ref _remainingRanges) == 0)
        {
            Finish();
        }
    }

    internal void ExecuteRangeCore(int start, int end) => ExecuteRange(start, end);

    internal void Complete()
    {
        WaitForCompletion();
        ThrowIfFailed();
    }

    internal ValueTask Async()
    {
        if (Volatile.Read(ref _asyncCompletion) is { } existingCompletion)
        {
            return new(existingCompletion.Task);
        }

        if (IsCompleted && Volatile.Read(ref _failure) is null)
        {
            return ValueTask.CompletedTask;
        }

        TaskCompletionSource<object?> completion;
        var observeFailure = false;
        lock (this)
        {
            if (_completed != 0 && _failure is null)
            {
                return ValueTask.CompletedTask;
            }

            completion = _asyncCompletion ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_completed != 0 && !completion.Task.IsCompleted)
            {
                if (_failure is { } failure)
                {
                    completion.SetException(failure);
                    observeFailure = true;
                }
                else
                {
                    completion.SetResult(null);
                }
            }
        }

        if (observeFailure)
        {
            MarkFailureObserved();
        }

        return new(completion.Task);
    }

    internal void WaitForCompletion()
    {
        while (!IsCompleted)
        {
            if (ProgramState.Scheduler.TryExecuteConcurrentForCompletion())
            {
                continue;
            }

            ProgramState.Scheduler.RequestSteal();
            lock (this)
            {
                if (_completed == 0)
                {
                    Monitor.Wait(this);
                }
            }
        }
    }

    internal void ThrowIfFailed()
    {
        if (Volatile.Read(ref _failure) is not { } failure)
        {
            return;
        }

        MarkFailureObserved();
        throw failure;
    }

    internal AggregateException? ObservePendingFailure()
    {
        var failure = Volatile.Read(ref _failure);
        if (failure is null || Interlocked.CompareExchange(ref _failureObserved, 1, 0) != 0)
        {
            return null;
        }

        ObserveFailureWithWorld();
        return failure;
    }

    protected abstract void ExecuteRange(int start, int end);

    protected abstract void RegisterWithWorld();

    protected abstract void PrepareCompletionWithWorld(bool failed);

    protected abstract void CompleteWithWorld();

    protected abstract void ObserveFailureWithWorld();

    protected abstract void ReleasePermissions();

    private void Finish()
    {
        lock (this)
        {
            if (_failures is not null)
            {
                _failure = new AggregateException(_failures);
            }

            ReleasePermissions();
            _contextHandle.Free();

            if (_failure is not null && _asyncCompletion is not null)
            {
                MarkFailureObserved();
            }

            PrepareCompletionWithWorld(_failure is not null);
            Volatile.Write(ref _completed, 1);
            if (_failure is { } failure)
            {
                _asyncCompletion?.SetException(failure);
            }
            else
            {
                _asyncCompletion?.SetResult(null);
            }

            Monitor.PulseAll(this);
            CompleteWithWorld();
        }
    }

    private void MarkFailureObserved()
    {
        if (Interlocked.Exchange(ref _failureObserved, 1) == 0)
        {
            ObserveFailureWithWorld();
        }
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class JobState<TWorld> : JobState
{
    protected JobState(PermissionRequest[] permissions)
    {
        Permissions = permissions;
    }

    internal PermissionRequest[] Permissions { get; }

    protected sealed override void RegisterWithWorld() => WorldState<TWorld>.RegisterJob(this);

    protected sealed override void PrepareCompletionWithWorld(bool failed) => WorldState<TWorld>.JobFinishing(this, failed);

    protected sealed override void CompleteWithWorld() => WorldState<TWorld>.JobCompleted(this);

    protected sealed override void ObserveFailureWithWorld() => WorldState<TWorld>.FailureObserved(this);

    protected sealed override void ReleasePermissions() => PermissionSet.Release(Permissions);
}

internal static unsafe class JobScheduler
{
    internal static JobHandle Schedule<TWorld>(JobState<TWorld> state, int start, int end, int stealPollInterval = Scheduler.DefaultStealPollInterval)
    {
        var scheduler = ProgramState.Scheduler;
        var context = state.Start();
        try
        {
            scheduler.PublishRange(start, end, &ExecuteRange, context, stealPollInterval);
        }
        catch (Exception exception)
        {
            state.RecordFailure(exception);
            throw;
        }
        finally
        {
            state.CompleteRange(null);
        }

        return new(state);
    }

    internal static void RetainRange(nint context) => GetState(context).RetainRange();

    internal static void CompleteRange(nint context, Exception? exception) => GetState(context).CompleteRange(exception);

    private static void ExecuteRange(int start, int end, nint context) => GetState(context).ExecuteRangeCore(start, end);

    private static JobState GetState(nint context) => (JobState)GCHandle.FromIntPtr(context).Target!;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedQuery
{
    public static void ValidateWorld<TWorld>() => WorldState<TWorld>.ThrowIfInactive();

    public static PermissionRequest StructuralRead<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        PermissionRequest.StructuralRead<TWorld, TArchetype>(ArchetypeState<TWorld, TArchetype>.StructuralPermission);

    public static PermissionRequest Read<TWorld, TArchetype, TComponent>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => PermissionRequest.Read<TWorld, TArchetype, TComponent>(ComponentArray<TWorld, TArchetype, TComponent>.Permission);

    public static PermissionRequest Write<TWorld, TArchetype, TComponent>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => PermissionRequest.Write<TWorld, TArchetype, TComponent>(ComponentArray<TWorld, TArchetype, TComponent>.Permission);

    public static void Acquire(PermissionRequest[] requests, int start, int length) => PermissionSet.Acquire(requests.AsSpan(start, length));

    public static void Release(PermissionRequest[] requests, int start, int length) => PermissionSet.Release(requests.AsSpan(start, length));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetActiveCount<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => ArchetypeState<TWorld, TArchetype>.ActiveCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetUsedLength<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => ArchetypeState<TWorld, TArchetype>.UsedLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint[] GetGenerations<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        ArchetypeState<TWorld, TArchetype>.Generations;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TComponent[] GetComponents<TWorld, TArchetype, TComponent>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>
        where TComponent : struct => ComponentArray<TWorld, TArchetype, TComponent>.Items;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Entity<TWorld, TArchetype> CreateEntity<TWorld, TArchetype>(int slot, uint generation) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        new(slot, generation);

    public static JobHandle Schedule<TWorld>(JobState<TWorld> state, int end) => JobScheduler.Schedule(state, 0, end);
}
