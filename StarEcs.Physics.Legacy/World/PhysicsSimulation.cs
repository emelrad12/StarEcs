using System.Numerics;
using StarEcs.Scheduling;

namespace StarEcs.Physics.Legacy;

internal interface IPairRecord
{
    BodyPair Pair { get; }
}

internal readonly record struct ContactBeginRecord(BodyPair Pair, ContactBeginEvent Event) : IPairRecord;

internal readonly record struct ContactHitRecord(BodyPair Pair, ContactHitEvent Event) : IPairRecord;

/// <summary>The caster is <see cref="BodyPair.A"/> and the target <see cref="BodyPair.B"/>.</summary>
internal readonly record struct CastHitRecord(BodyPair Pair, CastHitEvent Event) : IPairRecord;

/// <summary>A pair-only event; for sensor events the sensor is <see cref="BodyPair.A"/>.</summary>
internal readonly record struct PairRecord(BodyPair Pair) : IPairRecord;

internal sealed class SimulationEvents
{
    internal List<ContactBeginRecord> ContactBegins { get; } = [];

    internal List<PairRecord> ContactEnds { get; } = [];

    internal List<ContactHitRecord> ContactHits { get; } = [];

    internal List<PairRecord> SensorBegins { get; } = [];

    internal List<PairRecord> SensorEnds { get; } = [];

    internal List<CastHitRecord> CastHits { get; } = [];

    internal void Clear()
    {
        ContactBegins.Clear();
        ContactEnds.Clear();
        ContactHits.Clear();
        SensorBegins.Clear();
        SensorEnds.Clear();
        CastHits.Clear();
    }
}

/// <summary>
/// The ECS-independent step pipeline over packed bodies: swept broadphase, narrowphase, contact cache, soft-step solve, events and continuous
/// collision against static bodies. Each parallel phase runs to completion through an <see cref="IPhaseRunner"/>.
/// </summary>
internal sealed partial class PhysicsSimulation(ResolvedSettings settings) : IDisposable
{
    private readonly HierarchicalGrid _grid = new(settings.GridCellSize);
    private readonly HierarchicalGrid _sweepGrid = new(settings.GridCellSize);
    private readonly ContactCache _cache = new();
    private readonly ContactTransitions _transitions = new();
    private readonly GraphColoring _coloring = new();
    private readonly SoftStepSolver _solver = new();
    private readonly ThreadLocal<List<ProxyPair>> _pairLists = new(() => [], trackAllValues: true);
    private readonly ThreadLocal<QueryScratch> _scratch = new(() => new(), trackAllValues: false);
    private Pose[] _startPoses = [];
    private Proxy[] _proxies = [];
    private Aabb[] _proxyBounds = [];
    private int _proxyCount;
    private ProxyPair[] _pairs = [];
    private int _pairCount;
    private ContactConstraint[] _constraints = [];
    private int[] _constraintContacts = [];
    private int[] _contactConstraints = [];
    private int _constraintCount;
    private ConstraintBodies[] _constraintBodies = [];
    private bool[] _bodyIsStatic = [];
    private int[] _fastBodies = [];
    private int _fastCount;
    private Aabb[] _sweepBounds = [];
    private Pose[] _endPoses = [];
    private int[] _casters = [];
    private int _casterCount;
    private CastResult[] _castResults = [];

    internal ResolvedSettings Settings => settings;

    internal SolverBody[] Bodies { get; private set; } = [];

    internal BodyInfo[] Infos { get; private set; } = [];

    internal int BodyCount { get; private set; }

    internal SimulationEvents Events { get; } = new();

    internal void BeginGather(int bodyCount)
    {
        BodyCount = bodyCount;
        if (Bodies.Length < bodyCount)
        {
            var capacity = Math.Max(bodyCount, 2 * Bodies.Length);
            Bodies = new SolverBody[capacity];
            Infos = new BodyInfo[capacity];
            _startPoses = new Pose[capacity];
            _endPoses = new Pose[capacity];
            _bodyIsStatic = new bool[capacity];
        }
    }

