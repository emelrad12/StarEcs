using StarEcs.Scheduling;

namespace StarEcs;

public readonly struct MainWorld;

public sealed class InvalidEntityException : InvalidOperationException;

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
    public static void Initialize() => Initialize(SchedulerThreadingMode.MultiThreaded);

    internal static void Initialize(SchedulerThreadingMode mode)
    {
        Scheduler.Initialize(mode);
        try { ProgramState.Initialize(); }
        catch { Scheduler.Dispose(); throw; }
    }

    public static void Dispose() => ProgramState.Dispose();
    public static WorldLifetime<MainWorld> CreateWorld() => CreateWorld<MainWorld>();

    public static WorldLifetime<TWorld> CreateWorld<TWorld>()
    {
        var lifetime = new WorldLifetime<TWorld>();
        WorldState<TWorld>.Create();
        return lifetime;
    }

    public static MutationBuffer<MainWorld> CreateBuffer() => CreateBuffer<MainWorld>();

    public static MutationBuffer<TWorld> CreateBuffer<TWorld>()
    {
        var buffer = new MutationBuffer<TWorld>();
        WorldState<TWorld>.RegisterBuffer(buffer);
        return buffer;
    }

    public static void SpawnBuffered<TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        WorldState<MainWorld>.GetDefaultBuffer().Spawn<TArchetype>();

    public static void SpawnBuffered<TArchetype>(out PendingEntity<TArchetype> pending) where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        WorldState<MainWorld>.GetDefaultBuffer().Spawn<TArchetype>(out var typedPending);
        pending = new(typedPending.Id);
    }

    public static void SpawnBuffered<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        WorldState<TWorld>.GetDefaultBuffer().Spawn<TArchetype>();

    public static void SpawnBuffered<TWorld, TArchetype>(out PendingEntity<TWorld, TArchetype> pending) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        WorldState<TWorld>.GetDefaultBuffer().Spawn<TArchetype>(out pending);

    public static void DestroyBuffered<TArchetype>(Entity<TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        WorldState<MainWorld>.GetDefaultBuffer().Destroy(new Entity<MainWorld, TArchetype>(entity.Slot, entity.Generation));

    public static void DestroyBuffered<TWorld, TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        WorldState<TWorld>.GetDefaultBuffer().Destroy(entity);

    public static void Replay() => Replay<MainWorld>();

    public static void Replay<TWorld>() => WorldState<TWorld>.GetDefaultBuffer().Replay();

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
    private static JobGroup? _guard;
    private static int _ownerThreadId;

    internal static void Initialize()
    {
        lock (Sync)
        {
            if (_guard is not null) throw new InvalidOperationException("StarEcs is already initialized.");
            _guard = Scheduler.CreateJobGroup();
            _ownerThreadId = Environment.CurrentManagedThreadId;
        }
    }

    internal static void WorldCreated()
    {
        lock (Sync)
        {
            if (_guard is null) throw new InvalidOperationException("StarEcs must be initialized before creating a world.");
            _activeWorldCount++;
        }
    }

    internal static void WorldDisposed()
    {
        lock (Sync) { _activeWorldCount--; }
    }

    internal static void ThrowIfWorldsActive()
    {
        lock (Sync)
        {
            if (_activeWorldCount != 0) throw new InvalidOperationException("All StarEcs worlds must be disposed before disposing StarEcs.");
        }
    }

    internal static void Dispose()
    {
        JobGroup guard;
        lock (Sync)
        {
            if (_activeWorldCount != 0) throw new InvalidOperationException("All StarEcs worlds must be disposed before disposing StarEcs.");
            guard = _guard ?? throw new InvalidOperationException("StarEcs is not initialized.");
            if (Environment.CurrentManagedThreadId != _ownerThreadId) throw new InvalidOperationException("StarEcs must be disposed on its initializing thread.");
            _guard = null;
            _ownerThreadId = 0;
        }

        try { guard.CompleteAndClose(); }
        finally { Scheduler.Dispose(); }
    }
}
internal static class WorldState<TWorld>
{
    private static readonly Lock Sync = new();
    private static bool _active;
    private static JobGroup? _jobs;
    private static bool _disposing;
    private static MutationBuffer<TWorld>? _defaultBuffer;
    private static HashSet<MutationBuffer<TWorld>>? _explicitBuffers;
    private static List<ModuleRegistration>? _modules;
    private static long _nextPendingId;
    private static Dictionary<long, PendingResult>? _pendingResults;
    private static int _pendingReservations;
    private static int _version;

    internal static JobGroup Jobs
    {
        get
        {
            ThrowIfInactive();
            return _jobs!;
        }
    }
    internal static int Version => Volatile.Read(ref _version);

    internal static void ThrowIfBuffersNotEmpty()
    {
        lock (Sync)
        {
            ThrowIfUnavailable();
            ThrowIfBuffersNotEmptyCore();
        }
    }

