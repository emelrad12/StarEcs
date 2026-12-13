using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using StarEcs.Scheduling;

namespace StarEcs;

/// <summary>Marks a struct as a world. Every world implements this empty interface, and every StarEcs world type parameter requires it.</summary>
public interface IWorld;

public sealed class InvalidEntityException : InvalidOperationException;

public sealed class WorldLifetime<TWorld> : IDisposable where TWorld : struct, IWorld
{
    private readonly OneShotDisposal _disposal = new();

    internal WorldLifetime()
    {
    }

    public void Dispose()
    {
        // Checked before the one-shot disposal is consumed, so a destructor's attempt leaves the world disposable afterwards (C11).
        Destruction<TWorld>.ThrowIfRunning();
        _disposal.Dispose(WorldState<TWorld>.Dispose);
    }
}

public static class Ecs
{
    public static void Initialize(EcsSettings settings) => Initialize(settings, SchedulerThreadingMode.MultiThreaded);

    internal static void Initialize(EcsSettings settings, SchedulerThreadingMode mode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Assembly[] assemblies = settings.ReadAssemblies();
        Scheduler.Initialize(mode);
        try { ProgramState.Initialize(assemblies); }
        catch { Scheduler.Dispose(); throw; }
    }

    public static void Dispose() => ProgramState.Dispose();

    /// <summary>Creates the world. A world outside the schema throws before anything is created.</summary>
    public static WorldLifetime<TWorld> CreateWorld<TWorld>() where TWorld : struct, IWorld
    {
        int worldId = WorldId<TWorld>.Get();
        var lifetime = new WorldLifetime<TWorld>();
        WorldState<TWorld>.Create(worldId);
        return lifetime;
    }

    public static MutationBuffer<TWorld> CreateBuffer<TWorld>() where TWorld : struct, IWorld
    {
        var buffer = new MutationBuffer<TWorld>();
        WorldState<TWorld>.RegisterBuffer(buffer);
        return buffer;
    }

    public static void SpawnBuffered<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        WorldState<TWorld>.GetDefaultBuffer().Spawn<TArchetype>();

    public static void SpawnBuffered<TWorld, TArchetype>(out PendingEntity<TWorld, TArchetype> pending) where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        WorldState<TWorld>.GetDefaultBuffer().Spawn<TArchetype>(out pending);

    public static void Replay<TWorld>() where TWorld : struct, IWorld => WorldState<TWorld>.GetDefaultBuffer().Replay();

    public static Entity<TWorld, TArchetype> Spawn<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        DirectStorage<TWorld, TArchetype>.Spawn();

    /// <summary>
    /// Destroys the entity now through its handle's own path, so the typed handle keeps its direct path and the plain handle dispatches on its world id. A
    /// none or dead handle throws <see cref="InvalidEntityException"/>.
    /// </summary>
    public static void Destroy<TEntity>(in TEntity entity) where TEntity : struct, IEntity => entity.DestroyDirect();

    /// <summary>
    /// Records the destroy in the world's default buffer through the handle's own path, for the next <see cref="Replay{TWorld}"/>. A none plain handle
    /// throws <see cref="InvalidEntityException"/>, as it names no world to record into.
    /// </summary>
    public static void DestroyBuffered<TEntity>(in TEntity entity) where TEntity : struct, IEntity => entity.DestroyBuffered();
}

internal static class ProgramState
{
    private static readonly Lock Sync = new();
    private static int _activeWorldCount;
    private static JobGroup? _guard;
    private static int _ownerThreadId;
    private static Assembly[]? _assemblies;
    private static RuntimeSchema? _schema;