    internal void Step(float deltaTime, IPhaseRunner runner)
    {
        Events.Clear();
        SolverContext context = SolverContext.Create(settings, deltaTime);
        runner.Run(new StartPoseJob(this), BodyCount);
        BuildProxies(deltaTime, runner);
        BuildGrid(runner);
        FindPairs(runner);

        _cache.BeginStep(_pairCount);
        runner.Run(new NarrowphaseJob(this, deltaTime), _pairCount);
        _cache.Update(settings.LinearSlop);

        PrepareConstraints(context, runner);
        _solver.Solve(Bodies, BodyCount, _constraints, _coloring, context, runner);
        runner.Run(new StoreImpulsesJob(this), _constraintCount);
        RecordContactEvents();

        RunContinuous(runner);
        runner.Run(new EndPoseJob(this), BodyCount);
        BuildSweepGrid(runner);
        RunCasters(runner);
        runner.Run(new FinishStepJob(Bodies), BodyCount);
        _cache.EndStep();
    }

    public void Dispose()
    {
        _pairLists.Dispose();
        _scratch.Dispose();
    }

    private void BuildProxies(float deltaTime, IPhaseRunner runner)
    {
        _proxyCount = 0;
        for (var body = 0; body < BodyCount; body++)
        {
            if (Infos[body].HasActiveCollider)
            {
                _proxyCount += Infos[body].Shape!.PartCount;
            }
        }

        EnsureCapacity(ref _proxies, _proxyCount);
        EnsureCapacity(ref _proxyBounds, _proxyCount);
        var proxy = 0;
        for (var body = 0; body < BodyCount; body++)
        {
            if (!Infos[body].HasActiveCollider)
            {
                continue;
            }

            for (var part = 0; part < Infos[body].Shape!.PartCount; part++)
            {
                _proxies[proxy++] = new(body, part);
            }
        }

        runner.Run(new ProxyBoundsJob(this, deltaTime), _proxyCount);
    }

    private void BuildGrid(IPhaseRunner runner)
    {
        _grid.BeginBuild(_proxyBounds.AsSpan(0, _proxyCount));
        runner.Run(new GridJob(_grid, GridPhase.Classify), _proxyCount);
        _grid.AllocateEntries();
        runner.Run(new GridJob(_grid, GridPhase.Write), _proxyCount);
        _grid.AllocateBuckets();
        runner.Run(new GridJob(_grid, GridPhase.Scatter), _grid.EntryCount);
    }

    private void FindPairs(IPhaseRunner runner)
    {
        foreach (List<ProxyPair> list in _pairLists.Values)
        {
            list.Clear();
        }

        runner.Run(new FindPairsJob(this), _proxyCount);
        _pairCount = 0;
        foreach (List<ProxyPair> list in _pairLists.Values)
        {
            _pairCount += list.Count;
        }

        EnsureCapacity(ref _pairs, _pairCount);
        var offset = 0;
        foreach (List<ProxyPair> list in _pairLists.Values)
        {
            list.CopyTo(_pairs, offset);
            offset += list.Count;
        }
    }

    private void PrepareConstraints(in SolverContext context, IPhaseRunner runner)
    {
        Span<Contact> contacts = _cache.Current;
        EnsureCapacity(ref _contactConstraints, contacts.Length);
        EnsureCapacity(ref _constraintContacts, contacts.Length);
        _constraintCount = 0;
        for (var index = 0; index < contacts.Length; index++)
        {
            _contactConstraints[index] = contacts[index].IsSensor ? -1 : _constraintCount;
            if (!contacts[index].IsSensor)
            {
                _constraintContacts[_constraintCount++] = index;
            }
        }

        EnsureCapacity(ref _constraints, _constraintCount);
        EnsureCapacity(ref _constraintBodies, _constraintCount);
        runner.Run(new PrepareJob(this, context), _constraintCount);
        for (var index = 0; index < _constraintCount; index++)
        {
            _constraintBodies[index] = new(_constraints[index].BodyA, _constraints[index].BodyB);
        }

        for (var body = 0; body < BodyCount; body++)
        {
            _bodyIsStatic[body] = Bodies[body].IsStatic;
        }

        _coloring.Assign(_constraintBodies.AsSpan(0, _constraintCount), _bodyIsStatic.AsSpan(0, BodyCount));
    }

