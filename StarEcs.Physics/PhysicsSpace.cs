using System.Numerics;
using StarEcs.Gpu;
using StarEcs.Scheduling;
using static System.FormattableString;

namespace StarEcs.Physics;

/// <summary>A rigid or immovable body as the contact tests see it for one tick: one entry of the body index.</summary>
internal struct BodyEntry
{
    public Entity Entity;

    /// <summary>Where the body was when the tick began.</summary>
    public double StartX, StartY, StartZ;

    /// <summary>How far the body's origin travels in the tick. Contacts change it to the path the body ends up taking.</summary>
    public Vector3 Path;

    /// <summary>The path the motion step gave a body that then had a contact, which it follows until that contact.</summary>
    public Vector3 FirstPath;

    /// <summary>The rotation contact tests use, and the rotation the motion step left, which ray casts and range queries use.</summary>
    public Quaternion StartRotation, EndRotation;

    public Vector3 Linear;
    public Vector3 Angular;

    /// <summary>The velocities the body began the tick with, before the tick's forces, the angular one in the body frame of the start rotation.</summary>
    public Vector3 StartLinear, StartAngular;

    public Vector3 InverseInertia;
    public float InverseMass;
    public int Shape;
    public CollisionFilter Filter;

    /// <summary>The pile the body was solved in, or -1.</summary>
    public int Pile;

    /// <summary>When the body's first contact of the tick happened, or infinity. Later contacts found along its old path are dropped.</summary>
    public float ContactTime;

    /// <summary>When a second-leg hit put the body on another path, with the body it met, for the rest of the tick, or 1.</summary>
    public float StopTime;

    /// <summary>Where the body is at <see cref="StopTime"/>, if that is before the end of the tick. From there it goes straight to the end of its path.</summary>
    public Vector3 AtStop;

    /// <summary>How far overlaps at the start of the tick push the body.</summary>
    public Vector3 Push;

    /// <summary>The step call in which a contact last changed the body, so each call writes a changed body back once.</summary>
    public int TouchedIn;

    public bool IsRigid;

    /// <summary>Whether the body has left the index since the step built it, so no ray or range query finds it: it was destroyed, or is now held.</summary>
    public readonly bool IsGone => !Entity.IsAlive || (IsRigid && Entity.HasTag<Held>());

    /// <summary>Where a body with a contact stands when its second leg begins: at its first contact, pushed out of any overlap.</summary>
    public readonly Vector3 AtContact => FirstPath * ContactTime + Push;

    /// <summary>Where the body goes to by itself: to where it meets another on its second leg, or else to the end of its path.</summary>
    public readonly Vector3 AloneTo => StopTime < 1 ? AtStop : Path;

    /// <summary>
    /// Where the body's origin is, relative to its start, at <paramref name="time"/> in the tick. A body without a contact follows its path; one with a
    /// contact follows its first path until then and goes straight on afterwards. From a second-leg hit on, either moves with the body it met.
    /// </summary>
    public readonly Vector3 OffsetAt(float time)
    {
        if (StopTime < 1 && time >= StopTime) return AtStop + (Path - AtStop) * ((time - StopTime) / (1 - StopTime));
        if (StopTime <= ContactTime) return AloneTo * (time / StopTime);
        if (time < ContactTime) return FirstPath * time;
        Vector3 atContact = AtContact;
        return atContact + (AloneTo - atContact) * ((time - ContactTime) / (StopTime - ContactTime));
    }

    /// <summary>How far the body would go in the rest of the tick at the velocity it has at <paramref name="time"/>, if nothing changed it.</summary>
    public readonly Vector3 LegAfter(float time)
    {
        float left = 1 - time;
        if (StopTime < 1 && time >= StopTime) return (Path - AtStop) * (left / (1 - StopTime));
        if (StopTime <= ContactTime) return AloneTo * (left / StopTime);
        if (time < ContactTime) return FirstPath * left;
        return (AloneTo - AtContact) * (left / (StopTime - ContactTime));
    }

    /// <summary>
    /// The body as an impulse sees it. Its angular velocity is the one the motion step ended with, in the body frame of the end rotation, so that rotation
    /// turns it and the inertia into the world frame; any other would make a spinning body gain or lose angular momentum in a contact.
    /// </summary>
    public readonly ImpulseBody ForImpulse => new() { Linear = Linear, Angular = Angular, Rotation = EndRotation, InverseInertia = InverseInertia, InverseMass = InverseMass };
}

/// <summary>A particle an interceptor can hit, standing where it was when the interceptor phase began.</summary>
internal struct TargetEntry
{
    public Entity Entity;
    public double X, Y, Z;
    public Vector3 Linear;
    public float Radius;
    public float InverseMass;
    public float Restitution, Friction;
    public CollisionFilter Filter;
    public bool Touched;
}

/// <summary>
/// The physics of one world. One tick is <see cref="StepBodies{TWorld}"/>, <see cref="StepInterceptors{TWorld}"/> and
/// <see cref="StepParticles{TWorld}"/>, in that order; each blocks until its work is done and replaces <see cref="Contacts"/> with its own. Between calls the
/// game reads the contacts and may spawn or destroy entities. Every archetype that includes <see cref="RigidBody"/>, <see cref="Particle"/> or
/// <see cref="ImmovableBody"/> takes part, and those with a <see cref="Collider"/> or a <see cref="ParticleCollider"/> collide. A rigid body takes no part while it
/// has the <see cref="Held"/> tag. The step works only on StarEcs scheduler threads, and with the scheduler in single-threaded mode two runs from the same state
/// give identical results.
/// </summary>
public sealed class PhysicsSpace
{
    /// <summary>The shortest and longest tick a step accepts, in seconds.</summary>
    public const double MinStepSeconds = 0.02, MaxStepSeconds = 0.2;

    /// <summary>
    /// The longest ray <see cref="RayCast(in Ray, out RayHit)"/> accepts, in metres: a million kilometres, far beyond any body's reach of the origin. The cast works on the ray's
    /// path in floats, and the square of a much longer path is infinite.
    /// </summary>
    public const float MaxRayLength = 1e12f;

    /// <summary>
    /// How near, as a share of the smaller body's size, two bodies must be to be solved together with the pile they are in even if they would not touch: a push
    /// from the rest of the pile may bring them together in the course of the tick.
    /// </summary>
    private const float NearShare = 0.1f;

    private enum Phase
    {
        /// <summary>No body step has completed.</summary>
        None,
        Bodies,
        Interceptors,
        Particles,
    }

    private Phase _phase;
    private Type? _world;

    /// <summary>Runs jobs in that world. There is one once a step call has named the world.</summary>
    private WorldJobs? _worldJobs;

    /// <summary>1 from when a step call begins until it completes. It stays 1 after a call that threw, whose space, like its world, is in no state to go on.</summary>
    private int _stepping;
    private int _call;

    /// <summary>Counts the body steps, so that whoever keeps a copy of the bodies can tell when it is out of date.</summary>
    internal int BodyStep;

    /// <summary>Casts batches on the graphics card. There is one once a batch was big enough for it and the program had a card.</summary>
    internal CardRays? OnCard;

    /// <summary>1 while a batch of rays is being cast.</summary>
    private int _batching;

    /// <summary>The first invalid ray of the running batch, or <see cref="int.MaxValue"/>.</summary>
    private int _firstInvalidRay;

    internal double Seconds;
    internal ShapeTable Table = ShapeTable.Empty;

    internal BodyEntry[] Bodies = [];
    internal Bounds[] BodyBounds = [];
    internal int BodyCount;
    internal readonly BoxTree BodyTree = new();

    internal TargetEntry[] Targets = [];
    internal Bounds[] TargetBounds = [];
    internal int TargetCount;
    internal readonly BoxTree TargetTree = new();

    /// <summary>What the counting queries add up, and what the interceptor survey finds.</summary>
    internal int Counter;
    internal int InterceptorCount;
    internal uint InterceptorMask;

