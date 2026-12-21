using StarEcs.Scheduling;

namespace StarEcs.TestSupport;

/// <summary>
/// Creates the world of a test that leaves the supported path. After such an exception the world's state is unspecified and a program ends, so the test
/// cannot rely on disposing the world. Disposing the scope cleans up instead, whatever state the test left the world in: it closes the world's job group,
/// dropping any failure no one reported, and releases the world without running destructors or checking anything.
/// </summary>
public static class OffPathWorld
{
    public static Scope<TWorld> Create<TWorld>() where TWorld : struct, IWorld
    {
        WorldLifetime<TWorld> lifetime = Ecs.CreateWorld<TWorld>();
        return new(lifetime, WorldState<TWorld>.Jobs);
    }

    public readonly struct Scope<TWorld> : IDisposable where TWorld : struct, IWorld
    {
        private readonly WorldLifetime<TWorld> _lifetime;
        private readonly JobGroup _jobs;

        internal Scope(WorldLifetime<TWorld> lifetime, JobGroup jobs)
        {
            _lifetime = lifetime;
            _jobs = jobs;
        }

        /// <summary>The world's own lifetime token, for a test whose exception comes from disposing the world.</summary>
        public WorldLifetime<TWorld> Lifetime => _lifetime;

        public void Dispose()
        {
            try
            {
                _jobs.CompleteAndClose();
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