    // A pair touches when it started within the linear slop or the solver had to push it apart this step, so impacts resolved by speculative
    // contacts report their begin and hit in the step of the impact.
    private void RecordContactEvents()
    {
        Span<Contact> contacts = _cache.Current;
        for (var index = 0; index < _constraintCount; index++)
        {
            ref ContactConstraint constraint = ref _constraints[index];
            for (var point = 0; point < constraint.PointCount; point++)
            {
                if (constraint.Points[point].MaxNormalImpulse > 0)
                {
                    contacts[_constraintContacts[index]].Touching = true;
                }
            }
        }

        _cache.FindTransitions(_transitions);
        foreach (var index in _transitions.Begins)
        {
            ref Contact contact = ref contacts[index];
            ref ContactConstraint constraint = ref _constraints[_contactConstraints[index]];
            var approach = 0f;
            for (var point = 0; point < constraint.PointCount; point++)
            {
                approach = MathF.Max(approach, -constraint.Points[point].RelativeVelocity);
            }

            Vector2 location = _startPoses[contact.BodyA].Position + contact.Manifold.Points[0].AnchorA;
            Events.ContactBegins.Add(new(contact.Key.Pair, new(location, contact.Manifold.Normal, approach)));
        }

        foreach (BodyPair pair in _transitions.Ends)
        {
            Events.ContactEnds.Add(new(pair));
        }

        foreach (var index in _transitions.SensorBegins)
        {
            Events.SensorBegins.Add(new(contacts[index].Key.Pair));
        }

        foreach (BodyPair pair in _transitions.SensorEnds)
        {
            Events.SensorEnds.Add(new(pair));
        }

        RecordHits(contacts);
    }

    // Constraints follow the sorted contacts, so each body pair's part contacts are adjacent; one hit is reported per pair.
    private void RecordHits(Span<Contact> contacts)
    {
        for (var index = 0; index < _constraintCount;)
        {
            BodyPair pair = contacts[_constraintContacts[index]].Key.Pair;
            var approach = 0f;
            var impulse = 0f;
            var location = Vector2.Zero;
            var normal = Vector2.Zero;
            for (; index < _constraintCount && contacts[_constraintContacts[index]].Key.Pair == pair; index++)
            {
                ref Contact contact = ref contacts[_constraintContacts[index]];
                ref ContactConstraint constraint = ref _constraints[index];
                for (var point = 0; point < constraint.PointCount; point++)
                {
                    ref ConstraintPoint solved = ref constraint.Points[point];
                    impulse += solved.TotalNormalImpulse;
                    if (solved.MaxNormalImpulse > 0 && -solved.RelativeVelocity > approach)
                    {
                        approach = -solved.RelativeVelocity;
                        location = _startPoses[contact.BodyA].Position + contact.Manifold.Points[point].AnchorA;
                        normal = contact.Manifold.Normal;
                    }
                }
            }

            if (approach > 0 && approach >= settings.HitEventThreshold)
            {
                Events.ContactHits.Add(new(pair, new(location, normal, approach, impulse)));
            }
        }
    }

    // Fast dynamic bodies sweep against static parts; a hit stops the body at the time of impact and keeps its velocity.
    private void RunContinuous(IPhaseRunner runner)
    {
        EnsureCapacity(ref _fastBodies, BodyCount);
        _fastCount = 0;
        for (var body = 0; body < BodyCount; body++)
        {
            if (Infos[body].Kind == BodyKind.Dynamic && Infos[body].IsSolid && Bodies[body].DeltaPosition.Length() > 0.5f * Infos[body].Shape!.MinExtent)
            {
                _fastBodies[_fastCount++] = body;
            }
        }

        runner.Run(new ContinuousJob(this), _fastCount);
    }