    /// <summary>The first body found with a shape id the registry does not hold, if any.</summary>
    internal int InvalidShapeFound;
    internal Entity InvalidShapeEntity;
    internal int InvalidShapeId;

    /// <summary>1 once a query has found a body that is not finite, and the first one found.</summary>
    private int _notFiniteFound;
    private Entity _notFinite;

    internal readonly ThreadChunks<ContactBuffer> ThreadContacts = new();
    private readonly ThreadChunks<NearBuffer> _threadNear = new();
    private readonly PileSolver _piles;
    private readonly ContactBuffer _pending = new(), _resolved = new();
    private ContactOrder[] _order = [];

    /// <summary>The much lighter bodies one second leg meets, each with when it meets them, as the fraction of the leg.</summary>
    private readonly List<(int Entry, float Time)> _light = [];

    /// <summary>The much heavier bodies near one second leg, which may reach a body whose way changes there.</summary>
    private readonly List<int> _heavy = [];

    /// <summary>The body that a second-leg hit put on another path, and those of its pile that go with it.</summary>
    private readonly HashSet<int> _shoved = [];

    private int[] _touched = new int[16];
    private int _touchedCount;
    private int[] _touchedTargets = new int[16];
    private int _touchedTargetCount;

    public PhysicsSpace() => _piles = new PileSolver(this);

    /// <summary>The shapes bodies of this space refer to.</summary>
    public ShapeRegistry Shapes { get; } = new();

    /// <summary>The contacts of the most recent step call.</summary>
    public ContactList Contacts { get; } = new();

    /// <summary>
    /// Moves every rigid body that is not held by <paramref name="seconds"/> under its wrench and drag, then finds and resolves the contacts among the bodies that
    /// have a collider. It empties the wrenches of the held ones.
    /// Throws <see cref="ArgumentOutOfRangeException"/> for a tick outside <see cref="MinStepSeconds"/> to
    /// <see cref="MaxStepSeconds"/>, and <see cref="InvalidOperationException"/> when called out of order, for a second world type, when a body's shape id
    /// is not registered, when a body is not finite after its move, or when an archetype in the schema has only a part of a body or of a collider.
    /// </summary>
    public void StepBodies<TWorld>(double seconds) where TWorld : struct, IWorld
    {
        if (!(seconds >= MinStepSeconds && seconds <= MaxStepSeconds))
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, $"A physics tick must be from {MinStepSeconds} to {MaxStepSeconds} seconds.");

        BeginCall<TWorld>(nameof(StepBodies), _phase is Phase.None or Phase.Particles, "the first call of a tick, after StepParticles");
        Seconds = seconds;
        BodyStep++;
        Table = Shapes.Table;

        Counter = 0;
        InvalidShapeFound = 0;
        StepQueries.CountShapedQuery<TWorld>(this).Complete();
        if (InvalidShapeFound != 0)
            throw new InvalidOperationException($"{InvalidShapeEntity} has shape id {InvalidShapeId}, which is not registered in this space's ShapeRegistry.");

        ReserveBodies(Counter);
        BodyCount = 0;
        StepQueries.MoveRigidQuery<TWorld>(this).Complete();
        StepQueries.MoveRigidWithoutColliderQuery<TWorld>(this).Complete();
        StepQueries.ClearHeldWrenchesQuery<TWorld>().Complete();
        StepQueries.GatherImmovableQuery<TWorld>(this).Complete();
        ThrowIfNotFinite();

