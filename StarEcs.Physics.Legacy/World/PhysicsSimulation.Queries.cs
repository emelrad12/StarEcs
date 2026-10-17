using System.Numerics;
using StarEcs.Scheduling;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// Casts and spatial queries. Both use a second grid built after the solve from each collider part's actual motion this step, so targets pushed
/// off their predicted path are still found. Queries read the end-of-step poses and stay valid until the next step starts.
/// </summary>
internal sealed partial class PhysicsSimulation
{
    // Beyond this rotation in one step, a part's bounds are widened to the circle it can reach around its center of mass.
    private const float SmallRotation = 0.05f;

    internal void OverlapCircle(Vector2 center, float radius, CollisionFilter filter, List<PhysicsEntity> results)
    {
        QueryScratch scratch = _scratch.Value!;
        scratch.Candidates.Clear();
        _sweepGrid.QueryAabb(new(center - new Vector2(radius), center + new Vector2(radius)), scratch.Candidates);
        DistanceProxy circle = DistanceProxy.FromCircle(Vector2.Zero, radius);
        Pose at = new(center, Rotation.Identity);
        CollectOverlaps(scratch, circle, at, filter, results);
    }

    internal void OverlapAabb(Aabb bounds, CollisionFilter filter, List<PhysicsEntity> results)
    {
        QueryScratch scratch = _scratch.Value!;
        scratch.Candidates.Clear();
        _sweepGrid.QueryAabb(bounds, scratch.Candidates);
        CollectOverlaps(scratch, DistanceProxy.FromBox(bounds), new(Vector2.Zero, Rotation.Identity), filter, results);
    }

    internal bool RayCast(Vector2 origin, Vector2 translation, CollisionFilter filter, out RayHit hit)
    {
        QueryScratch scratch = _scratch.Value!;
        scratch.Candidates.Clear();
        _sweepGrid.QuerySegment(origin, origin + translation, scratch.Candidates);
        if (!CastRay(scratch, origin, translation, filter, out var proxy, out RayCastResult result))
        {
            hit = default;
            return false;
        }

        BodyKey key = Infos[_proxies[proxy].Body].Key;
        hit = new(new(key.Registration, key.Slot, key.Generation), result.Point, result.Normal, result.Fraction);
        return true;
    }

    private void CollectOverlaps(QueryScratch scratch, in DistanceProxy query, Pose queryPose, CollisionFilter filter, List<PhysicsEntity> results)
    {
        scratch.Bodies.Clear();
        foreach (var candidate in scratch.Candidates)
        {
            Proxy proxy = _proxies[candidate];
            ref BodyInfo info = ref Infos[proxy.Body];
            if (!info.IsSensor && CollisionFilter.CanInteract(filter, info.Filter) &&
                DistanceQuery.Compute(query, queryPose, info.Shape!.GetProxy(proxy.Part), _endPoses[proxy.Body]).Distance <= 0)
            {
                scratch.Bodies.Add(proxy.Body);
            }
        }

        // A concave body can overlap through several parts but is reported once.
        scratch.Bodies.Sort();
        for (var index = 0; index < scratch.Bodies.Count; index++)
        {
            if (index == 0 || scratch.Bodies[index] != scratch.Bodies[index - 1])
            {
                BodyKey key = Infos[scratch.Bodies[index]].Key;
                results.Add(new(key.Registration, key.Slot, key.Generation));
            }
        }
    }

    // Nearest ray hit against end-of-step poses, ignoring every body whose shape contains the ray origin.
    private bool CastRay(QueryScratch scratch, Vector2 origin, Vector2 translation, CollisionFilter filter, out int bestProxy, out RayCastResult best)
    {
        scratch.Excluded.Clear();
        scratch.Hits.Clear();
        best = default;
        DistanceProxy point = DistanceProxy.FromPoint(Vector2.Zero);
        Pose at = new(origin, Rotation.Identity);
        foreach (var candidate in scratch.Candidates)
        {
            Proxy proxy = _proxies[candidate];
            ref BodyInfo info = ref Infos[proxy.Body];
            if (info.IsSensor || !CollisionFilter.CanInteract(filter, info.Filter))
            {
                continue;
            }

            Pose pose = _endPoses[proxy.Body];
            if (DistanceQuery.Compute(point, at, info.Shape!.GetProxy(proxy.Part), pose).Distance <= 0)
            {
                scratch.Excluded.Add(proxy.Body);
            }
            else if (info.Shape.RayCastPart(proxy.Part, pose, origin, translation, out RayCastResult result))
            {
                scratch.Hits.Add((result.Fraction, candidate));
            }
        }

        (bestProxy, _) = PickNearestHit(scratch);
        if (bestProxy < 0)
        {
            return false;
        }

        Proxy hit = _proxies[bestProxy];
        Infos[hit.Body].Shape!.RayCastPart(hit.Part, _endPoses[hit.Body], origin, translation, out best);
        return true;
    }