    /// <summary>
    /// The program's schema, read without locking on structural paths. Reading it while StarEcs is not initialized throws. Inlined, with the throw out of
    /// line, because narrowing a handle inside a query reads it per entity.
    /// </summary>
    internal static RuntimeSchema Schema
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _schema) ?? ThrowNotInitialized();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static RuntimeSchema ThrowNotInitialized() => throw new InvalidOperationException("StarEcs is not initialized.");

    /// <summary>The assemblies listed in the program's <see cref="EcsSettings"/>. Reading them while StarEcs is not initialized throws.</summary>
    internal static IReadOnlyList<Assembly> Assemblies
    {
        get
        {
            lock (Sync)
            {
                return _assemblies ?? throw new InvalidOperationException("StarEcs is not initialized.");
            }
        }
    }

    internal static void Initialize(Assembly[] assemblies)
    {
        lock (Sync)
        {
            if (_guard is not null) throw new InvalidOperationException("StarEcs is already initialized.");
            RuntimeSchema schema = RuntimeSchema.Build(assemblies);
            _guard = Scheduler.CreateJobGroup();
            _ownerThreadId = Environment.CurrentManagedThreadId;
            _assemblies = assemblies;
            Volatile.Write(ref _schema, schema);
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
            _assemblies = null;
            Volatile.Write(ref _schema, null);
        }

        try { guard.CompleteAndClose(); }
        finally { Scheduler.Dispose(); }
    }
}
internal static class WorldState<TWorld> where TWorld : struct, IWorld
{
    private static readonly Lock Sync = new();
    private static bool _active;
    private static JobGroup? _jobs;
    private static bool _disposing;
    private static MutationBuffer<TWorld>? _defaultBuffer;
    private static HashSet<MutationBuffer<TWorld>>? _explicitBuffers;
    private static ArchetypeStorage<TWorld>[]? _archetypes;
    private static long _nextPendingId;
    private static Dictionary<long, PendingResult>? _pendingResults;
    private static int _pendingReservations;
    private static int _version;
    private static int _worldId;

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
    internal static void Create(int worldId)
    {
        lock (Sync)
        {
            if (_active)
            {
                throw new InvalidOperationException($"World {typeof(TWorld)} is already active.");
            }

            ProgramState.WorldCreated();
            try
            {
                IReadOnlyList<ArchetypeDescriptor> archetypes = ProgramState.Schema.Archetypes;
                _archetypes = [.. archetypes.Select(archetype => archetype.CreateStorage<TWorld>(archetypes.Count))];
            }
            catch { ProgramState.WorldDisposed(); throw; }

            WorldRuntime.Register(worldId, new WorldRuntime<TWorld>());
            _worldId = worldId;
            _jobs = Scheduler.CreateJobGroup();
            _defaultBuffer = null;
            _disposing = false;
            _explicitBuffers = null;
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

        // Destructors run while the world is still active, so they can read entities and record into buffers (C3). The world is released even if
        // something escapes them.
        IReadOnlyList<Exception> destructorFailures = [];
        try { destructorFailures = Destruction<TWorld>.DestroyAllForDisposal(_archetypes!); }
        finally
        {
            lock (Sync)
            {
                _disposing = true;
                foreach (var buffer in GetBuffersCore()) buffer.InvalidateForWorldDisposal();
                foreach (var archetype in _archetypes!) archetype.Clear();
                WorldRuntime.Unregister(_worldId);

                _defaultBuffer = null;
                _explicitBuffers = null;
                _archetypes = null;
                _pendingResults = null;
                _pendingReservations = 0;
                _jobs = null;
                Volatile.Write(ref _active, false);
                _disposing = false;
                ProgramState.WorldDisposed();
            }
        }

        ThrowDisposalFailures(failure, destructorFailures);
    }

    /// <summary>
    /// Rethrows what disposal collected: a lone destructor exception as itself, the jobs' failures as before, and anything more as one aggregate
    /// (C10).
    /// </summary>
    private static void ThrowDisposalFailures(AggregateException? jobFailure, IReadOnlyList<Exception> destructorFailures)
    {
        if (destructorFailures.Count == 0)
        {
            if (jobFailure is not null) throw jobFailure;
            return;
        }

        if (jobFailure is null && destructorFailures.Count == 1) ExceptionDispatchInfo.Capture(destructorFailures[0]).Throw();
        IEnumerable<Exception> jobFailures = jobFailure?.InnerExceptions ?? Enumerable.Empty<Exception>();
        throw new AggregateException(jobFailures.Concat(destructorFailures));
    }

    /// <summary>The archetype's storage in this world, which every world has for every schema archetype. An archetype outside the schema throws.</summary>
    internal static ArchetypeStorage<TWorld, TArchetype> GetStorage<TArchetype>() where TArchetype : struct, IArchetype =>
        (ArchetypeStorage<TWorld, TArchetype>)_archetypes![ArchetypeId<TArchetype>.Get()];

    /// <summary>The storage of the archetype with this runtime id, for buffered replay.</summary>
    internal static ArchetypeStorage<TWorld> GetStorage(int archetypeId)
    {
        ThrowIfUnavailable();
        return _archetypes![archetypeId];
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

    internal static PendingResult ResolvePending(long pendingId, int archetypeId)
    {
        ThrowIfInactive();
        lock (Sync)
        {
            ThrowIfUnavailable();
            if (pendingId == 0 || _pendingResults is null || !_pendingResults.Remove(pendingId, out var result) || result.ArchetypeId != archetypeId)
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