        BodyTree.Build(BodyBounds.AsSpan(0, BodyCount));
        if (BodyCount > 0) Ecs.ScheduleRange<TWorld, PairJob>(new PairJob(this), BodyCount, JobWeightHint.Huge).Complete();
        ResolveBodyContacts<TWorld>();
        EndCall(Phase.Bodies);
    }

    /// <summary>
    /// Moves every particle tagged <see cref="Interceptor"/> along its velocity for the tick and resolves the first thing each one hits: a rigid or immovable
    /// body, or another particle standing where it is.
    /// Throws <see cref="InvalidOperationException"/> when called out of order, when an interceptor is no longer finite, or when one hits a rigid body whose velocity
    /// or spin was written since <see cref="StepBodies{TWorld}"/>.
    /// </summary>
    public void StepInterceptors<TWorld>() where TWorld : struct, IWorld
    {
        BeginCall<TWorld>(nameof(StepInterceptors), _phase == Phase.Bodies, "after StepBodies");
        InterceptorCount = 0;
        InterceptorMask = 0;
        TargetCount = 0;
        StepQueries.SurveyInterceptorsQuery<TWorld>(this).Complete();
        if (InterceptorCount > 0)
        {
            Counter = 0;
            StepQueries.CountTargetsQuery<TWorld>(this, InterceptorMask).Complete();
            ReserveTargets(Counter);
            StepQueries.GatherTargetsQuery<TWorld>(this, InterceptorMask).Complete();
        }

        TargetTree.Build(TargetBounds.AsSpan(0, TargetCount));
        if (InterceptorCount > 0) StepQueries.CastInterceptorsQuery<TWorld>(this).Complete();
        ThrowIfNotFinite();
        FinishParticleContacts();
        EndCall(Phase.Interceptors);
    }

    /// <summary>
    /// Moves every particle not tagged <see cref="Interceptor"/> along its velocity for the tick and resolves the first rigid or immovable body each one hits.
    /// A particle without a collider hits nothing and moves its whole path.
    /// Throws <see cref="InvalidOperationException"/> when called out of order, when a particle is no longer finite, or when one hits a rigid body whose velocity or
    /// spin was written since <see cref="StepBodies{TWorld}"/>.
    /// </summary>
    public void StepParticles<TWorld>() where TWorld : struct, IWorld
    {
        BeginCall<TWorld>(nameof(StepParticles), _phase == Phase.Interceptors, "after StepInterceptors");
        StepQueries.CastParticlesQuery<TWorld>(this).Complete();
        StepQueries.MoveParticlesWithoutColliderQuery<TWorld>(this).Complete();
        ThrowIfNotFinite();
        FinishParticleContacts();
        EndCall(Phase.Particles);
    }

    /// <summary>
    /// Finds the closest rigid or immovable body along <paramref name="ray"/>; of two at the same distance, the one with the lower index
    /// entry, every time. Particles are not seen, and a body that is held, or destroyed since the step, is skipped. The ray is tested against each body only along
    /// the stretch within the body's reach, in doubles, so a hit is as precise far along a long ray as near its start. The distance is a float, so far along a long
    /// ray it is only as precise as a float of that size; the hit's point, in doubles, is not.
    /// <para>
    /// A ray without a radius that goes into a box hits it on the surface. Every other hit is within the touching tolerance of a body that size before the
    /// surface: of a ray with a radius, on a sphere or a capsule, or where a ray comes that near a box without reaching it.
    /// </para>
    /// <para>
    /// Bodies stand where the most recent <see cref="StepBodies{TWorld}"/> left them, so the answers hold from the end of one <see cref="StepBodies{TWorld}"/>
    /// until the next one starts. The particle phases do not move bodies, so the answers are the same before and after them. A body that game code moves or
    /// spawns in that time is seen where the step left it, or not at all, until the next <see cref="StepBodies{TWorld}"/>.
    /// </para>
    /// <para>
    /// May be called from any number of threads at once, and allocates nothing. Calling it while a step call of this space runs on another thread is not
    /// supported: the step rewrites what the cast reads, and the check that throws for it is a courtesy, not a lock.
    /// </para>
    /// Throws <see cref="InvalidOperationException"/> before the first <see cref="StepBodies{TWorld}"/>, <see cref="ArgumentException"/> for a ray with a
    /// direction that is not a unit vector, a number that is not finite, or a negative length or radius, and <see cref="ArgumentOutOfRangeException"/> for a
    /// ray longer than <see cref="MaxRayLength"/>.
    /// </summary>
    public bool RayCast(in Ray ray, out RayHit hit)
    {
        if (!RayChecks.IsValid(ray)) throw RayChecks.Describe(ray, "The ray", nameof(ray));
        EnsureQueryable(nameof(RayCast));
        return Cast(ray, out hit);
    }

    /// <summary>
    /// Casts every ray of <paramref name="rays"/> on all cores and waits for the hits: <c>hits[i]</c> is what <see cref="RayCast(in Ray, out RayHit)"/> gives for
    /// <c>rays[i]</c>. A ray that hits nothing leaves a default hit, whose entity is none. Hits beyond the number of rays stay as they are.
    /// <para>
    /// The answers hold as long as those of a single cast. One batch runs at a time in a space; single casts and range queries may run beside it. It allocates
    /// nothing once its buffers have grown.
    /// </para>
    /// <para>
    /// When the program has an <see cref="Ecs.Accelerator"/>, big batches are cast on the graphics card. A hit then agrees with that of a single cast within the
    /// touching tolerance, and of two bodies at the same distance either may be the one.
    /// </para>
    /// Throws <see cref="ArgumentException"/> when there is less room for hits than there are rays, what a single cast throws for the first invalid ray, whose
    /// place it names, and <see cref="InvalidOperationException"/> before the first <see cref="StepBodies{TWorld}"/> and while another batch is running.
    /// After an exception for a ray, the hits are unspecified.
    /// </summary>
    public unsafe void RayCast(ReadOnlySpan<Ray> rays, Span<RayHit> hits)
    {
        if (hits.Length < rays.Length) throw new ArgumentException($"There is room for {hits.Length} hits and there are {rays.Length} rays.", nameof(hits));
        EnsureQueryable(nameof(RayCast));
        if (Interlocked.CompareExchange(ref _batching, 1, 0) != 0) throw new InvalidOperationException("RayCast was called with a batch before another batch of this space had completed.");

        _firstInvalidRay = int.MaxValue;
        fixed (Ray* firstRay = rays)
        fixed (RayHit* firstHit = hits)
            if (rays.Length > 0 && !CastOnCard(firstRay, firstHit, rays.Length)) _worldJobs!.Run(new RayBatchJob(this, firstRay, firstHit), rays.Length, RayBatchJob.WeightOf(rays.Length));

        int invalid = _firstInvalidRay;
        Volatile.Write(ref _batching, 0);
        if (invalid != int.MaxValue) throw RayChecks.Describe(rays[invalid], $"Ray {invalid}", nameof(rays));
    }

    /// <summary>Casts a batch on the graphics card, or returns false when it is too small, there is no card, or the card cannot do it right.</summary>
    private unsafe bool CastOnCard(Ray* rays, RayHit* hits, int count)
    {
        if (count < CardRays.SmallestBatch || Ecs.Accelerator is not { } card) return false;
        if (OnCard?.Card != card) OnCard = new CardRays(this, card);
        return OnCard.Cast(_worldJobs!, rays, hits, count);
    }

    /// <summary>Whether an invalid ray of the running batch was reported.</summary>
    internal bool HasInvalidRay => Volatile.Read(ref _firstInvalidRay) != int.MaxValue;

    /// <summary>Notes that ray <paramref name="index"/> of the running batch is invalid. The batch reports the first of them.</summary>
    internal void ReportInvalidRay(int index)
    {
        int first = Volatile.Read(ref _firstInvalidRay);
        while (index < first)
        {
            int before = Interlocked.CompareExchange(ref _firstInvalidRay, index, first);
            if (before == first) return;
            first = before;
        }
    }

    /// <summary>Casts one valid ray.</summary>
    internal bool Cast(in Ray ray, out RayHit hit)
    {
        var origin = new Double3(ray.OriginX, ray.OriginY, ray.OriginZ);
        Double3 path = Double3.Of(ray.Direction) * ray.Length;
        if (ray.Radius == 0)
        {
            var cast = new PointCast(this, origin, path, ray.Direction, ray.Length, ray.Mask, ray.Group);
            BodyTree.QueryRay(origin.X, origin.Y, origin.Z, path.X, path.Y, path.Z, 0, 1, ref cast);
            hit = cast.Found ? HitAt(ray, origin, path, cast.Entry, cast.Time, cast.Normal, cast.Point) : default;
            return cast.Found;
        }

        var ball = new BodyCast(this, origin, path, 0, 1, ray.Radius, new CollisionFilter(0, ray.Mask, ray.Group), moving: false);
        BodyTree.QueryRay(origin.X, origin.Y, origin.Z, path.X, path.Y, path.Z, ray.Radius, 1, ref ball);
        hit = ball.Found ? HitAt(ray, origin, path, ball.Entry, ball.Time, ball.Hit.Normal, ball.Hit.Point) : default;
        return ball.Found;
    }

    /// <summary>The public form of a hit at <paramref name="time"/> of the path, with its normal toward the body and its point from where the ray then is.</summary>
    private RayHit HitAt(in Ray ray, Double3 origin, Double3 path, int entry, double time, Vector3 normal, Vector3 point)
    {
        Double3 at = origin + path * time + point;
        return new RayHit
        {
            Entity = Bodies[entry].Entity,
            Distance = (float)(time * ray.Length),
            PointX = at.X,
            PointY = at.Y,
            PointZ = at.Z,
            NormalX = -normal.X,
            NormalY = -normal.Y,
            NormalZ = -normal.Z,
        };
    }

    /// <summary>
    /// Finds every rigid or immovable body whose shape, not its bounding sphere, comes within the query's radius of its centre. A radius of
    /// zero asks which bodies contain the centre. It writes as many hits as fit into <paramref name="hits"/> and returns the number of bodies found, which is
    /// larger than <c>hits.Length</c> when the buffer was too small. Hits come in index order, not by distance; the same query on the same index gives the
    /// same order.
    /// <para>
    /// It sees what <see cref="RayCast(in Ray, out RayHit)"/> sees, its answers hold for as long, and it may be called as <see cref="RayCast(in Ray, out RayHit)"/> may. Any finite radius works:
    /// the index is searched in doubles and distances are measured in floats from each body's own position, so even <see cref="float.MaxValue"/> does not
    /// overflow.
    /// </para>
    /// Throws <see cref="InvalidOperationException"/> before the first <see cref="StepBodies{TWorld}"/> and <see cref="ArgumentException"/> for a number that
    /// is not finite or a negative radius.
    /// </summary>
    public int QueryRange(in RangeQuery query, Span<RangeHit> hits)
    {
        ValidateRange(query);
        EnsureQueryable(nameof(QueryRange));
        var visitor = new BodyRange(this, query, hits);
        BodyTree.QueryBox(Bounds.OfSphere(new Double3(query.CentreX, query.CentreY, query.CentreZ), query.Radius), ref visitor);
        return visitor.Count;
    }

    /// <summary>
    /// As <see cref="QueryRange"/>, for the particles the interceptor phase indexed, where they stood when
    /// <see cref="StepInterceptors{TWorld}"/> began. That is not every particle: only those not tagged <see cref="Interceptor"/> whose layers some
    /// interceptor's mask covered this tick. A particle on a layer no interceptor aims at is never found, and in a tick without interceptors nothing is.
    /// A target destroyed since the phase is skipped.
    /// <para>
    /// Callable only between <see cref="StepInterceptors{TWorld}"/> and <see cref="StepParticles{TWorld}"/>, from any number of threads at once; otherwise it
    /// throws <see cref="InvalidOperationException"/>. As for <see cref="RayCast(in Ray, out RayHit)"/>, a call while a step call runs on another thread is not supported.
    /// </para>
    /// </summary>
    public int QueryParticleRange(in RangeQuery query, Span<RangeHit> hits)
    {
        ValidateRange(query);
        if (_phase != Phase.Interceptors || Volatile.Read(ref _stepping) != 0)
            throw new InvalidOperationException("QueryParticleRange may be called only between StepInterceptors and StepParticles.");

        var visitor = new TargetRange(this, query, hits);
        TargetTree.QueryBox(Bounds.OfSphere(new Double3(query.CentreX, query.CentreY, query.CentreZ), query.Radius), ref visitor);
        return visitor.Count;
    }

    private static void ValidateRange(in RangeQuery query)
    {
        if (!(double.IsFinite(query.CentreX) && double.IsFinite(query.CentreY) && double.IsFinite(query.CentreZ)))
            throw new ArgumentException("The range query's centre is not finite.", nameof(query));
        if (!(float.IsFinite(query.Radius) && query.Radius >= 0)) throw new ArgumentException("The range query's radius is not a finite number of at least zero.", nameof(query));
    }

    private void EnsureQueryable(string call)
    {
        if (_phase == Phase.None) throw new InvalidOperationException($"{call} needs a completed StepBodies: bodies are seen where the most recent one left them.");
        if (Volatile.Read(ref _stepping) != 0) throw new InvalidOperationException($"{call} may not be called before the step call that began has completed.");
    }

    private void BeginCall<TWorld>(string call, bool inOrder, string place) where TWorld : struct, IWorld
    {
        if (!inOrder) throw new InvalidOperationException($"{call} was called out of order: its place is {place}.");
        if (_world is null)
        {
            BodyValidation.ThrowIfSchemaHasPartial();
            _world = typeof(TWorld);
            _worldJobs = new WorldJobs<TWorld>();
        }

        if (_world != typeof(TWorld)) throw new InvalidOperationException($"This space steps world {_world}; it cannot also step {typeof(TWorld)}.");
        // The last check, because it marks the call as begun: one refused above leaves the space as it was.
        if (Interlocked.CompareExchange(ref _stepping, 1, 0) != 0) throw new InvalidOperationException($"{call} was called before another step call of this space had completed.");

        _call++;
        Contacts.Clear();
        ThreadContacts.Reset();
        _threadNear.Reset();
    }

    private void EndCall(Phase completed)
    {
        _phase = completed;
        Volatile.Write(ref _stepping, 0);
    }

    /// <summary>Notes a body whose state is not finite, for the running call to throw once its queries are done. Any thread may call it.</summary>
    internal void ReportNotFinite(Entity body)
    {
        if (Interlocked.CompareExchange(ref _notFiniteFound, 1, 0) == 0) _notFinite = body;
    }

    /// <summary>
    /// Throws if a query of this call reported a body that is not finite. In the index such a body would hide healthy ones from each other, from rays and from range
    /// queries, so no call completes with one.
    /// </summary>
    private void ThrowIfNotFinite()
    {
        if (_notFiniteFound == 0) return;

        throw new InvalidOperationException($"The state of {_notFinite} is not finite: {Describe(_notFinite)}.");
    }

    /// <summary>Where a body is and how it moves, as far as its archetype says.</summary>
    private static string Describe(Entity body)
    {
        PositionComponent position = body.Read<PositionComponent>();
        string state = Invariant($"position ({position.X}, {position.Y}, {position.Z})");
        if (body.Has<RotationComponent>())
        {
            RotationComponent rotation = body.Read<RotationComponent>();
            state += Invariant($", rotation ({rotation.X}, {rotation.Y}, {rotation.Z}, {rotation.W})");
        }

        if (body.Has<LinearVelocityComponent>())
        {
            LinearVelocityComponent linear = body.Read<LinearVelocityComponent>();
            state += Invariant($", velocity ({linear.X}, {linear.Y}, {linear.Z})");
        }

        if (body.Has<AngularVelocityComponent>())
        {
            AngularVelocityComponent angular = body.Read<AngularVelocityComponent>();
            state += Invariant($", spin ({angular.X}, {angular.Y}, {angular.Z})");
        }

        return state;
    }

    private void ReserveBodies(int count)
    {
        if (Bodies.Length >= count) return;
        int capacity = Math.Max(count, Bodies.Length * 2);
        Bodies = new BodyEntry[capacity];
        BodyBounds = new Bounds[capacity];
    }

    private void ReserveTargets(int count)
    {
        if (Targets.Length >= count) return;
        int capacity = Math.Max(count, Targets.Length * 2);
        Targets = new TargetEntry[capacity];
        TargetBounds = new Bounds[capacity];
    }

    /// <summary>How far apart the surfaces of two bodies may be for the bodies to be near.</summary>
    internal static float NearReach(in ShapeData a, in ShapeData b) => NearShare * MathF.Min(a.BoundRadius, b.BoundRadius);

    /// <summary>Records the bounds of body entry <paramref name="index"/> on its path, grown so that the bounds of near bodies overlap.</summary>
    internal void SetBodyBounds(int index, in BodyEntry body, in ShapeData shape) => BodyBounds[index] = BoundsOf(body, shape, Vector3.Zero);

    /// <summary>
    /// The box around a body from where it is at <paramref name="from"/>, relative to its start, to the end of its path. Contact tests see the body turned as it was
    /// when the tick began, wherever it is on its way, and ray casts and range queries see it at the end, turned as the motion step left it; the box holds both. It
    /// is grown by more than any touching tolerance, and by half the distance at which the body is near one that is no smaller.
    /// </summary>
    private static Bounds BoundsOf(in BodyEntry body, in ShapeData shape, Vector3 from)
    {
        var start = new Double3(body.StartX, body.StartY, body.StartZ);
        float margin = 0.5f * NearShare * shape.BoundRadius + 0.02f;
        if (shape.Extents is null) return Bounds.OfPath(start + from, start + body.Path, shape.BoundRadius + margin);

        (Vector3 low, Vector3 high) = shape.Extents.Of(body.StartRotation);
        (Vector3 endLow, Vector3 endHigh) = body.EndRotation == body.StartRotation ? (low, high) : shape.Extents.Of(body.EndRotation);
        var grow = new Vector3(margin);
        low = Vector3.Min(low + Vector3.Min(from, body.Path), endLow + body.Path) - grow;
        high = Vector3.Max(high + Vector3.Max(from, body.Path), endHigh + body.Path) + grow;
        return new Bounds(start + low, start + high);
    }

    /// <summary>Records the bounds of target entry <paramref name="index"/>: its sphere where it stands.</summary>
    internal void SetTargetBounds(int index, in TargetEntry target) => TargetBounds[index] = Bounds.OfSphere(new Double3(target.X, target.Y, target.Z), target.Radius);

    /// <summary>The pair search of one range of body entries: one job range.</summary>
    private readonly struct PairJob(PhysicsSpace space) : IRangeJob
    {
        public void ExecuteRange(int start, int end) => space.FindPairs(start, end);
    }

    /// <summary>
    /// Tests each rigid body of the range against the bodies whose bounds overlap its own. Two rigid bodies are tested from the one with the smaller shape, or
    /// the lower index when they are the same size, so hundreds of craft inside one carrier are shared out among the workers. An immovable body is tested
    /// only from the rigid one.
    /// </summary>
    private void FindPairs(int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            if (!Bodies[index].IsRigid) continue;
            var visitor = new PairVisitor(this, index);
            BodyTree.QueryBox(BodyBounds[index], ref visitor);
        }
    }

    private readonly struct PairVisitor(PhysicsSpace space, int searching) : IBoxVisitor
    {
        public void Visit(int found)
        {
            if (found == searching) return;
            BodyEntry[] bodies = space.Bodies;
            ShapeTable table = space.Table;
            (int first, int second) = (searching, found);
            if (bodies[found].IsRigid)
            {
                float size = table.Shapes[bodies[searching].Shape].BoundRadius, foundSize = table.Shapes[bodies[found].Shape].BoundRadius;
                if (foundSize < size || (foundSize == size && found < searching)) return;

                // Whichever body searches, the one with the lower index comes first in the contact.
                if (found < searching) (first, second) = (found, searching);
            }

            ref readonly BodyEntry a = ref bodies[first];
            ref readonly BodyEntry b = ref bodies[second];
            if (!CollisionFilter.Allows(a.Filter, b.Filter)) return;

            var offset = new Vector3((float)(b.StartX - a.StartX), (float)(b.StartY - a.StartY), (float)(b.StartZ - a.StartZ));
            Vector3 motion = b.Path - a.Path;
            ref readonly ShapeData shapeA = ref table.Shapes[a.Shape];
            ref readonly ShapeData shapeB = ref table.Shapes[b.Shape];
            bool hits = ShapeMath.SweepShapes(table, shapeA, a.StartRotation, shapeB, b.StartRotation, offset, motion, NearReach(shapeA, shapeB), default, false, out SweepHit hit,
                out bool near, out int patches);
            if (hits || near) space._threadNear.Current.Add(new NearPair(first, second, patches, near, hits));
            if (!hits || hit.Time == 0) return;

            Vector3 fromA = a.Path * hit.Time + hit.Point;
            space.ThreadContacts.Current.Add(
                new Contact
                {
                    A = a.Entity,
                    B = b.Entity,
                    PointX = a.StartX + fromA.X,
                    PointY = a.StartY + fromA.Y,
                    PointZ = a.StartZ + fromA.Z,
                    NormalX = hit.Normal.X,
                    NormalY = hit.Normal.Y,
                    NormalZ = hit.Normal.Z,
                    Time = hit.Time,
                    Depth = hit.Depth,
                },
                new ContactExtra { EntryA = first, EntryB = second, LeverA = hit.Point, LeverB = hit.Point - (offset + motion * hit.Time) });
        }
    }

    /// <summary>
    /// Solves the piles of bodies that lie against each other, and then resolves the other contacts the pair search found, in order of time. A contact later than
    /// the first contact of either of its rigid bodies was found along a path that body no longer takes, so it is dropped. A body with a contact follows its old
    /// path until then and its new velocity afterwards.
    /// </summary>
    private void ResolveBodyContacts<TWorld>() where TWorld : struct, IWorld
    {
        _pending.Count = 0;
        foreach (ContactBuffer buffer in ThreadContacts.Used)
        {
            for (int index = 0; index < buffer.Count; index++) _pending.Add(buffer.Items[index], buffer.Extras[index]);
        }

        _resolved.Count = 0;
        _touchedCount = 0;
        int count = _pending.Count;
        _piles.Solve<TWorld>(_threadNear.Used, _resolved);
        foreach (ref readonly PileBody body in _piles.SolvedBodies)
            if (body.Entry >= 0)
                Touch(body.Entry, ref Bodies[body.Entry]);
        if (count == 0 && _touchedCount == 0) return;

        if (_order.Length < count) _order = new ContactOrder[Math.Max(count, _order.Length * 2)];
        Span<ContactOrder> order = _order.AsSpan(0, count);
        for (int index = 0; index < count; index++) order[index] = new ContactOrder(_pending.Items[index].Time, _pending.Extras[index].EntryA, _pending.Extras[index].EntryB, index);
        order.Sort();

        ShapeTable table = Table;
        foreach (ContactOrder key in order)
        {
            int index = key.Index;
            Contact contact = _pending.Items[index];
            ContactExtra extra = _pending.Extras[index];
            ref BodyEntry a = ref Bodies[extra.EntryA];
            ref BodyEntry b = ref Bodies[extra.EntryB];
            if (contact.Time > a.ContactTime || contact.Time > b.ContactTime) continue;

            a.ContactTime = contact.Time;
            Touch(extra.EntryA, ref a);
            if (b.IsRigid)
            {
                b.ContactTime = contact.Time;
                Touch(extra.EntryB, ref b);
            }

            ref readonly ShapeData shapeA = ref table.Shapes[a.Shape];
            ref readonly ShapeData shapeB = ref table.Shapes[b.Shape];
            var normal = new Vector3(contact.NormalX, contact.NormalY, contact.NormalZ);
            ImpulseBody impulseA = a.ForImpulse, impulseB = b.ForImpulse;
            Response.Resolve(ref impulseA, ref impulseB, extra.LeverA, extra.LeverB, normal, Response.CombineRestitution(shapeA.Restitution, shapeB.Restitution),
                Response.CombineFriction(shapeA.Friction, shapeB.Friction), out contact.ClosingSpeed, out contact.NormalImpulse, out _);
            (a.Linear, a.Angular) = (impulseA.Linear, impulseA.Angular);
            (b.Linear, b.Angular) = (impulseB.Linear, impulseB.Angular);

            if (contact.Depth > 0)
            {
                float shared = a.InverseMass + b.InverseMass;
                a.Push -= normal * (contact.Depth * a.InverseMass / shared);
                b.Push += normal * (contact.Depth * b.InverseMass / shared);
            }

            _resolved.Add(contact, extra);
        }

        // Every body with a contact goes on with its new velocity for the rest of the tick. All second legs are placed, and the index grown to hold them,
        // before any is swept, so each sweep sees where every other body is going.
        float seconds = (float)Seconds;
        Span<int> touched = _touched.AsSpan(0, _touchedCount);
        touched.Sort();
        foreach (int entry in touched)
        {
            ref BodyEntry body = ref Bodies[entry];
            if (body.ContactTime == 0)
            {
                ExtendBounds(entry, body, body.Push, table.Shapes[body.Shape]);
                continue;
            }

            body.FirstPath = body.Path;
            Vector3 atContact = body.AtContact;
            body.Path = atContact + body.Linear * (seconds * (1 - body.ContactTime));
            ExtendBounds(entry, body, atContact, table.Shapes[body.Shape]);
        }

        foreach (int entry in touched) SweepSecondLeg(entry, table);

        // A second-leg hit may have changed the paths of bodies without a contact, which join the bodies written back.
        for (int index = 0; index < _touchedCount; index++)
        {
            ref readonly BodyEntry body = ref Bodies[_touched[index]];
            PositionComponent.Ref position = PositionComponent.Of(body.Entity);
            (position.X, position.Y, position.Z) = (body.StartX + body.Path.X, body.StartY + body.Path.Y, body.StartZ + body.Path.Z);
            WriteVelocities(body);
            if (body.Pile < 0) continue;
            RotationComponent.Ref rotation = RotationComponent.Of(body.Entity);
            (rotation.X, rotation.Y, rotation.Z, rotation.W) = (body.EndRotation.X, body.EndRotation.Y, body.EndRotation.Z, body.EndRotation.W);
        }

        Contacts.Add(_resolved);
    }

    /// <summary>Grows a body's box in the index to hold its second leg, which begins at <paramref name="from"/> and goes to the end of its path.</summary>
    private void ExtendBounds(int entry, in BodyEntry body, Vector3 from, in ShapeData shape) => BodyTree.Extend(entry, BoundsOf(body, shape, from));

    /// <summary>
    /// Sweeps the second leg of a body that had a contact against every body it may meet, with the filter and touching rule of the pair search. From the first
    /// hit on both bodies go on together for the rest of the tick, at the velocity their shared momentum gives them, so the next tick finds the pair touching at
    /// time 0. It changes only their paths: there is no impulse and no contact. Were they to stop instead, things in a fast ship would be left behind in the
    /// world until its rear wall hit them; this way it does not matter how fast the ship is. The other body leaves its path where it is at that moment. One whose
    /// contact comes later was already resolved, and that cannot be undone: the swept body goes with it.
    /// <para>
    /// A body that meets a much heavier one does not change its path: the heavy body goes on as if it had met nothing and takes the light one along.
    /// </para>
    /// <para>
    /// Of a pair that was solved in a pile only those pieces are swept that have no patch, because the paths already take the others into account. Bodies that are
    /// still in each other are not swept at all: they would meet at once, and one that a turning hull then takes along gets only its path and not its turn. If a
    /// body of a pile is put on another path, the much lighter ones that lie against it go with it.
    /// </para>
    /// </summary>
    /// <remarks>
    /// This is one pass in entry order, and it does not follow all that a hit sets off. Each sweep sees the paths of the bodies before it as they were changed,
    /// but a change also alters a path that other bodies were already swept against: a body that a hit put on another path can still run into a third, or a
    /// third into it, which the next tick finds as an overlap, or which goes unnoticed when the two are clear of each other again within the tick. The other
    /// body's motion is the line from where it is when the leg begins to where it is when the leg ends, exact except for a body that turns in between.
    /// </remarks>
    private void SweepSecondLeg(int entry, ShapeTable table)
    {
        ref BodyEntry body = ref Bodies[entry];
        Vector3 from = body.AtContact, to = body.AloneTo;
        if (to == from || body.StopTime <= body.ContactTime) return;

        float boundRadius = table.Shapes[body.Shape].BoundRadius;
        var origin = new Double3(body.StartX, body.StartY, body.StartZ);
        _light.Clear();
        _heavy.Clear();
        var met = new LegVisitor(this, table, entry, from, to - from);
        BodyTree.QueryBox(Bounds.OfPath(origin + from, origin + to, boundRadius), ref met);

        float start = body.ContactTime, duration = body.StopTime - start, stop = body.StopTime;
        if (met.Found)
        {
            stop = start + met.Time * duration;
            Vector3 at = from + (to - from) * met.Time;
            ref BodyEntry other = ref Bodies[met.Other];
            Vector3 otherAt = other.OffsetAt(stop);
            bool otherIsSettled = other.StopTime <= stop || (!float.IsPositiveInfinity(other.ContactTime) && other.ContactTime > stop);
            if (IsMuchLighter(body, other))
            {
                TakeAlong(entry, ref body, stop, at, other, table);
            }
            else if (otherIsSettled)
            {
                GoOn(entry, ref body, stop, at, other.Path - otherAt, table);
            }
            else
            {
                Vector3 shared = (body.LegAfter(stop) * other.InverseMass + other.LegAfter(stop) * body.InverseMass) / (body.InverseMass + other.InverseMass);
                GoOn(entry, ref body, stop, at, shared, table);
                GoOn(met.Other, ref other, stop, otherAt, shared, table);
            }
        }

        foreach ((int lightEntry, float legTime) in _light)
        {
            float time = start + legTime * duration;
            if (time > stop) continue;
            ref BodyEntry light = ref Bodies[lightEntry];
            TakeAlong(lightEntry, ref light, time, light.OffsetAt(time), body, table);
        }
    }

    /// <summary>
    /// Whether <paramref name="other"/> goes on when <paramref name="body"/> meets it on a second leg: it is at least ten times as heavy, or immovable, whose
    /// going on is to stand still.
    /// </summary>
    internal static bool IsMuchLighter(in BodyEntry body, in BodyEntry other) => body.InverseMass >= 10 * other.InverseMass;

    /// <summary>
    /// Makes a body that is at <paramref name="at"/> at <paramref name="time"/> move by <paramref name="leg"/> in the rest of the tick, unless one of the much
    /// heavier ones near the second leg reaches it before the tick ends and takes it along. Without that a ship that moves would run over things inside it.
    /// </summary>
    private void GoOn(int entry, ref BodyEntry body, float time, Vector3 at, Vector3 leg, ShapeTable table)
    {
        Vector3 change = at + leg - body.Path;
        (body.StopTime, body.AtStop, body.Path) = (time, at, at + leg);
        Touch(entry, ref body);
        Shove(entry, body, time, change, table);

        int first = -1;
        float earliest = 1;
        foreach (int heavy in _heavy)
        {
            if (!IsMuchLighter(body, Bodies[heavy]) || !Meets(body, Bodies[heavy], at, leg, time, 1, table, out SweepHit hit)) continue;
            if (first < 0 || hit.Time < earliest) (first, earliest) = (heavy, hit.Time);
        }

        if (first >= 0) TakeAlong(entry, ref body, time + earliest * (1 - time), at + leg * earliest, Bodies[first], table);
        else ExtendBounds(entry, body, at, table.Shapes[body.Shape]);
    }

    /// <summary>Makes a light body that is at <paramref name="at"/> at <paramref name="time"/> move as <paramref name="heavy"/> does from then on.</summary>
    private void TakeAlong(int entry, ref BodyEntry light, float time, Vector3 at, in BodyEntry heavy, ShapeTable table)
    {
        Vector3 path = at + heavy.Path - heavy.OffsetAt(time), change = path - light.Path;
        (light.StopTime, light.AtStop, light.Path) = (time, at, path);
        ExtendBounds(entry, light, at, table.Shapes[light.Shape]);
        Touch(entry, ref light);
        Shove(entry, light, time, change, table);
    }

    /// <summary>
    /// Changes the paths of the much lighter bodies that lie against a body of a pile, directly or through one another, as that body's path was changed from
    /// <paramref name="time"/> on. So they stay where the pile's solution put them against it. Without that a hull that is shoved would leave its cargo behind,
    /// beyond its walls.
    /// </summary>
    private void Shove(int entry, in BodyEntry body, float time, Vector3 change, ShapeTable table)
    {
        if (body.Pile < 0 || _piles.LightestIn(body.Pile) < 10 * body.InverseMass) return;

        _shoved.Clear();
        _shoved.Add(entry);
        ReadOnlySpan<PilePair> pairs = _piles.PairsOf(body.Pile);
        int before;
        do
        {
            before = _shoved.Count;
            foreach (ref readonly PilePair pair in pairs)
            {
                bool hasA = _shoved.Contains(pair.A);
                if (hasA == _shoved.Contains(pair.B)) continue;
                int next = hasA ? pair.B : pair.A;
                ref BodyEntry light = ref Bodies[next];
                if (!light.IsRigid || !IsMuchLighter(light, body)) continue;

                _shoved.Add(next);
                Vector3 at = light.OffsetAt(time);
                (light.StopTime, light.AtStop, light.Path) = (time, at, light.Path + change);
                ExtendBounds(next, light, at, table.Shapes[light.Shape]);
                Touch(next, ref light);
            }
        }
        while (_shoved.Count > before);
    }

    /// <summary>
    /// Whether a body that goes by <paramref name="leg"/> from <paramref name="from"/> between two moments of the tick meets another one. The other's motion is
    /// taken as the straight line from where it is at the first moment to where it is at the second. That is exact for a body that does not turn in between;
    /// for one that does, its turn is smoothed into one line, and the test is an approximation.
    /// </summary>
    private static bool Meets(in BodyEntry a, in BodyEntry b, Vector3 from, Vector3 leg, float startTime, float endTime, ShapeTable table, out SweepHit hit) =>
        Meets(a, b, from, leg, startTime, endTime, table, default, false, out hit);

    /// <summary>As above, but leaves out the pieces that have a patch in <paramref name="solved"/>, whose A is body b if <paramref name="flipped"/>.</summary>
    private static bool Meets(in BodyEntry a, in BodyEntry b, Vector3 from, Vector3 leg, float startTime, float endTime, ShapeTable table, ReadOnlySpan<Patch> solved, bool flipped,
        out SweepHit hit)
    {
        hit = default;
        if (!CollisionFilter.Allows(a.Filter, b.Filter)) return false;

        Vector3 atStart = b.OffsetAt(startTime);
        Vector3 offset = new Vector3((float)(b.StartX - a.StartX), (float)(b.StartY - a.StartY), (float)(b.StartZ - a.StartZ)) + atStart - from;
        Vector3 motion = b.OffsetAt(endTime) - atStart - leg;
        return ShapeMath.SweepShapes(table, table.Shapes[a.Shape], a.StartRotation, table.Shapes[b.Shape], b.StartRotation, offset, motion, 0, solved, flipped, out hit, out _, out _);
    }

    /// <summary>
    /// Whether two bodies stay, over a leg of the first, so near to where they were against each other when the tick began that only pieces which were near then
    /// can touch.
    /// </summary>
    private static bool StayTogether(in BodyEntry a, in BodyEntry b, Vector3 from, Vector3 leg, ShapeTable table)
    {
        float reach = NearReach(table.Shapes[a.Shape], table.Shapes[b.Shape]);
        Vector3 first = b.OffsetAt(a.ContactTime) - from, last = b.OffsetAt(a.StopTime) - from - leg;
        return MathF.Max(first.LengthSquared(), last.LengthSquared()) <= reach * reach;
    }

    /// <summary>
    /// Tests one second leg against a body the index found. A much lighter body does not end the leg, so it is only listed, and a much heavier one is listed
    /// whether the leg meets it or not.
    /// </summary>
    private struct LegVisitor(PhysicsSpace space, ShapeTable table, int first, Vector3 from, Vector3 leg) : IBoxVisitor
    {
        public bool Found;
        public float Time;
        public float Depth;
        public int Other;

        public void Visit(int second)
        {
            if (second == first) return;
            BodyEntry[] bodies = space.Bodies;
            ref readonly BodyEntry a = ref bodies[first];
            ref readonly BodyEntry b = ref bodies[second];
            bool isSolved = space._piles.IsSolved(first, second, out ReadOnlySpan<Patch> solved, out bool staysInside);
            if (staysInside) return;
            if (b.IsRigid && IsMuchLighter(a, b)) space._heavy.Add(second);
            if (isSolved && StayTogether(a, b, from, leg, table)) return;
            if (!Meets(a, b, from, leg, a.ContactTime, a.StopTime, table, solved, flipped: b.IsRigid && second < first, out SweepHit hit)) return;
            if (b.IsRigid && IsMuchLighter(b, a)) space._light.Add((second, hit.Time));
            else if (!Found || HitOrder.IsBetter(hit, second, new SweepHit { Time = Time, Depth = Depth }, Other)) (Found, Time, Depth, Other) = (true, hit.Time, hit.Depth, second);
        }
    }

    /// <summary>
    /// Finishes a particle phase. Each particle has already applied its own half of its contact; here the other halves land, in buffer order, on the bodies
    /// and particles that were hit, and their new velocities are written back. It throws if such a body's velocity or spin was written since the last call.
    /// </summary>
    private void FinishParticleContacts()
    {
        _touchedCount = 0;
        _touchedTargetCount = 0;
        Contacts.EnsureCapacity(ThreadContacts.Capacity);
        foreach (ContactBuffer buffer in ThreadContacts.Used)
        {
            for (int index = 0; index < buffer.Count; index++)
            {
                ref readonly ContactExtra extra = ref buffer.Extras[index];
                if (extra.HitParticle)
                {
                    ref TargetEntry target = ref Targets[extra.EntryB];
                    target.Linear += extra.ImpulseOnB * target.InverseMass;
                    if (target.Touched) continue;
                    target.Touched = true;
                    if (_touchedTargetCount == _touchedTargets.Length) Array.Resize(ref _touchedTargets, _touchedTargetCount * 2);
                    _touchedTargets[_touchedTargetCount++] = extra.EntryB;
                }
                else
                {
                    ref BodyEntry body = ref Bodies[extra.EntryB];
                    if (!body.IsRigid) continue;
                    if (body.TouchedIn != _call) ThrowIfVelocityWasWritten(body);
                    ImpulseBody impulse = body.ForImpulse;
                    impulse.Apply(extra.ImpulseOnB, extra.LeverB);
                    (body.Linear, body.Angular) = (impulse.Linear, impulse.Angular);
                    Touch(extra.EntryB, ref body);
                }
            }

            Contacts.Add(buffer);
        }

        for (int index = 0; index < _touchedCount; index++)
        {
            ref readonly BodyEntry body = ref Bodies[_touched[index]];
            if (body.Entity.IsAlive) WriteVelocities(body);
        }

        // Only interceptors hit targets, so in the particle phase this list is empty.
        for (int index = 0; index < _touchedTargetCount; index++)
        {
            ref TargetEntry target = ref Targets[_touchedTargets[index]];
            target.Touched = false;
            if (!target.Entity.IsAlive) continue;
            LinearVelocityComponent.Ref linear = LinearVelocityComponent.Of(target.Entity);
            (linear.X, linear.Y, linear.Z) = (target.Linear.X, target.Linear.Y, target.Linear.Z);
        }
    }

    /// <summary>
    /// Throws if a body about to get its first impulse of this call no longer has the velocity and spin that the step left it with. The impulses are added to the
    /// step's own copy and the sum is written back, so what was written in between would be lost.
    /// </summary>
    private static void ThrowIfVelocityWasWritten(in BodyEntry body)
    {
        LinearVelocityComponent linear = body.Entity.Read<LinearVelocityComponent>();
        AngularVelocityComponent angular = body.Entity.Read<AngularVelocityComponent>();
        if (new Vector3(linear.X, linear.Y, linear.Z) == body.Linear && new Vector3(angular.X, angular.Y, angular.Z) == body.Angular) return;

        throw new InvalidOperationException(Invariant($"{body.Entity} was hit, but its velocity or spin was written since {nameof(StepBodies)} moved it, and the hit would undo that. ")
            + Invariant($"It has the velocity ({linear.X}, {linear.Y}, {linear.Z}) and the spin ({angular.X}, {angular.Y}, {angular.Z}), and the step left it with the velocity ")
            + Invariant($"({body.Linear.X}, {body.Linear.Y}, {body.Linear.Z}) and the spin ({body.Angular.X}, {body.Angular.Y}, {body.Angular.Z}). ")
            + $"Write them before {nameof(StepBodies)} or after {nameof(StepParticles)}.");
    }

    private void Touch(int entry, ref BodyEntry body)
    {
        if (body.TouchedIn == _call) return;
        body.TouchedIn = _call;
        if (_touchedCount == _touched.Length) Array.Resize(ref _touched, _touchedCount * 2);
        _touched[_touchedCount++] = entry;
    }

    private static void WriteVelocities(in BodyEntry body)
    {
        LinearVelocityComponent.Ref linear = LinearVelocityComponent.Of(body.Entity);
        (linear.X, linear.Y, linear.Z) = (body.Linear.X, body.Linear.Y, body.Linear.Z);
        AngularVelocityComponent.Ref angular = AngularVelocityComponent.Of(body.Entity);
        (angular.X, angular.Y, angular.Z) = (body.Angular.X, body.Angular.Y, body.Angular.Z);
    }
}