    // The earliest recorded hit on a body that did not contain the cast's start; clears the recorded hits.
    private (int Proxy, float Fraction) PickNearestHit(QueryScratch scratch)
    {
        var bestProxy = -1;
        var bestFraction = float.MaxValue;
        foreach (var (fraction, candidate) in scratch.Hits)
        {
            if (fraction < bestFraction && !scratch.Excluded.Contains(_proxies[candidate].Body))
            {
                bestFraction = fraction;
                bestProxy = candidate;
            }
        }

        scratch.Hits.Clear();
        return (bestProxy, bestFraction);
    }

    private void BuildSweepGrid(IPhaseRunner runner)
    {
        EnsureCapacity(ref _sweepBounds, _proxyCount);
        runner.Run(new SweepBoundsJob(this), _proxyCount);
        _sweepGrid.BeginBuild(_sweepBounds.AsSpan(0, _proxyCount));
        runner.Run(new GridJob(_sweepGrid, GridPhase.Classify), _proxyCount);
        _sweepGrid.AllocateEntries();
        runner.Run(new GridJob(_sweepGrid, GridPhase.Write), _proxyCount);
        _sweepGrid.AllocateBuckets();
        runner.Run(new GridJob(_sweepGrid, GridPhase.Scatter), _sweepGrid.EntryCount);
    }

    private Aabb ActualSweepBounds(int proxyIndex)
    {
        Proxy proxy = _proxies[proxyIndex];
        ref SolverBody body = ref Bodies[proxy.Body];
        Shape2D shape = Infos[proxy.Body].Shape!;
        Aabb bounds;
        if (MathF.Abs(body.DeltaAngle) <= SmallRotation)
        {
            bounds = Aabb.Union(shape.GetPartBounds(proxy.Part, _startPoses[proxy.Body]), shape.GetPartBounds(proxy.Part, EndPose(body)));
        }
        else
        {
            Vector2 reach = new(shape.GetPartReach(proxy.Part, body.LocalCenter));
            bounds = Aabb.Union(new(body.StartCenter - reach, body.StartCenter + reach), new(body.CurrentCenter - reach, body.CurrentCenter + reach));
        }

        return bounds.Inflate(settings.LinearSlop);
    }

    private static Pose EndPose(in SolverBody body)
    {
        Rotation rotation = Rotation.FromAngle(body.CurrentAngle);
        return new(body.CurrentCenter - rotation.Rotate(body.LocalCenter), rotation);
    }

    private void RunCasters(IPhaseRunner runner)
    {
        EnsureCapacity(ref _casters, BodyCount);
        _casterCount = 0;
        for (var body = 0; body < BodyCount; body++)
        {
            ref BodyInfo info = ref Infos[body];
            if (info.Kind == BodyKind.Caster && !info.CastDisabled && (info.CastMode == CasterMode.Projectile || info.CastLength > 0))
            {
                _casters[_casterCount++] = body;
            }
        }

        EnsureCapacity(ref _castResults, _casterCount);
        runner.Run(new CastJob(this), _casterCount);
        for (var index = 0; index < _casterCount; index++)
        {
            if (_castResults[index].HasHit)
            {
                Events.CastHits.Add(_castResults[index].Record);
            }
        }
    }

    private void Cast(int casterIndex)
    {
        var body = _casters[casterIndex];
        ref BodyInfo info = ref Infos[body];
        ref SolverBody caster = ref Bodies[body];
        QueryScratch scratch = _scratch.Value!;
        _castResults[casterIndex] = default;
        if (info.CastMode == CasterMode.Beam)
        {
            Vector2 direction = Rotation.FromAngle(caster.CurrentAngle).Rotate(Vector2.UnitX);
            Vector2 translation = info.CastLength * direction;
            scratch.Candidates.Clear();
            _sweepGrid.QuerySegment(caster.CurrentCenter, caster.CurrentCenter + translation, scratch.Candidates);
            if (CastRay(scratch, caster.CurrentCenter, translation, info.Filter, out var proxy, out RayCastResult beamHit))
            {
                Record(casterIndex, info.Key, proxy, new(beamHit.Point, beamHit.Normal, beamHit.Fraction, beamHit.Fraction * info.CastLength));
            }

            return;
        }

        SweepProjectile(scratch, casterIndex, info, caster);
    }

