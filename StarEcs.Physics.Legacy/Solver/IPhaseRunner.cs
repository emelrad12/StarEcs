using StarEcs.Scheduling;

namespace StarEcs.Physics.Legacy;

/// <summary>Runs one parallel phase of a physics step over <paramref name="count"/> items and returns once every range has finished.</summary>
internal interface IPhaseRunner
{
    void Run<TJob>(TJob job, int count) where TJob : struct, IRangeJob;
}
