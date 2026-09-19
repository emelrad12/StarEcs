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
    public static EcsLifetime Initialize() => Initialize(SchedulerFeatures.Direct | SchedulerFeatures.Concurrent);

    internal static EcsLifetime Initialize(SchedulerFeatures schedulerFeatures)
    {
        var lifetime = new EcsLifetime();
        ProgramState.Initialize(schedulerFeatures);
        return lifetime;
    }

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
    private static Scheduler? _scheduler;

    internal static Scheduler Scheduler => _scheduler ?? throw new InvalidOperationException("StarEcs is not initialized.");

    internal static void Initialize(SchedulerFeatures schedulerFeatures)
    {
        lock (Sync)
        {
            if (_scheduler is not null)
            {
                throw new InvalidOperationException("StarEcs is already initialized.");
            }

            _scheduler = new(schedulerFeatures);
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
    private static JobState? _activeJobs;
    private static bool _disposing;
    private static MutationBuffer<TWorld>? _defaultBuffer;
    private static HashSet<MutationBuffer<TWorld>>? _explicitBuffers;
    private static JobState? _failedJobs;
    private static List<ModuleRegistration>? _modules;
    private static long _nextPendingId;
    private static Dictionary<long, PendingResult>? _pendingResults;
    private static int _pendingReservations;
    private static int _version;

    internal static int Version => Volatile.Read(ref _version);

    internal static void ThrowIfBuffersNotEmpty()
    {
        lock (Sync)
        {
            ThrowIfUnavailable();
            var buffers = GetBuffersCore();
            var acquired = AcquireBufferDisposalPermissions(buffers);
            try
            {
                ThrowIfBuffersNotEmptyCore();
            }
            finally
            {
                ReleaseBufferDisposalPermissions(buffers, acquired);
            }
        }
    }

    internal static void CompleteJobsAndThrowFailures()
    {
        ThrowIfUnavailable();
        CompleteJobs();
        ThrowPendingFailures();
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
            _activeJobs = null;
            _defaultBuffer = null;
            _disposing = false;
            _explicitBuffers = null;
            _failedJobs = null;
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
        while (true)
        {
            CompleteJobsAndThrowFailures();
            lock (Sync)
            {
                ThrowIfUnavailable();
                if (_activeJobs is not null || _failedJobs is not null)
                {
                    continue;
                }

                var buffers = GetBuffersCore();
                var acquired = AcquireBufferDisposalPermissions(buffers);
                try
                {
                    ThrowIfBuffersNotEmptyCore();
                    _disposing = true;
                    foreach (var buffer in buffers)
                    {
                        buffer.InvalidateForWorldDisposal();
                    }
                }
                finally
                {
                    ReleaseBufferDisposalPermissions(buffers, acquired);
                }

                break;
            }
        }

        lock (Sync)
        {
            if (_modules is not null)
            {
                foreach (var module in _modules)
                {
                    module.ClearAll();
                }
            }

            _defaultBuffer = null;
            _explicitBuffers = null;
            _modules = null;
            _pendingResults = null;
            _pendingReservations = 0;
            Volatile.Write(ref _active, false);
            _disposing = false;
            ProgramState.WorldDisposed();
        }
    }

    internal static void RegisterJob(JobState job)
    {
        while (true)
        {
            JobState? failure;
            lock (Sync)
            {
                ThrowIfUnavailable();
                failure = _failedJobs;
                if (failure is null)
                {
                    job.ActiveNext = _activeJobs;
                    if (_activeJobs is not null)
                    {
                        _activeJobs.ActivePrevious = job;
                    }

                    _activeJobs = job;
                    job.IsActiveTracked = true;
                    return;
                }
            }

            if (failure.ObservePendingFailure() is { } exception)
            {
                throw exception;
            }
        }
    }

    internal static void JobFinishing(JobState job, bool failed)
    {
        if (!failed)
        {
            return;
        }

        lock (Sync)
        {
            if (job.IsFailureObserved)
            {
                return;
            }

            job.FailedNext = _failedJobs;
            if (_failedJobs is not null)
            {
                _failedJobs.FailedPrevious = job;
            }

            Volatile.Write(ref _failedJobs, job);
            job.IsFailureTracked = true;
        }
    }

    internal static void JobCompleted(JobState job)
    {
        lock (Sync)
        {
            RemoveActiveJob(job);
        }
    }

    internal static void FailureObserved(JobState job)
    {
        lock (Sync)
        {
            if (!job.IsFailureTracked)
            {
                return;
            }

            if (job.FailedPrevious is null)
            {
                Volatile.Write(ref _failedJobs, job.FailedNext);
            }
            else
            {
                job.FailedPrevious.FailedNext = job.FailedNext;
            }

            if (job.FailedNext is not null)
            {
                job.FailedNext.FailedPrevious = job.FailedPrevious;
            }

            job.FailedPrevious = null;
            job.FailedNext = null;
            job.IsFailureTracked = false;
        }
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

    private static void CompleteJobs()
    {
        while (true)
        {
            JobState? job;
            lock (Sync)
            {
                job = _activeJobs;
            }

            if (job is null)
            {
                return;
            }

            job.WaitForCompletion();
        }
    }

    private static void RemoveActiveJob(JobState job)
    {
        if (!job.IsActiveTracked)
        {
            return;
        }

        if (job.ActivePrevious is null)
        {
            _activeJobs = job.ActiveNext;
        }
        else
        {
            job.ActivePrevious.ActiveNext = job.ActiveNext;
        }

        if (job.ActiveNext is not null)
        {
            job.ActiveNext.ActivePrevious = job.ActivePrevious;
        }

        job.ActivePrevious = null;
        job.ActiveNext = null;
        job.IsActiveTracked = false;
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

    private static int AcquireBufferDisposalPermissions(MutationBuffer<TWorld>[] buffers)
    {
        var acquired = 0;
        try
        {
            for (; acquired < buffers.Length; acquired++)
            {
                buffers[acquired].EnterWorldDisposal();
            }

            return acquired;
        }
        catch
        {
            ReleaseBufferDisposalPermissions(buffers, acquired);
            throw;
        }
    }

    private static void ReleaseBufferDisposalPermissions(MutationBuffer<TWorld>[] buffers, int acquired)
    {
        for (var index = acquired - 1; index >= 0; index--)
        {
            buffers[index].ExitWorldDisposal();
        }
    }

    private static void ThrowIfUnavailable()
    {
        if (!Volatile.Read(ref _active) || Volatile.Read(ref _disposing))
        {
            throw new InvalidOperationException($"World {typeof(TWorld)} is not active.");
        }
    }

    private static void ThrowPendingFailures()
    {
        AggregateException? firstFailure = null;
        List<Exception>? combinedFailures = null;
        while (Volatile.Read(ref _failedJobs) is { } failure)
        {
            if (failure.ObservePendingFailure() is { } exception)
            {
                if (firstFailure is null)
                {
                    firstFailure = exception;
                    continue;
                }

                if (combinedFailures is null)
                {
                    combinedFailures = new(firstFailure.InnerExceptions.Count + exception.InnerExceptions.Count);
                    combinedFailures.AddRange(firstFailure.InnerExceptions);
                }

                combinedFailures.AddRange(exception.InnerExceptions);
            }
        }

        if (combinedFailures is not null)
        {
            throw new AggregateException(combinedFailures);
        }

        if (firstFailure is not null)
        {
            throw firstFailure;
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
