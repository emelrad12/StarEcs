namespace StarEcs.Scheduling;

public interface IRangeJob
{
    void ExecuteRange(int start, int end);
}

public enum SchedulerThreadingMode
{
    MultiThreaded,
    SingleThreaded,
}

public sealed class JobGroup
{
    internal JobGroup()
    {
    }

    public void ThrowPendingFailures() => throw new NotImplementedException();

    public void CompleteAndClose() => throw new NotImplementedException();
}

public readonly struct JobHandle
{
    public bool IsCompleted => throw new NotImplementedException();

    public void Complete() => throw new NotImplementedException();
}

public static class Scheduler
{
    public static void Initialize() => throw new NotImplementedException();

    public static void Initialize(SchedulerThreadingMode mode) => throw new NotImplementedException();

    public static void Dispose() => throw new NotImplementedException();

    public static JobGroup CreateJobGroup() => throw new NotImplementedException();

    public static JobHandle ScheduleRange<TJob>(JobGroup group, TJob job, int start, int end) where TJob : struct, IRangeJob => throw new NotImplementedException();
}
