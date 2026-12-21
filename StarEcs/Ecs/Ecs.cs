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
        // Checked before the one-shot disposal is consumed, so a destructor's or hook's attempt leaves the world disposable afterwards (C11). A faulted world
        // skips the check: its guard may still be up from the code that faulted it, and disposal is all that remains for it.
        if (!WorldState<TWorld>.IsFaulted) WorldGuard<TWorld>.ThrowIfEntered();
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

    /// <summary>Every archetype in the schema, in runtime id order: the ordinal order of their full names. Throws while StarEcs is not initialized.</summary>
    public static IReadOnlyList<Type> Archetypes => ProgramState.Schema.ArchetypeTypes;

    /// <summary>
    /// The components of <paramref name="archetype"/> in the schema, however they arrived (directly, through groups or through <see cref="PartOfAttribute"/>),
    /// in the ordinal order of their full names. Throws while StarEcs is not initialized, and for an archetype outside the schema.
    /// </summary>
    public static IReadOnlyList<Type> GetComponents(Type archetype)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        return (ProgramState.Schema.Find(archetype) ?? throw new ArgumentException($"{archetype.FullName} is not an archetype of the schema.", nameof(archetype))).Components;
    }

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

    /// <summary>Opens a buffered spawn in the world's default buffer: stage its values, then commit it for the next <see cref="Replay{TWorld}"/>.</summary>
    public static BufferedSpawn<TWorld, TArchetype> SpawnBuffered<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        WorldState<TWorld>.GetDefaultBuffer().Spawn<TArchetype>();

    public static void Replay<TWorld>() where TWorld : struct, IWorld => WorldState<TWorld>.GetDefaultBuffer().Replay();

    /// <summary>
    /// Reserves an entity: write its components and tags through the reservation, then <see cref="SpawnReservation{TWorld, TArchetype}.Commit"/> it, which runs
    /// its spawn hooks and makes it alive. Disposing the reservation before the commit aborts it.
    /// </summary>
    public static SpawnReservation<TWorld, TArchetype> Spawn<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        DirectStorage<TWorld, TArchetype>.Reserve();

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
    // The pending ids reserved so far, across every lifetime of the world, which keeps them unique however long a thread holds an unused block.
    private const int PendingIdBlock = 256;
    private static long _nextPendingId;

    // The calling thread's block: the next id it hands out, and the id after its block's last. Both start at 0, so the first tracked spawn reserves a block.
    [ThreadStatic]
    private static long t_nextPendingId;

    [ThreadStatic]
    private static long t_pendingIdLimit;

    private static Dictionary<long, PendingResult>? _pendingResults;
    private static int _worldId;

    // The first fatal error of this lifetime: once set, every checked operation throws and only disposal remains.
    private static Exception? _fault;

    internal static JobGroup Jobs
    {
        get
        {
            ThrowIfInactive();
            return _jobs!;
        }
    }

    internal static void Create(int worldId)
    {
        lock (Sync)
        {
            if (_active) throw new InvalidOperationException($"World {typeof(TWorld)} is already active.");

            // The storage is built before the program counts the world, so a failure leaves nothing to undo.
            IReadOnlyList<ArchetypeDescriptor> archetypes = ProgramState.Schema.Archetypes;
            ArchetypeStorage<TWorld>[] storages = [.. archetypes.Select(archetype => archetype.CreateStorage<TWorld>(archetypes.Count))];
            ProgramState.WorldCreated();
            _archetypes = storages;
            WorldRuntime.Register(worldId, new WorldRuntime<TWorld>());
            _worldId = worldId;
            _jobs = Scheduler.CreateJobGroup();
            _defaultBuffer = null;
            _disposing = false;
            _explicitBuffers = null;
            _pendingResults = null;
            Volatile.Write(ref _active, true);
        }
    }

    /// <summary>
    /// Disposes the world. A faulted world is released without running destructors or reporting anything more. Otherwise a buffer that still holds commands
    /// throws and changes nothing; then the world's jobs complete and its destructors run. An open spawn reservation, a failed job, a buffer that a job left
    /// holding commands or a destructor exception is fatal: it faults the world, nothing further runs, the world is released, and that error is thrown.
    /// </summary>
    internal static void Dispose()
    {
        JobGroup jobs;
        lock (Sync)
        {
            ThrowIfNotActive();
            jobs = _jobs!;
            if (jobs.FirstFailure is { } jobFailure) Fault(jobFailure);
            if (!IsFaulted) ThrowIfBuffersNotEmptyCore();
        }

        // The fatal error this disposal meets itself, if any. A world faulted before it only needs releasing.
        bool faulted = IsFaulted;
        Exception? fatal = null;
        if (!faulted && CountOpenReservations() is var open and not 0)
            fatal = new InvalidOperationException($"World {typeof(TWorld)} was disposed with {open} spawn reservation(s) open. Commit or dispose every reservation first.");

        try { jobs.CompleteAndClose(); }
        catch (AggregateException failure) { if (!faulted) fatal ??= failure; }

        // A job that failed while disposal waited, and whose handle reported it, still faults the world.
        if (!faulted) fatal ??= jobs.FirstFailure;
        if (!faulted && fatal is null)
        {
            lock (Sync)
            {
                if (HasBufferedCommandsCore()) fatal = new InvalidOperationException("A job recorded mutation buffer commands while its world was being disposed.");
            }
        }

        if (!faulted && fatal is null)
        {
            try { Destruction<TWorld>.DestroyAllForDisposal(_archetypes!); }
            catch (Exception exception) { fatal = exception; }
        }

        if (fatal is not null) Fault(fatal);
        Release();
        if (fatal is not null) ExceptionDispatchInfo.Capture(fatal).Throw();
    }

    /// <summary>Records the world's first fatal error. Every later checked operation throws, naming it as the inner exception, until the world is disposed.</summary>
    internal static void Fault(Exception error) => Interlocked.CompareExchange(ref _fault, error, null);

    /// <summary>Whether a fatal error has faulted the world, including a failed job that no operation has noticed yet.</summary>
    internal static bool IsFaulted => Volatile.Read(ref _fault) is not null || Volatile.Read(ref _jobs)?.FirstFailure is not null;

    /// <summary>Whether the world is active and not faulted, for an operation that does nothing rather than throw on a world it can no longer use.</summary>
    internal static bool IsUsable => Volatile.Read(ref _active) && !Volatile.Read(ref _disposing) && !IsFaulted;

    /// <summary>Releases the world's storage and state, so its marker can be created again from a clean state. Nothing here runs user code.</summary>
    private static void Release()
    {
        lock (Sync)
        {
            _disposing = true;
            _defaultBuffer?.InvalidateForWorldDisposal();
            foreach (var buffer in _explicitBuffers ?? []) buffer.InvalidateForWorldDisposal();
            foreach (var archetype in _archetypes!) archetype.Clear();
            WorldRuntime.Unregister(_worldId);
            Destruction<TWorld>.End();

            _defaultBuffer = null;
            _explicitBuffers = null;
            _archetypes = null;
            _pendingResults = null;
            _jobs = null;
            _fault = null;
            Volatile.Write(ref _active, false);
            _disposing = false;
            ProgramState.WorldDisposed();
        }
    }

    private static int CountOpenReservations() => _archetypes!.Sum(static archetype => archetype.OpenReservations);

    /// <summary>The archetype's storage in this world, which every world has for every schema archetype. An archetype outside the schema throws.</summary>
    internal static ArchetypeStorage<TWorld, TArchetype> GetStorage<TArchetype>() where TArchetype : struct, IArchetype =>
        (ArchetypeStorage<TWorld, TArchetype>)_archetypes![ArchetypeId<TArchetype>.Get()];

    /// <summary>The storage of the archetype with this runtime id, for buffered replay.</summary>
    internal static ArchetypeStorage<TWorld> GetStorage(int archetypeId)
    {
        ThrowIfInactive();
        return _archetypes![archetypeId];
    }

    internal static MutationBuffer<TWorld> GetDefaultBuffer()
    {
        if (Volatile.Read(ref _defaultBuffer) is { } buffer) return buffer;
        lock (Sync)
        {
            ThrowIfInactive();
            return _defaultBuffer ??= new();
        }
    }

    internal static void RegisterBuffer(MutationBuffer<TWorld> buffer)
    {
        lock (Sync)
        {
            ThrowIfInactive();
            (_explicitBuffers ??= []).Add(buffer);
        }
    }

    internal static void UnregisterBuffer(MutationBuffer<TWorld> buffer)
    {
        lock (Sync) _explicitBuffers?.Remove(buffer);
    }

    /// <summary>
    /// A pending id unique across the world's lifetimes. Each thread takes its ids from a block it reserves from the shared counter, so tracked spawns
    /// recorded by a parallel query neither take the world lock nor contend on the counter. Ids left in a block are never used, which a long counter affords.
    /// </summary>
    internal static long AllocatePendingId()
    {
        ThrowIfInactive();
        var id = t_nextPendingId;
        if (id == t_pendingIdLimit) id = ReservePendingIds();
        t_nextPendingId = id + 1;
        return id;
    }

    /// <summary>Reserves the calling thread's next block of pending ids and returns its first.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long ReservePendingIds()
    {
        var last = Interlocked.Add(ref _nextPendingId, PendingIdBlock);
        t_pendingIdLimit = last + 1;
        return last - PendingIdBlock + 1;
    }

    /// <summary>Makes a replay's tracked spawns resolvable through their <see cref="PendingEntity{TWorld, TArchetype}"/> receipts.</summary>
    internal static void PublishPending(List<PendingPublication> publications)
    {
        lock (Sync)
        {
            _pendingResults ??= [];
            foreach (var publication in publications) _pendingResults.Add(publication.PendingId, publication.Result);
        }
    }

    internal static PendingResult ResolvePending(long pendingId, int archetypeId)
    {
        lock (Sync)
        {
            ThrowIfInactive();
            if (pendingId == 0 || _pendingResults is null || !_pendingResults.Remove(pendingId, out var result) || result.ArchetypeId != archetypeId)
                throw new InvalidOperationException("The pending entity has not completed or was already resolved.");

            return result;
        }
    }

    /// <summary>
    /// The check every operation on the world makes: it throws when the world is not active, and when a fatal error, a failed job included, has faulted it.
    /// The throws stay out of line.
    /// </summary>
    internal static void ThrowIfInactive()
    {
        if (!Volatile.Read(ref _active) || Volatile.Read(ref _disposing)) ThrowNotActive();
        if (IsFaulted) ThrowFaulted();
    }

    private static void ThrowIfBuffersNotEmptyCore()
    {
        _defaultBuffer?.ThrowIfNotEmpty();
        foreach (var buffer in _explicitBuffers ?? []) buffer.ThrowIfNotEmpty();
    }

    private static bool HasBufferedCommandsCore() => _defaultBuffer is { IsEmpty: false } || (_explicitBuffers ?? []).Any(static buffer => !buffer.IsEmpty);

    private static void ThrowIfNotActive()
    {
        if (!Volatile.Read(ref _active) || Volatile.Read(ref _disposing)) ThrowNotActive();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNotActive() => throw new InvalidOperationException($"World {typeof(TWorld)} is not active.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFaulted()
    {
        if (_jobs?.FirstFailure is { } jobFailure) Fault(jobFailure);
        throw new InvalidOperationException($"World {typeof(TWorld)} is faulted by an earlier fatal error; only its disposal remains. The error is the inner exception.",
            Volatile.Read(ref _fault));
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
        ObjectDisposedException.ThrowIf(Interlocked.Exchange(ref _consumed, 1) != 0, this);
    }
}
