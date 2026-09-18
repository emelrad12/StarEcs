namespace StarEcs;

public readonly struct MainWorld;

public sealed class InvalidEntityException : InvalidOperationException;

public sealed class EcsLifetime : IDisposable
{
    internal EcsLifetime()
    {
    }

    public void Dispose()
    {
    }
}

public sealed class WorldLifetime<TWorld> : IDisposable
{
    internal WorldLifetime()
    {
    }

    public void Dispose() => throw new NotSupportedException();
}

public static class Ecs
{
    public static EcsLifetime Initialize() => new();

    public static WorldLifetime<MainWorld> CreateWorld() => throw new NotSupportedException();

    public static WorldLifetime<TWorld> CreateWorld<TWorld>() => throw new NotSupportedException();

    public static Entity<TArchetype> Spawn<TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => throw new NotSupportedException();

    public static Entity<TWorld, TArchetype> Spawn<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> => throw new NotSupportedException();

    public static void Destroy<TArchetype>(Entity<TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> => throw new NotSupportedException();

    public static void Destroy<TWorld, TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> => throw new NotSupportedException();
}

internal static class ProgramState
{
    internal static void ThrowIfWorldsActive() => throw new NotSupportedException();
}

internal sealed class OneShotDisposal
{
    internal void Dispose(Action action) => throw new NotSupportedException();
}
