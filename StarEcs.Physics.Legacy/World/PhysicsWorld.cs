using System.Numerics;
using StarEcs.Scheduling;

namespace StarEcs.Physics.Legacy;

public static class PhysicsWorld
{
    /// <summary>Creates the single physics world for an active ECS world. Dispose it before disposing the ECS world.</summary>
    public static PhysicsWorld<TWorld> Create<TWorld>(PhysicsSettings settings) => PhysicsWorld<TWorld>.Create(settings);
}

/// <summary>
/// Simulates the archetypes registered with it. Callers keep structural changes and physics-component writes on registered archetypes
/// from overlapping <see cref="Step"/> or a dispatch, and complete dispatch jobs before the next step.
/// </summary>
public sealed class PhysicsWorld<TWorld> : IDisposable
{
    private static int _live;

    private readonly PhysicsSimulation _simulation;
    private readonly WorldPhaseRunner<TWorld> _runner = new();
    private readonly List<Registration> _registrations = [];
    private readonly Dictionary<Type, int> _registrationByArchetype = [];
    private readonly GatherErrors _errors = new();
    private readonly EventBuckets<ContactBeginRecord> _contactBegins = new();
    private readonly EventBuckets<PairRecord> _contactEnds = new();
    private readonly EventBuckets<ContactHitRecord> _contactHits = new();
    private readonly EventBuckets<PairRecord> _sensorBegins = new();
    private readonly EventBuckets<PairRecord> _sensorEnds = new();
    private readonly EventBuckets<CastHitRecord> _castHits = new();
    private bool _stepped;
    private int _disposed;

    private PhysicsWorld(ResolvedSettings settings) => _simulation = new(settings);

    internal static PhysicsWorld<TWorld> Create(PhysicsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ResolvedSettings resolved = settings.Resolve();
        GeneratedQuery.ValidateWorld<TWorld>();
        if (Interlocked.CompareExchange(ref _live, 1, 0) != 0)
        {
            throw new InvalidOperationException($"A physics world for {typeof(TWorld)} already exists.");
        }

        return new(resolved);
    }

    public void AddDynamicBodies<TArchetype, TTransform, TVelocity, TBody, TCollider>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>, IArchetypeComponent<TTransform>, IArchetypeComponent<TVelocity>, IArchetypeComponent<TBody>,
        IArchetypeComponent<TCollider>
        where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
        where TVelocity : struct, IPhysicsComponent<TVelocity, Velocity2D>
        where TBody : struct, IPhysicsComponent<TBody, Body2D>
        where TCollider : struct, IPhysicsComponent<TCollider, Collider2D> =>
        Register(new DynamicRegistration<TWorld, TArchetype, TTransform, TVelocity, TBody, TCollider>(_registrations.Count));

    public void AddStaticBodies<TArchetype, TTransform, TCollider>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>, IArchetypeComponent<TTransform>, IArchetypeComponent<TCollider>
        where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
        where TCollider : struct, IPhysicsComponent<TCollider, Collider2D> =>
        Register(new StaticRegistration<TWorld, TArchetype, TTransform, TCollider>(_registrations.Count));

    public void AddMoving<TArchetype, TTransform, TVelocity>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>, IArchetypeComponent<TTransform>, IArchetypeComponent<TVelocity>
        where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
        where TVelocity : struct, IPhysicsComponent<TVelocity, Velocity2D> =>
        Register(new MovingRegistration<TWorld, TArchetype, TTransform, TVelocity>(_registrations.Count));

    public void AddCasters<TArchetype, TTransform, TVelocity, TCaster>()
        where TArchetype : struct, IArchetypeSchema<TArchetype>, IArchetypeComponent<TTransform>, IArchetypeComponent<TVelocity>, IArchetypeComponent<TCaster>
        where TTransform : struct, IPhysicsComponent<TTransform, Transform2D>
        where TVelocity : struct, IPhysicsComponent<TVelocity, Velocity2D>
        where TCaster : struct, IPhysicsComponent<TCaster, Caster2D> =>
        Register(new CasterRegistration<TWorld, TArchetype, TTransform, TVelocity, TCaster>(_registrations.Count));

