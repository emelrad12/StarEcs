using StarEcs.Scheduling;

namespace StarEcs.Physics.Legacy;

/// <summary>Runs each phase as a job in the ECS world's job group and waits for it, so world disposal also accounts for physics work.</summary>
internal sealed class WorldPhaseRunner<TWorld> : IPhaseRunner
{
    public void Run<TJob>(TJob job, int count) where TJob : struct, IRangeJob
    {
        if (count > 0)
        {
            GeneratedQuery.Schedule<TWorld, TJob>(job, count).Complete();
        }
    }
}