/// <summary>
/// The search of one ray, or one leg of a particle's tick, through the body index. It keeps the first hit, as <see cref="HitOrder"/> orders them. A leg runs
/// from <paramref name="start"/>, in world metres, along <paramref name="path"/>, over the part of the tick from <paramref name="startTime"/> to
/// <paramref name="endTime"/>; a hit's <see cref="Time"/> is the fraction of the leg, and its point is relative to where the leg is at that time.
/// </summary>
internal struct BodyCast(PhysicsSpace space, Double3 start, Double3 path, float startTime, float endTime, float radius, CollisionFilter filter, bool moving) : IRayVisitor
{
    public bool Found;
    public int Entry;
    public SweepHit Hit;
    public double Time;

    /// <summary>
    /// A particle (<paramref name="moving"/>) meets each body where the body is at each moment of the leg, turned as it was when the tick began, and both
    /// filters must agree. A ray meets each body where it now stands, and only the ray's mask and group decide.
    /// </summary>
    public double Visit(int item, double latest)
    {
        ref readonly BodyEntry body = ref space.Bodies[item];
        SweepHit hit;
        double time;
        if (moving)
        {
            if (!CollisionFilter.Allows(filter, body.Filter)) return latest;
            if (!SweepPieces(body, latest, out hit, out time)) return latest;
        }
        else
        {
            if (!CollisionFilter.Sees(filter.Mask, filter.Group, body.Filter.Layers, body.Filter.Group)) return latest;
            Double3 position = new Double3(body.StartX, body.StartY, body.StartZ) + body.Path;
            if (!SweepPiece(body, body.EndRotation, start - position, path, latest, out hit, out time)) return latest;
        }

        if (Found && !HitOrder.IsBetter(time, hit.Depth, item, Time, Hit.Depth, Entry)) return latest;
        if (body.IsGone) return latest;
        (Found, Entry, Hit, Time) = (true, item, hit, time);
        return time;
    }