    // The projectile's point sweeps its own motion against each candidate part's motion over the step; time of impact handles moving and
    // rotating targets, and a target containing the start point is skipped entirely.
    private void SweepProjectile(QueryScratch scratch, int casterIndex, in BodyInfo info, in SolverBody caster)
    {
        Vector2 start = caster.StartCenter;
        Vector2 end = caster.CurrentCenter;
        scratch.Candidates.Clear();
        scratch.Excluded.Clear();
        scratch.Hits.Clear();
        _sweepGrid.QuerySegment(start, end, scratch.Candidates);
        DistanceProxy point = DistanceProxy.FromPoint(Vector2.Zero);
        Sweep path = new(Vector2.Zero, start, end, 0, 0);
        foreach (var candidate in scratch.Candidates)
        {
            Proxy proxy = _proxies[candidate];
            ref BodyInfo target = ref Infos[proxy.Body];
            if (target.IsSensor || !CollisionFilter.CanInteract(info.Filter, target.Filter))
            {
                continue;
            }

            ref SolverBody targetBody = ref Bodies[proxy.Body];
            Sweep targetSweep = new(targetBody.LocalCenter, targetBody.StartCenter, targetBody.CurrentCenter, targetBody.StartAngle, targetBody.CurrentAngle);
            TimeOfImpactResult result = TimeOfImpact.Compute(point, path, target.Shape!.GetProxy(proxy.Part), targetSweep, 1, settings.LinearSlop);
            if (result.State == TimeOfImpactState.Overlapped)
            {
                scratch.Excluded.Add(proxy.Body);
            }
            else if (result.State == TimeOfImpactState.Hit)
            {
                scratch.Hits.Add((result.Fraction, candidate));
            }
        }

        var (bestProxy, bestFraction) = PickNearestHit(scratch);
        if (bestProxy < 0)
        {
            return;
        }

        // Locate the hit on the target's surface at the time of impact. Rounded targets are hit slightly inside their radius, so the surface
        // point comes from the core shapes: the core point pushed out by the radius toward the projectile.
        Proxy hitProxy = _proxies[bestProxy];
        ref SolverBody hitBody = ref Bodies[hitProxy.Body];
        Sweep hitSweep = new(hitBody.LocalCenter, hitBody.StartCenter, hitBody.CurrentCenter, hitBody.StartAngle, hitBody.CurrentAngle);
        DistanceProxy targetProxy = Infos[hitProxy.Body].Shape!.GetProxy(hitProxy.Part);
        Vector2 location = Vector2.Lerp(start, end, bestFraction);
        DistanceResult core = DistanceQuery.Compute(point, new(location, Rotation.Identity), targetProxy, hitSweep.GetPose(bestFraction), useRadii: false, out _);
        Vector2 normal = core.Distance > 0 ? -core.Normal : end != start ? -Vector2.Normalize(end - start) : Vector2.Zero;
        Vector2 surface = core.Distance > 0 ? core.PointB + targetProxy.Radius * normal : location;
        Record(casterIndex, info.Key, bestProxy, new(surface, normal, bestFraction, bestFraction * Vector2.Distance(start, end)));
    }

    private void Record(int casterIndex, BodyKey caster, int targetProxy, CastHitEvent hit) =>
        _castResults[casterIndex] = new(true, new(new(caster, Infos[_proxies[targetProxy].Body].Key), hit));

    private readonly record struct CastResult(bool HasHit, CastHitRecord Record);

    private sealed class QueryScratch
    {
        internal List<int> Candidates { get; } = [];

        internal List<int> Excluded { get; } = [];

        internal List<int> Bodies { get; } = [];

        internal List<(float Fraction, int Proxy)> Hits { get; } = [];
    }

    private readonly struct SweepBoundsJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                simulation._sweepBounds[index] = simulation.ActualSweepBounds(index);
            }
        }
    }

    private readonly struct CastJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                simulation.Cast(index);
            }
        }
    }

    private readonly struct EndPoseJob(PhysicsSimulation simulation) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++)
            {
                simulation._endPoses[index] = EndPose(simulation.Bodies[index]);
            }
        }
    }
}
