using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using StarEcs.Gpu;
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

    /// <summary>
    /// Disposes the world once. While a mutation buffer still holds commands this throws and changes nothing, so the world can be disposed after they replay.
    /// </summary>
    public void Dispose()
    {
        // Checked before the one-shot disposal is consumed, so a refused attempt, a destructor's or hook's included, leaves the world disposable afterwards.
        WorldGuard<TWorld>.ThrowIfEntered();
        ObjectDisposedException.ThrowIf(_disposal.IsConsumed, this);
        WorldState<TWorld>.ThrowIfBuffersNotEmpty();
        _disposal.Dispose(this, WorldState<TWorld>.Dispose);
    }
}

public static class Ecs
{
    public static void Initialize(EcsSettings settings) => Initialize(settings, SchedulerThreadingMode.MultiThreaded);

    /// <summary>
    /// Initializes StarEcs with the scheduler in <paramref name="mode"/>. In <see cref="SchedulerThreadingMode.SingleThreaded"/> mode every job and query runs
    /// on the calling thread in slot order, so a program that only reads its own state gives the same results on every run; tests and replays use it. The
    /// one-argument overload starts the scheduler multi-threaded. The settings and the mode are checked before anything starts.
    /// </summary>
    public static void Initialize(EcsSettings settings, SchedulerThreadingMode mode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Assembly[] assemblies = settings.ReadAssemblies();
        Scheduler.ThrowIfUnknown(mode);
        if (settings.UseAccelerator && mode == SchedulerThreadingMode.SingleThreaded)
            throw new ArgumentException("EcsSettings.UseAccelerator needs the multi-threaded scheduler: a graphics card does not give the same results on every run.", nameof(settings));
        // Before the scheduler starts, which would refuse a second start with an error that names the scheduler.
        ProgramState.ThrowIfInitialized();
        Scheduler.Initialize(mode);
        try { ProgramState.Initialize(assemblies, settings.UseAccelerator); }
        catch { Scheduler.Dispose(); throw; }
    }

    public static void Dispose() => ProgramState.Dispose();

    /// <summary>
    /// The graphics card, or null when <see cref="EcsSettings.UseAccelerator"/> is off or the machine has no card that traces rays. Throws while StarEcs is not
    /// initialized.
    /// </summary>
    public static Accelerator? Accelerator => ProgramState.Accelerator;

    /// <summary>
    /// The program's hooks, the same object from <see cref="Initialize(EcsSettings)"/> to <see cref="Dispose"/>. Hand it to whatever publishes or listens.
    /// Throws while StarEcs is not initialized.
    /// </summary>
    public static Hooks Hooks => ProgramState.Hooks;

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

    /// <summary>
    /// The tags of <paramref name="archetype"/> in the schema, however they arrived, in the ordinal order of their full names. Throws while StarEcs is not
    /// initialized, and for an archetype outside the schema.
    /// </summary>
    public static IReadOnlyList<Type> GetTags(Type archetype)
    {
        ArgumentNullException.ThrowIfNull(archetype);
        return (ProgramState.Schema.Find(archetype) ?? throw new ArgumentException($"{archetype.FullName} is not an archetype of the schema.", nameof(archetype))).Tags;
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
    /// its spawn hooks and makes it alive.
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

    /// <summary>
    /// Schedules <paramref name="job"/> over indices 0 to <paramref name="count"/> among the world's own jobs, so that the world is not disposed before it is done. The calling
    /// thread runs one range before this returns. Throws while the world is not active, and when there is no index.
    /// </summary>
    /// <param name="weight">How long the whole job takes on one thread, which sets how it is cut up.</param>
    public static JobHandle ScheduleRange<TWorld, TJob>(TJob job, int count, JobWeightHint weight) where TWorld : struct, IWorld where TJob : struct, IRangeJob =>
        Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, 0, count, weight);
}

internal static class ProgramState
{
    private static readonly Lock Sync = new();
    private static int _activeWorldCount;
    private static JobGroup? _guard;
    private static int _ownerThreadId;
    private static Assembly[]? _assemblies;
    private static RuntimeSchema? _schema;
    private static Accelerator? _accelerator;
    private static Hooks? _hooks;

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

    /// <summary>The program's graphics card, if it has one. Reading it while StarEcs is not initialized throws.</summary>
    internal static Accelerator? Accelerator
    {
        get
        {
            _ = Schema;
            return Volatile.Read(ref _accelerator);
        }
    }

    /// <summary>The program's hooks. Reading them while StarEcs is not initialized throws.</summary>
    internal static Hooks Hooks
    {
        get
        {
            _ = Schema;
            return Volatile.Read(ref _hooks)!;
        }
    }

    internal static void ThrowIfInitialized()
    {
        lock (Sync)
        {
            if (_guard is not null) throw new InvalidOperationException("StarEcs is already initialized.");
        }
    }