    /// <summary>
    /// Sweeps the leg against a body in the pieces of the tick in which the body moves in a straight line: its first path, its second leg after a contact,
    /// and the rest of the tick once a second-leg hit changed its way. The first piece with a hit has the earliest.
    /// </summary>
    private readonly bool SweepPieces(in BodyEntry body, double latest, out SweepHit hit, out double time)
    {
        double span = endTime - startTime, latestTime = startTime + latest * span;
        var bodyStart = new Double3(body.StartX, body.StartY, body.StartZ);
        for (float pieceStart = startTime; pieceStart < endTime && pieceStart <= latestTime;)
        {
            float pieceEnd = endTime;
            if (body.ContactTime > pieceStart && body.ContactTime < pieceEnd) pieceEnd = body.ContactTime;
            if (body.StopTime > pieceStart && body.StopTime < pieceEnd) pieceEnd = body.StopTime;

            double from = (pieceStart - startTime) / span, to = (pieceEnd - startTime) / span;
            Vector3 bodyAt = body.OffsetAt(pieceStart);
            Double3 relativeStart = start + path * from - (bodyStart + bodyAt);
            Double3 relativeMotion = path * (to - from) - (body.OffsetAt(pieceEnd) - bodyAt);
            if (SweepPiece(body, body.StartRotation, relativeStart, relativeMotion, Math.Min(1, (latest - from) / (to - from)), out hit, out double pieceTime))
            {
                time = from + pieceTime * (to - from);
                return true;
            }

            pieceStart = pieceEnd;
        }

        (hit, time) = (default, 0);
        return false;
    }