    internal static void CompleteJobsAndThrowFailures()
    {
        ThrowIfUnavailable();
        _jobs!.Complete();
        _jobs.ThrowPendingFailures();
    }
    internal static void Create()
    {
        lock (Sync)
        {
            if (_active)
            {
                throw new InvalidOperationException($"World {typeof(TWorld)} is already active.");
            }

            ProgramState.WorldCreated();
            _jobs = Scheduler.CreateJobGroup();
            _defaultBuffer = null;
            _disposing = false;
            _explicitBuffers = null;
            _modules = null;
            _pendingResults = null;
            _pendingReservations = 0;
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
        JobGroup jobs;
        lock (Sync)
        {
            ThrowIfUnavailable();
            ThrowIfBuffersNotEmptyCore();
            jobs = _jobs!;
        }

        AggregateException? failure = null;
        try { jobs.CompleteAndClose(); }
        catch (AggregateException exception) { failure = exception; }

        lock (Sync)
        {
            _disposing = true;
            foreach (var buffer in GetBuffersCore()) buffer.InvalidateForWorldDisposal();
            if (_modules is not null)
            {
                foreach (var module in _modules) module.ClearAll();
            }

            _defaultBuffer = null;
            _explicitBuffers = null;
            _modules = null;
            _pendingResults = null;
            _pendingReservations = 0;
            _jobs = null;
            Volatile.Write(ref _active, false);
            _disposing = false;
            ProgramState.WorldDisposed();
        }

        if (failure is not null) throw failure;
    }
    internal static void RegisterStorage(SchemaModule module, int localId, Action clear)
    {
        ThrowIfInactive();
        lock (Sync)
        {
            ThrowIfUnavailable();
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

    internal static MutationBuffer<TWorld> GetDefaultBuffer()
    {
        var buffer = Volatile.Read(ref _defaultBuffer);
        if (buffer is not null)
        {
            return buffer;
        }

        lock (Sync)
        {
            ThrowIfUnavailable();
            return _defaultBuffer ??= new();
        }
    }

    internal static void RegisterBuffer(MutationBuffer<TWorld> buffer)
    {
        ThrowIfInactive();
        lock (Sync)
        {
            ThrowIfUnavailable();
            _explicitBuffers ??= [];
            _explicitBuffers.Add(buffer);
        }
    }

    internal static void UnregisterBuffer(MutationBuffer<TWorld> buffer)
    {
        lock (Sync)
        {
            _explicitBuffers?.Remove(buffer);
        }
    }

    internal static SchemaModule GetModule(int moduleId)
    {
        lock (Sync)
        {
            ThrowIfUnavailable();
            if (_modules is not null)
            {
                foreach (var registration in _modules)
                {
                    if (registration.Module.Id == moduleId)
                    {
                        return registration.Module;
                    }
                }
            }

            throw new InvalidOperationException($"Schema module {moduleId} is not registered with world {typeof(TWorld)}.");
        }
    }

    internal static long AllocatePendingId()
    {
        lock (Sync)
        {
            ThrowIfUnavailable();
            do
            {
                _nextPendingId = unchecked(_nextPendingId + 1);
            }
            while (_nextPendingId == 0);

            return _nextPendingId;
        }
    }

    internal static void ReservePendingResults(int count)
    {
        if (count == 0)
        {
            return;
        }

        lock (Sync)
        {
            ThrowIfUnavailable();
            _pendingResults ??= [];
            _pendingResults.EnsureCapacity(checked(_pendingResults.Count + _pendingReservations + count));
            _pendingReservations += count;
        }
    }

    internal static void ReleasePendingReservation(int count)
    {
        if (count == 0)
        {
            return;
        }

        lock (Sync)
        {
            _pendingReservations -= count;
        }
    }

    internal static void PublishPending(ReadOnlySpan<PendingPublication> publications)
    {
        if (publications.IsEmpty)
        {
            return;
        }

        lock (Sync)
        {
            foreach (var publication in publications)
            {
                _pendingResults!.Add(publication.PendingId, publication.Result);
            }
        }
    }

    internal static PendingResult ResolvePending(long pendingId, ulong archetypeKey)
    {
        ThrowIfInactive();
        lock (Sync)
        {
            ThrowIfUnavailable();
            if (pendingId == 0 || _pendingResults is null || !_pendingResults.Remove(pendingId, out var result) || result.ArchetypeKey != archetypeKey)
            {
                throw new InvalidOperationException("The pending entity has not completed or was already resolved.");
            }

            return result;
        }
    }

    internal static void ThrowIfInactive()
    {
        ThrowIfUnavailable();
        ThrowPendingFailures();
    }

    private static void ThrowIfBuffersNotEmptyCore()
    {
        _defaultBuffer?.ThrowIfNotEmpty();
        if (_explicitBuffers is null)
        {
            return;
        }

        foreach (var buffer in _explicitBuffers)
        {
            buffer.ThrowIfNotEmpty();
        }
    }

    private static MutationBuffer<TWorld>[] GetBuffersCore()
    {
        var explicitCount = _explicitBuffers?.Count ?? 0;
        var buffers = new MutationBuffer<TWorld>[explicitCount + (_defaultBuffer is null ? 0 : 1)];
        var index = 0;
        if (_defaultBuffer is not null)
        {
            buffers[index++] = _defaultBuffer;
        }

        if (_explicitBuffers is not null)
        {
            foreach (var buffer in _explicitBuffers)
            {
                buffers[index++] = buffer;
            }
        }

        return buffers;
    }

    private static void ThrowIfUnavailable()
    {
        if (!Volatile.Read(ref _active) || Volatile.Read(ref _disposing))
        {
            throw new InvalidOperationException($"World {typeof(TWorld)} is not active.");
        }
    }

    private static void ThrowPendingFailures() => _jobs!.ThrowPendingFailures();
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

    internal bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal void Dispose(Action action)
    {
        Consume();
        action();
    }

    internal void Consume()
    {
        if (Interlocked.Exchange(ref _consumed, 1) != 0)
        {
            throw new ObjectDisposedException(nameof(OneShotDisposal));
        }
    }
}
