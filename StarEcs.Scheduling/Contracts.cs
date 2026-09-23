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
