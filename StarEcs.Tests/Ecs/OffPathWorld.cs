using StarEcs.Scheduling;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Creates the world of a test that leaves the supported path. After such an exception the world's state is unspecified and a program ends, so the test
/// cannot rely on disposing the world. Disposing the scope cleans up instead, whatever state the test left the world in: it closes the world's job group,
/// dropping any failure no one reported, and releases the world without running destructors or checking anything.
/// </summary>
internal static class OffPathWorld
{
    internal static Scope<TWorld> Create<TWorld>() where TWorld : struct, IWorld
    {
        var lifetime = global::StarEcs.Ecs.CreateWorld<TWorld>();
        return new(lifetime, WorldState<TWorld>.Jobs);
    }

    internal readonly struct Scope<TWorld>(WorldLifetime<TWorld> lifetime, JobGroup jobs) : IDisposable where TWorld : struct, IWorld
    {
        /// <summary>The world's own lifetime token, for a test whose exception comes from disposing the world.</summary>
        internal WorldLifetime<TWorld> Lifetime => lifetime;

        public void Dispose()
        {
            try
            {
                jobs.CompleteAndClose();
            }
            catch (ObjectDisposedException)
            {
                // The test's own world disposal closed the group.
            }
            catch (AggregateException)
            {
                // A job failure the test left unreported.
            }

            WorldState<TWorld>.Release();
        }
    }
}