    /// <summary>
    /// Sweeps a stretch over which the leg moves by <paramref name="motion"/> relative to the body, starting at <paramref name="relativeStart"/> from its
    /// origin. Only the part within the body's reach is swept, in floats from where it begins, so the sweep's tolerance is that of the body's own size; the
    /// hit's time comes back as the fraction of the whole stretch.
    /// </summary>
    private readonly bool SweepPiece(in BodyEntry body, Quaternion rotation, Double3 relativeStart, Double3 motion, double latest, out SweepHit hit, out double time)
    {
        ShapeTable table = space.Table;
        ref readonly ShapeData shape = ref table.Shapes[body.Shape];
        if (!Reach.Clip(relativeStart, motion, Reach.Of(shape.BoundRadius, radius), out double from, out double to) || from > latest)
        {
            (hit, time) = (default, 0);
            return false;
        }

        Vector3 offset = (relativeStart + motion * from).ToVector3(), stretch = (motion * (to - from)).ToVector3();
        if (radius == 0)
        {
            // A point is tested against eight pieces at a time, and a ball against one after another.
            if (!HullCast.Find(table, body.Shape, rotation, offset, stretch, Reach.Latest(from, to, latest), out hit, out double part))
            {
                time = 0;
                return false;
            }

            time = from + part * (to - from);
            return time <= latest;
        }

        if (!ShapeMath.SweepBall(table, radius, shape, rotation, -offset, -stretch, Reach.Latest(from, to, latest), out hit))
        {
            time = 0;
            return false;
        }

        time = from + hit.Time * (to - from);
        return time <= latest;
    }
}