    /// <summary>Builds the schema and starts the program. The caller has started the scheduler, which only one program can hold at a time.</summary>
    internal static void Initialize(Assembly[] assemblies, bool useAccelerator)
    {
        lock (Sync)
        {
            RuntimeSchema schema = RuntimeSchema.Build(assemblies);
            Accelerator? accelerator = useAccelerator ? Accelerator.Open() : null;
            _guard = Scheduler.CreateJobGroup();
            _ownerThreadId = Environment.CurrentManagedThreadId;
            _assemblies = assemblies;
            Volatile.Write(ref _accelerator, accelerator);
            Volatile.Write(ref _hooks, new Hooks());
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
        Accelerator? accelerator;
        lock (Sync)
        {
            if (_activeWorldCount != 0) throw new InvalidOperationException("All StarEcs worlds must be disposed before disposing StarEcs.");
            guard = _guard ?? throw new InvalidOperationException("StarEcs is not initialized.");
            if (Environment.CurrentManagedThreadId != _ownerThreadId) throw new InvalidOperationException("StarEcs must be disposed on its initializing thread.");
            _guard = null;
            _ownerThreadId = 0;
            _assemblies = null;
            accelerator = _accelerator;
            Volatile.Write(ref _schema, null);
            Volatile.Write(ref _accelerator, null);
            Volatile.Write(ref _hooks, null);
        }

        try
        {
            // The jobs first, because they may still use the card.
            guard.CompleteAndClose();
            accelerator?.Close();
        }
        finally { Scheduler.Dispose(); }
    }
}
internal static class WorldState<TWorld> where TWorld : struct, IWorld
{
    private static readonly Lock Sync = new();
    private static bool _active;
    private static JobGroup? _jobs;
    private static MutationBuffer<TWorld>? _defaultBuffer;
    private static HashSet<MutationBuffer<TWorld>>? _explicitBuffers;
    private static ArchetypeStorage<TWorld>[]? _archetypes;
    private static int _worldId;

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
            _explicitBuffers = null;
            Volatile.Write(ref _active, true);
        }
    }

    /// <summary>Throws, changing nothing, while a buffer of the world still holds commands.</summary>
    internal static void ThrowIfBuffersNotEmpty()
    {
        lock (Sync)
        {
            ThrowIfNotActive();
            _defaultBuffer?.ThrowIfNotEmpty();
            foreach (var buffer in _explicitBuffers ?? []) buffer.ThrowIfNotEmpty();
        }
    }

    /// <summary>
    /// Disposes the world, whose buffers the caller has checked to be empty. The world's jobs complete, the buffers are checked again, because a job may have
    /// recorded meanwhile, the destructors of its live entities run, and its storage is released. An exception propagates and leaves the world unreleased, in
    /// the unspecified state any exception leaves it in.
    /// </summary>
    internal static void Dispose()
    {
        _jobs!.CompleteAndClose();
        ThrowIfBuffersNotEmpty();
        Destruction<TWorld>.DestroyAllForDisposal(_archetypes!);
        Release();
    }

    /// <summary>
    /// Releases the world's storage and state, so its marker can be created again from a clean state. Nothing here runs user code or checks the world's
    /// state, so tests also call it to release a world they left off the supported path.
    /// </summary>
    internal static void Release()
    {
        lock (Sync)
        {
            Volatile.Write(ref _active, false);
            _defaultBuffer?.InvalidateForWorldDisposal();
            foreach (var buffer in _explicitBuffers ?? []) buffer.InvalidateForWorldDisposal();
            foreach (var archetype in _archetypes!) archetype.Clear();
            WorldRuntime.Unregister(_worldId);
            Destruction<TWorld>.End();

            _defaultBuffer = null;
            _explicitBuffers = null;
            _archetypes = null;
            PendingSpawns<TWorld>.Clear();
            _jobs = null;
            ProgramState.WorldDisposed();
        }
    }

    /// <summary>The archetype's storage in this world, which every world has for every schema archetype. An archetype outside the schema throws.</summary>
    internal static ArchetypeStorage<TWorld, TArchetype> GetStorage<TArchetype>() where TArchetype : struct, IArchetype =>
        (ArchetypeStorage<TWorld, TArchetype>)_archetypes![ArchetypeId<TArchetype>.Get()];

    /// <summary>The storage of the archetype with this runtime id, for buffered replay.</summary>
    internal static ArchetypeStorage<TWorld> GetStorage(int archetypeId)
    {
        ThrowIfNotActive();
        return _archetypes![archetypeId];
    }

    internal static MutationBuffer<TWorld> GetDefaultBuffer()
    {
        if (Volatile.Read(ref _defaultBuffer) is { } buffer) return buffer;
        lock (Sync)
        {
            ThrowIfNotActive();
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

    /// <summary>The check every public operation on the world makes: it throws when the world is not active, then reports a failed job no one has reported.</summary>
    internal static void ThrowIfInactive()
    {
        ThrowIfNotActive();
        _jobs!.ThrowPendingFailures();
    }

    /// <summary>
    /// The check that reports no job failure, for disposal, whose job group reports them, and for the storage and default buffer lookups, whose callers make
    /// the full check. The throw stays out of line.
    /// </summary>
    private static void ThrowIfNotActive()
    {
        if (!Volatile.Read(ref _active)) ThrowNotActive();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNotActive() => throw new InvalidOperationException($"World {typeof(TWorld)} is not active.");
}

internal sealed class OneShotDisposal
{
    private int _consumed;

    internal bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    /// <summary>Consumes the disposal, then runs <paramref name="action"/>. A disposal that is already consumed throws, naming <paramref name="owner"/>.</summary>
    internal void Dispose(object owner, Action action)
    {
        Consume(owner);
        action();
    }

    /// <summary>Consumes the disposal. One that is already consumed throws, naming <paramref name="owner"/>, the object being disposed.</summary>
    internal void Consume(object owner)
    {
        ObjectDisposedException.ThrowIf(Interlocked.Exchange(ref _consumed, 1) != 0, owner);
    }
}