    private void SweepAgainstStatics(int bodyIndex)
    {
        ref SolverBody body = ref Bodies[bodyIndex];
        ref BodyInfo info = ref Infos[bodyIndex];
        Shape2D shape = info.Shape!;
        Sweep sweep = new(body.LocalCenter, body.StartCenter, body.CurrentCenter, body.StartAngle, body.CurrentAngle);
        Pose start = sweep.GetPose(0);
        Pose end = sweep.GetPose(1);
        Aabb bounds = Aabb.Union(shape.GetPartBounds(0, start), shape.GetPartBounds(0, end));
        for (var part = 1; part < shape.PartCount; part++)
        {
            bounds = Aabb.Union(bounds, Aabb.Union(shape.GetPartBounds(part, start), shape.GetPartBounds(part, end)));
        }

        List<int> candidates = _scratch.Value!.Candidates;
        candidates.Clear();
        _grid.QueryAabb(bounds, candidates);
        var impact = 1f;
        foreach (var candidate in candidates)
        {
            Proxy other = _proxies[candidate];
            ref BodyInfo otherInfo = ref Infos[other.Body];
            if (otherInfo.Kind != BodyKind.Static || otherInfo.IsSensor || !CollisionFilter.CanInteract(info.Filter, otherInfo.Filter))
            {
                continue;
            }

            ref SolverBody target = ref Bodies[other.Body];
            Sweep still = new(Vector2.Zero, target.StartCenter, target.StartCenter, target.StartAngle, target.StartAngle);
            DistanceProxy targetProxy = otherInfo.Shape!.GetProxy(other.Part);
            for (var part = 0; part < shape.PartCount; part++)
            {
                // A part already touching at the start hits at fraction 0. Its contact resolves it, so clamping there would hold the body in place
                // every step, even while it moves away.
                TimeOfImpactResult result = TimeOfImpact.Compute(shape.GetProxy(part), sweep, targetProxy, still, impact, settings.LinearSlop);
                if (result.State == TimeOfImpactState.Hit && result.Fraction > 0 && result.Fraction < impact)
                {
                    impact = result.Fraction;
                }
            }
        }

        if (impact < 1)
        {
            body.DeltaPosition *= impact;
            body.DeltaAngle *= impact;
            body.DeltaRotation = Rotation.FromAngle(body.DeltaAngle);
        }
    }

    private void Collide(int pairIndex, float deltaTime)
    {
        ProxyPair pair = _pairs[pairIndex];
        Proxy first = _proxies[pair.First];
        Proxy second = _proxies[pair.Second];
        ref BodyInfo firstInfo = ref Infos[first.Body];
        ref BodyInfo secondInfo = ref Infos[second.Body];
        var isSensor = firstInfo.IsSensor || secondInfo.IsSensor;

        // Solid contacts order their bodies by key; sensor contacts put the sensor first.
        var swap = isSensor ? secondInfo.IsSensor : secondInfo.Key.CompareTo(firstInfo.Key) < 0;
        Proxy a = swap ? second : first;
        Proxy b = swap ? first : second;
        ref BodyInfo infoA = ref Infos[a.Body];
        ref BodyInfo infoB = ref Infos[b.Body];
        ref Contact contact = ref _cache.CurrentBuffer[pairIndex];
        contact = new()
        {
            Key = new(infoA.Key, a.Part, infoB.Key, b.Part),
            BodyA = a.Body,
            BodyB = b.Body,
            IsSensor = isSensor,
            AllowWarmStart = !(infoA.Teleported || infoB.Teleported),
            Friction = MathF.Sqrt(infoA.Friction * infoB.Friction),
            Restitution = MathF.Max(infoA.Restitution, infoB.Restitution),
        };

        Pose poseA = _startPoses[a.Body];
        Pose poseB = _startPoses[b.Body];
        if (isSensor)
        {
            contact.SensorOverlap = DistanceQuery.Compute(infoA.Shape!.GetProxy(a.Part), poseA, infoB.Shape!.GetProxy(b.Part), poseB).Distance <= 0;
            return;
        }

        var speculative = Narrowphase.PairSpeculativeDistance(settings.SpeculativeDistance, Bodies[a.Body].LinearVelocity, Bodies[b.Body].LinearVelocity, deltaTime);
        contact.Manifold = Narrowphase.Collide(infoA.Shape!, a.Part, poseA, infoB.Shape!, b.Part, poseB, speculative, settings.LinearSlop);
    }