    /// <summary>
    /// Advances every registered entity by <paramref name="deltaTime"/>. Invalid component data throws before any component is written.
    /// </summary>
    public void Step(float deltaTime)
    {
        ThrowIfDisposed();
        if (!float.IsFinite(deltaTime) || deltaTime <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime), deltaTime, "The step length must be finite and positive.");
        }

        GeneratedQuery.ValidateWorld<TWorld>();
        _stepped = true;
        ClearEvents();

        var bodyCount = 0;
        foreach (Registration registration in _registrations)
        {
            registration.Layout(bodyCount);
            bodyCount += registration.SlotCount;
        }

        _simulation.BeginGather(bodyCount);
        _errors.Clear();
        foreach (Registration registration in _registrations)
        {
            _runner.Run(new GatherJob(registration, _simulation, _errors), registration.SlotCount);
        }

        if (_errors.First is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        _simulation.Step(deltaTime, _runner);
        foreach (Registration registration in _registrations)
        {
            _runner.Run(new ScatterJob(registration, _simulation), registration.SlotCount);
        }

        PublishEvents();
    }

    public JobHandle DispatchContactBegins<TA, TB, THandler>(THandler handler)
        where TA : struct, IArchetypeSchema<TA>
        where TB : struct, IArchetypeSchema<TB>
        where THandler : IContactBeginHandler<TWorld, TA, TB>
    {
        var (start, count, swap) = Locate<TA, TB, ContactBeginRecord>(_contactBegins, ordered: false);
        return Schedule(new ContactBeginJob<TA, TB, THandler>(_contactBegins.Records, start, swap, handler), count);
    }

    public JobHandle DispatchContactEnds<TA, TB, THandler>(THandler handler)
        where TA : struct, IArchetypeSchema<TA>
        where TB : struct, IArchetypeSchema<TB>
        where THandler : IContactEndHandler<TWorld, TA, TB>
    {
        var (start, count, swap) = Locate<TA, TB, PairRecord>(_contactEnds, ordered: false);
        return Schedule(new ContactEndJob<TA, TB, THandler>(_contactEnds.Records, start, swap, handler), count);
    }

    public JobHandle DispatchContactHits<TA, TB, THandler>(THandler handler)
        where TA : struct, IArchetypeSchema<TA>
        where TB : struct, IArchetypeSchema<TB>
        where THandler : IContactHitHandler<TWorld, TA, TB>
    {
        var (start, count, swap) = Locate<TA, TB, ContactHitRecord>(_contactHits, ordered: false);
        return Schedule(new ContactHitJob<TA, TB, THandler>(_contactHits.Records, start, swap, handler), count);
    }

    public JobHandle DispatchSensorBegins<TSensor, TVisitor, THandler>(THandler handler)
        where TSensor : struct, IArchetypeSchema<TSensor>
        where TVisitor : struct, IArchetypeSchema<TVisitor>
        where THandler : ISensorBeginHandler<TWorld, TSensor, TVisitor>
    {
        var (start, count, _) = Locate<TSensor, TVisitor, PairRecord>(_sensorBegins, ordered: true);
        return Schedule(new SensorBeginJob<TSensor, TVisitor, THandler>(_sensorBegins.Records, start, handler), count);
    }

    public JobHandle DispatchSensorEnds<TSensor, TVisitor, THandler>(THandler handler)
        where TSensor : struct, IArchetypeSchema<TSensor>
        where TVisitor : struct, IArchetypeSchema<TVisitor>
        where THandler : ISensorEndHandler<TWorld, TSensor, TVisitor>
    {
        var (start, count, _) = Locate<TSensor, TVisitor, PairRecord>(_sensorEnds, ordered: true);
        return Schedule(new SensorEndJob<TSensor, TVisitor, THandler>(_sensorEnds.Records, start, handler), count);
    }

    public JobHandle DispatchCastHits<TCaster, TTarget, THandler>(THandler handler)
        where TCaster : struct, IArchetypeSchema<TCaster>
        where TTarget : struct, IArchetypeSchema<TTarget>
        where THandler : ICastHitHandler<TWorld, TCaster, TTarget>
    {
        var (start, count, _) = Locate<TCaster, TTarget, CastHitRecord>(_castHits, ordered: true);
        return Schedule(new CastHitJob<TCaster, TTarget, THandler>(_castHits.Records, start, handler), count);
    }

    /// <summary>
    /// Appends every non-sensor collider overlapping the circle, each entity once. Queries see the end of the last step and may run concurrently
    /// with each other, but not with <see cref="Step"/>.
    /// </summary>
    public void OverlapCircle(Vector2 center, float radius, CollisionFilter filter, List<PhysicsEntity> results)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(results);
        if (!IsFinite(center) || !float.IsFinite(radius) || radius < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "The circle must be finite with a radius that is not negative.");
        }

        _simulation.OverlapCircle(center, radius, filter, results);
    }

    /// <summary>Appends every non-sensor collider overlapping the box, each entity once, testing exact shapes rather than their bounds.</summary>
    public void OverlapAabb(Aabb bounds, CollisionFilter filter, List<PhysicsEntity> results)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(results);
        if (!IsFinite(bounds.Min) || !IsFinite(bounds.Max) || bounds.Min.X > bounds.Max.X || bounds.Min.Y > bounds.Max.Y)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), bounds, "The box must be finite with its minimum not above its maximum.");
        }

        _simulation.OverlapAabb(bounds, filter, results);
    }

    /// <summary>Finds the nearest non-sensor collider along the ray; a collider containing the origin is never hit.</summary>
    public bool RayCast(Vector2 origin, Vector2 translation, CollisionFilter filter, out RayHit hit)
    {
        ThrowIfDisposed();
        if (!IsFinite(origin) || !IsFinite(translation))
        {
            throw new ArgumentOutOfRangeException(nameof(translation), translation, "The ray must be finite.");
        }

        return _simulation.RayCast(origin, translation, filter, out hit);
    }

    /// <summary>Converts a query result into a typed handle when it belongs to <typeparamref name="TArchetype"/>. Liveness is not checked.</summary>
    public bool TryGet<TArchetype>(PhysicsEntity entity, out Entity<TWorld, TArchetype> typed) where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        ThrowIfDisposed();
        if (_registrationByArchetype.TryGetValue(typeof(TArchetype), out var registration) && registration == entity.Registration)
        {
            typed = GeneratedQuery.CreateEntity<TWorld, TArchetype>(entity.Slot, entity.Generation);
            return true;
        }

        typed = default;
        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            throw new ObjectDisposedException(nameof(PhysicsWorld<TWorld>));
        }

        _simulation.Dispose();
        Volatile.Write(ref _live, 0);
    }

    private void Register(Registration registration)
    {
        ThrowIfDisposed();
        if (_stepped)
        {
            throw new InvalidOperationException("Archetypes must be registered before the first step.");
        }

        if (!_registrationByArchetype.TryAdd(registration.Archetype, registration.Index))
        {
            throw new InvalidOperationException($"{registration.Archetype} is already registered with this physics world.");
        }

        _registrations.Add(registration);
    }

    private (int Start, int Count, bool Swap) Locate<TA, TB, TRecord>(EventBuckets<TRecord> buckets, bool ordered) where TRecord : struct, IPairRecord
    {
        ThrowIfDisposed();
        var first = RegistrationOf<TA>();
        var second = RegistrationOf<TB>();

        // Contact records keep their bodies in key order, so a handler that names the later registration first sees them swapped.
        var swap = !ordered && first > second;
        var (start, count) = swap ? buckets.Get(second, first) : buckets.Get(first, second);
        return (start, count, swap);
    }

    private int RegistrationOf<TArchetype>() =>
        _registrationByArchetype.TryGetValue(typeof(TArchetype), out var registration)
            ? registration
            : throw new InvalidOperationException($"{typeof(TArchetype)} is not registered with this physics world.");

    private static JobHandle Schedule<TJob>(TJob job, int count) where TJob : struct, IRangeJob => count == 0 ? default : GeneratedQuery.Schedule<TWorld, TJob>(job, count);

    private void PublishEvents()
    {
        SimulationEvents events = _simulation.Events;
        _contactBegins.Fill(events.ContactBegins, _registrations.Count);
        _contactEnds.Fill(events.ContactEnds, _registrations.Count);
        _contactHits.Fill(events.ContactHits, _registrations.Count);
        _sensorBegins.Fill(events.SensorBegins, _registrations.Count);
        _sensorEnds.Fill(events.SensorEnds, _registrations.Count);
        _castHits.Fill(events.CastHits, _registrations.Count);
    }

    private void ClearEvents()
    {
        _contactBegins.Clear();
        _contactEnds.Clear();
        _contactHits.Clear();
        _sensorBegins.Clear();
        _sensorEnds.Clear();
        _castHits.Clear();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static Entity<TWorld, TArchetype> Handle<TArchetype>(BodyKey key) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        GeneratedQuery.CreateEntity<TWorld, TArchetype>(key.Slot, key.Generation);

    private readonly struct GatherJob(Registration registration, PhysicsSimulation simulation, GatherErrors errors) : IRangeJob
    {
        public void ExecuteRange(int start, int end) => registration.Gather(simulation, start, end, errors);
    }

    private readonly struct ScatterJob(Registration registration, PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end) => registration.Scatter(simulation, start, end);
    }

    private readonly struct ContactBeginJob<TA, TB, THandler>(ContactBeginRecord[] records, int offset, bool swap, THandler handler) : IRangeJob
        where TA : struct, IArchetypeSchema<TA>
        where TB : struct, IArchetypeSchema<TB>
        where THandler : IContactBeginHandler<TWorld, TA, TB>
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                ContactBeginRecord record = records[offset + index];
                ContactBeginEvent contact = swap ? record.Event with { Normal = -record.Event.Normal } : record.Event;
                handler.OnContactBegin(Handle<TA>(swap ? record.Pair.B : record.Pair.A), Handle<TB>(swap ? record.Pair.A : record.Pair.B), contact);
            }
        }
    }

    private readonly struct ContactEndJob<TA, TB, THandler>(PairRecord[] records, int offset, bool swap, THandler handler) : IRangeJob
        where TA : struct, IArchetypeSchema<TA>
        where TB : struct, IArchetypeSchema<TB>
        where THandler : IContactEndHandler<TWorld, TA, TB>
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                BodyPair pair = records[offset + index].Pair;
                handler.OnContactEnd(Handle<TA>(swap ? pair.B : pair.A), Handle<TB>(swap ? pair.A : pair.B), default);
            }
        }
    }

    private readonly struct ContactHitJob<TA, TB, THandler>(ContactHitRecord[] records, int offset, bool swap, THandler handler) : IRangeJob
        where TA : struct, IArchetypeSchema<TA>
        where TB : struct, IArchetypeSchema<TB>
        where THandler : IContactHitHandler<TWorld, TA, TB>
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                ContactHitRecord record = records[offset + index];
                ContactHitEvent hit = swap ? record.Event with { Normal = -record.Event.Normal } : record.Event;
                handler.OnContactHit(Handle<TA>(swap ? record.Pair.B : record.Pair.A), Handle<TB>(swap ? record.Pair.A : record.Pair.B), hit);
            }
        }
    }

    private readonly struct SensorBeginJob<TSensor, TVisitor, THandler>(PairRecord[] records, int offset, THandler handler) : IRangeJob
        where TSensor : struct, IArchetypeSchema<TSensor>
        where TVisitor : struct, IArchetypeSchema<TVisitor>
        where THandler : ISensorBeginHandler<TWorld, TSensor, TVisitor>
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                BodyPair pair = records[offset + index].Pair;
                handler.OnSensorBegin(Handle<TSensor>(pair.A), Handle<TVisitor>(pair.B), default);
            }
        }
    }

    private readonly struct SensorEndJob<TSensor, TVisitor, THandler>(PairRecord[] records, int offset, THandler handler) : IRangeJob
        where TSensor : struct, IArchetypeSchema<TSensor>
        where TVisitor : struct, IArchetypeSchema<TVisitor>
        where THandler : ISensorEndHandler<TWorld, TSensor, TVisitor>
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                BodyPair pair = records[offset + index].Pair;
                handler.OnSensorEnd(Handle<TSensor>(pair.A), Handle<TVisitor>(pair.B), default);
            }
        }
    }

    private readonly struct CastHitJob<TCaster, TTarget, THandler>(CastHitRecord[] records, int offset, THandler handler) : IRangeJob
        where TCaster : struct, IArchetypeSchema<TCaster>
        where TTarget : struct, IArchetypeSchema<TTarget>
        where THandler : ICastHitHandler<TWorld, TCaster, TTarget>
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                CastHitRecord record = records[offset + index];
                handler.OnCastHit(Handle<TCaster>(record.Pair.A), Handle<TTarget>(record.Pair.B), record.Event);
            }
        }
    }
}