/// <summary>
/// The search of one interceptor's leg through the particles that stand still for it, as <see cref="BodyCast"/> searches the bodies. It keeps the first hit,
/// as <see cref="HitOrder"/> orders them.
/// </summary>
internal struct TargetCast(PhysicsSpace space, Double3 start, Double3 path, float radius, CollisionFilter filter) : IRayVisitor
{
    public bool Found;
    public int Entry;
    public SweepHit Hit;
    public double Time;

    public double Visit(int item, double latest)
    {
        ref readonly TargetEntry target = ref space.Targets[item];
        if (!CollisionFilter.Allows(filter, target.Filter)) return latest;
        Double3 relativeStart = start - new Double3(target.X, target.Y, target.Z);
        if (!Reach.Clip(relativeStart, path, Reach.Of(target.Radius, radius), out double from, out double to) || from > latest) return latest;

        Vector3 offset = (relativeStart + path * from).ToVector3(), stretch = (path * (to - from)).ToVector3();
        if (!PrimitiveMath.Sweep(WorldPrimitive.Ball(Vector3.Zero, radius), WorldPrimitive.Ball(-offset, target.Radius), -stretch, Reach.Latest(from, to, latest), out SweepHit hit))
            return latest;
        double time = from + hit.Time * (to - from);
        if (time > latest) return latest;
        if (Found && !HitOrder.IsBetter(time, hit.Depth, item, Time, Hit.Depth, Entry)) return latest;
        if (!target.Entity.IsAlive) return latest;
        (Found, Entry, Hit, Time) = (true, item, hit, time);
        return time;
    }
}