    // Covers the part at the start pose and at the pose predicted from the start velocities, widened by the speculative margin.
    private Aabb SweptBounds(int proxyIndex, float deltaTime)
    {
        Proxy proxy = _proxies[proxyIndex];
        ref SolverBody body = ref Bodies[proxy.Body];
        Shape2D shape = Infos[proxy.Body].Shape!;
        Aabb bounds = shape.GetPartBounds(proxy.Part, _startPoses[proxy.Body]);
        if (!body.IsStatic)
        {
            Vector2 endCenter = body.StartCenter + deltaTime * body.LinearVelocity;
            Rotation endRotation = Rotation.FromAngle(body.StartAngle + deltaTime * body.AngularVelocity);
            bounds = Aabb.Union(bounds, shape.GetPartBounds(proxy.Part, new(endCenter - endRotation.Rotate(body.LocalCenter), endRotation)));
        }

        return bounds.Inflate(settings.SpeculativeDistance);
    }

    private static void EnsureCapacity<T>(ref T[] array, int length)
    {
        if (array.Length < length)
        {
            array = new T[Math.Max(length, 2 * array.Length)];
        }
    }

    private enum GridPhase
    {
        Classify,
        Write,
        Scatter,
    }

    private readonly struct StartPoseJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                ref SolverBody body = ref simulation.Bodies[index];
                Rotation rotation = Rotation.FromAngle(body.StartAngle);
                simulation._startPoses[index] = new(body.StartCenter - rotation.Rotate(body.LocalCenter), rotation);
            }
        }
    }

    private readonly struct ProxyBoundsJob(PhysicsSimulation simulation, float deltaTime) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                simulation._proxyBounds[index] = simulation.SweptBounds(index, deltaTime);
            }
        }
    }

    private readonly struct GridJob(HierarchicalGrid grid, GridPhase phase) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            switch (phase)
            {
                case GridPhase.Classify:
                    grid.ClassifyRange(start, end);
                    break;
                case GridPhase.Write:
                    grid.WriteEntriesRange(start, end);
                    break;
                default:
                    grid.ScatterRange(start, end);
                    break;
            }
        }
    }

    private readonly struct FindPairsJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            List<ProxyPair> pairs = simulation._pairLists.Value!;
            PairRule rule = new(simulation._proxies, simulation.Infos);
            for (var proxy = start; proxy < end; proxy++)
            {
                simulation._grid.FindPairs(proxy, ref rule, pairs);
            }
        }
    }

    // Same body, static-static, sensor-sensor and filtered pairs never form contacts.
    private readonly struct PairRule(Proxy[] proxies, BodyInfo[] infos) : IProxyPairRule
    {
        public bool Accepts(int first, int second)
        {
            var bodyA = proxies[first].Body;
            var bodyB = proxies[second].Body;
            if (bodyA == bodyB)
            {
                return false;
            }

            ref BodyInfo a = ref infos[bodyA];
            ref BodyInfo b = ref infos[bodyB];
            return !(a.Kind == BodyKind.Static && b.Kind == BodyKind.Static) && !(a.IsSensor && b.IsSensor) && CollisionFilter.CanInteract(a.Filter, b.Filter);
        }
    }

    private readonly struct NarrowphaseJob(PhysicsSimulation simulation, float deltaTime) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                simulation.Collide(index, deltaTime);
            }
        }
    }

    private readonly struct PrepareJob(PhysicsSimulation simulation, SolverContext context) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            Contact[] contacts = simulation._cache.CurrentBuffer;
            for (var index = start; index < end; index++)
            {
                SoftStepSolver.Prepare(contacts[simulation._constraintContacts[index]], simulation.Bodies, context, out simulation._constraints[index]);
            }
        }
    }

    private readonly struct StoreImpulsesJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            Contact[] contacts = simulation._cache.CurrentBuffer;
            for (var index = start; index < end; index++)
            {
                SoftStepSolver.StoreImpulses(simulation._constraints[index], ref contacts[simulation._constraintContacts[index]].Manifold);
            }
        }
    }

    private readonly struct ContinuousJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                simulation.SweepAgainstStatics(simulation._fastBodies[index]);
            }
        }
    }

    private readonly struct FinishStepJob(SolverBody[] bodies) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                MotionIntegrator.FinishStep(ref bodies[index]);
            }
        }
    }
}
