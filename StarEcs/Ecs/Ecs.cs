using StarEcs.Scheduling;

namespace StarEcs;

public readonly struct MainWorld;

public sealed class InvalidEntityException : InvalidOperationException;

public sealed class EcsLifetime : IDisposable
{
    private readonly OneShotDisposal _disposal = new();

    internal EcsLifetime()
    {
    }

    public void Dispose() => _disposal.Dispose(ProgramState.Dispose);
}

public sealed class WorldLifetime<TWorld> : IDisposable
{
    private readonly OneShotDisposal _disposal = new();

    internal WorldLifetime()
    {
    }

    public void Dispose() => _disposal.Dispose(WorldState<TWorld>.Dispose);
}

public static class Ecs
{
    public static EcsLifetime Initialize()
    {
        var lifetime = new EcsLifetime();
        ProgramState.Initialize();
        return lifetime;
    }

    public static WorldLifetime<MainWorld> CreateWorld() => CreateWorld<MainWorld>();

    public static WorldLifetime<TWorld> CreateWorld<TWorld>()
    {
        var lifetime = new WorldLifetime<TWorld>();
        WorldState<TWorld>.Create();
        return lifetime;
    }

    public static Entity<TArchetype> Spawn<TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        var entity = DirectStorage<MainWorld, TArchetype>.Spawn();
        return new(entity.Slot, entity.Generation);
    }

    public static Entity<TWorld, TArchetype> Spawn<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        DirectStorage<TWorld, TArchetype>.Spawn();

    public static void Destroy<TArchetype>(Entity<TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        DirectStorage<MainWorld, TArchetype>.Destroy(new(entity.Slot, entity.Generation));

    public static void Destroy<TWorld, TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        DirectStorage<TWorld, TArchetype>.Destroy(entity);
}

internal static class ProgramState
{
    private static readonly Lock Sync = new();
    private static int _activeWorldCount;
    private static Scheduler? _scheduler;

    internal static Scheduler Scheduler => _scheduler ?? throw new InvalidOperationException("StarEcs is not initialized.");

    internal static void Initialize()
    {
        lock (Sync)
        {
            if (_scheduler is not null)
            {
                throw new InvalidOperationException("StarEcs is already initialized.");
            }

            _scheduler = new(SchedulerFeatures.Direct | SchedulerFeatures.Concurrent);
        }
    }

    internal static void WorldCreated()
    {
        lock (Sync)
        {
            if (_scheduler is null)
            {
                throw new InvalidOperationException("StarEcs must be initialized before creating a world.");
            }

            _activeWorldCount++;
        }
    }

    internal static void WorldDisposed()
    {
        lock (Sync)
        {
            _activeWorldCount--;
        }
    }

    internal static void ThrowIfWorldsActive()
    {
        lock (Sync)
        {
            if (_activeWorldCount != 0)
            {
                throw new InvalidOperationException("All StarEcs worlds must be disposed before disposing StarEcs.");
            }
        }
    }

    internal static void Dispose()
    {
        lock (Sync)
        {
            if (_activeWorldCount != 0)
            {
                throw new InvalidOperationException("All StarEcs worlds must be disposed before disposing StarEcs.");
            }

            var scheduler = _scheduler ?? throw new InvalidOperationException("StarEcs is not initialized.");
            scheduler.Dispose();
            _scheduler = null;
        }
    }
}

internal static class WorldState<TWorld>
{
    private static readonly Lock Sync = new();
    private static bool _active;
    private static List<ModuleRegistration>? _modules;
    private static int _version;

    internal static int Version => Volatile.Read(ref _version);

    internal static void CompleteJobsAndThrowFailures() => throw new NotSupportedException("Phase 3 world job completion is not implemented.");

    internal static void Create()
    {
        lock (Sync)
        {
            if (_active)
            {
                throw new InvalidOperationException($"World {typeof(TWorld)} is already active.");
            }

            ProgramState.WorldCreated();
            _modules = null;
            _version = unchecked(_version + 1);
            if (_version == 0)
            {
                _version = 1;
            }

            Volatile.Write(ref _active, true);
        }
    }

    internal static void Dispose()
    {
        lock (Sync)
        {
            ThrowIfInactive();
            if (_modules is not null)
            {
                foreach (var module in _modules)
                {
                    module.ClearAll();
                }
            }

            _modules = null;
            Volatile.Write(ref _active, false);
            ProgramState.WorldDisposed();
        }
    }

    internal static void RegisterStorage(SchemaModule module, int localId, Action clear)
    {
        lock (Sync)
        {
            ThrowIfInactive();
            _modules ??= [];

            ModuleRegistration? registration = null;
            foreach (var candidate in _modules)
            {
                if (ReferenceEquals(candidate.Module, module))
                {
                    registration = candidate;
                    break;
                }
            }

            if (registration is null)
            {
                registration = new(module);
                _modules.Add(registration);
            }

            registration.Register(localId, clear);
        }
    }

    internal static void ThrowIfInactive()
    {
        if (!Volatile.Read(ref _active))
        {
            throw new InvalidOperationException($"World {typeof(TWorld)} is not active.");
        }
    }

    private sealed class ModuleRegistration
    {
        private readonly Action?[] _clearActions;

        internal ModuleRegistration(SchemaModule module)
        {
            Module = module;
            _clearActions = new Action[module.ArchetypeCount];
        }

        internal SchemaModule Module { get; }

        internal void Register(int localId, Action clear) => _clearActions[localId] = clear;

        internal void ClearAll()
        {
            foreach (var clear in _clearActions)
            {
                clear?.Invoke();
            }
        }
    }
}

internal sealed class OneShotDisposal
{
    private int _consumed;

    internal void Dispose(Action action)
    {
        if (Interlocked.Exchange(ref _consumed, 1) != 0)
        {
            throw new ObjectDisposedException(nameof(OneShotDisposal));
        }

        action();
    }
}
