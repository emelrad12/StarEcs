using StarEcs.Scheduling;

namespace StarEcs.Physics.Tests;

/// <summary>Runs every phase on the calling thread so algorithm tests need no ECS world.</summary>
internal sealed class SequentialPhaseRunner : IPhaseRunner
{
    public void Run<TJob>(TJob job, int count) where TJob : struct, IRangeJob
    {
        if (count > 0)
        {
            job.ExecuteRange(0, count);
        }
    }
}