/// <summary>Collects the bodies a range query finds into the caller's buffer, counting the ones that do not fit.</summary>
internal ref struct BodyRange(PhysicsSpace space, RangeQuery query, Span<RangeHit> hits) : IBoxVisitor
{
    private readonly Span<RangeHit> _hits = hits;

    public int Count;

    public void Visit(int item)
    {
        ref readonly BodyEntry body = ref space.Bodies[item];
        if (!CollisionFilter.Sees(query.Mask, query.Group, body.Filter.Layers, body.Filter.Group)) return;
        double dx = body.StartX + body.Path.X - query.CentreX, dy = body.StartY + body.Path.Y - query.CentreY, dz = body.StartZ + body.Path.Z - query.CentreZ;
        ShapeTable table = space.Table;
        ref readonly ShapeData shape = ref table.Shapes[body.Shape];
        float distance = Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) <= float.MaxValue
            ? ShapeMath.DistanceToOrigin(table, shape, body.EndRotation, new Vector3((float)dx, (float)dy, (float)dz), query.Radius)
            : (float)Math.Max(Math.Sqrt(dx * dx + dy * dy + dz * dz) - shape.BoundRadius, 0);
        if (!(distance <= query.Radius) || body.IsGone) return;
        if (Count < _hits.Length) _hits[Count] = new RangeHit { Entity = body.Entity, Distance = distance };
        Count++;
    }
}

/// <summary>Collects the indexed particles a range query finds into the caller's buffer, counting the ones that do not fit.</summary>
internal ref struct TargetRange(PhysicsSpace space, RangeQuery query, Span<RangeHit> hits) : IBoxVisitor
{
    private readonly Span<RangeHit> _hits = hits;

    public int Count;

    public void Visit(int item)
    {
        ref readonly TargetEntry target = ref space.Targets[item];
        if (!CollisionFilter.Sees(query.Mask, query.Group, target.Filter.Layers, target.Filter.Group)) return;
        double x = target.X - query.CentreX, y = target.Y - query.CentreY, z = target.Z - query.CentreZ;
        float distance = MathF.Max((float)Math.Sqrt(x * x + y * y + z * z) - target.Radius, 0);
        if (!(distance <= query.Radius) || !target.Entity.IsAlive) return;
        if (Count < _hits.Length) _hits[Count] = new RangeHit { Entity = target.Entity, Distance = distance };
        Count++;
    }
}

/// <summary>
/// Where a contact between bodies stands in the order contacts are resolved: by time, then by the entries of its pair, which find at most one contact a tick.
/// Which thread found a contact, and so where it sits in the found list, does not change the order.
/// </summary>
internal readonly record struct ContactOrder(float Time, int EntryA, int EntryB, int Index) : IComparable<ContactOrder>
{
    public int CompareTo(ContactOrder other)
    {
        int byTime = Time.CompareTo(other.Time);
        if (byTime != 0) return byTime;
        int byA = EntryA.CompareTo(other.EntryA);
        return byA != 0 ? byA : EntryB.CompareTo(other.EntryB);
    }
}
