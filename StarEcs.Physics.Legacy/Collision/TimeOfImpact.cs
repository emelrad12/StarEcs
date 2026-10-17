using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// Motion of a shape over one step: its center of mass moves linearly and its angle changes linearly, so large rotations are swept exactly.
/// </summary>
internal readonly struct Sweep(Vector2 localCenter, Vector2 center1, Vector2 center2, float angle1, float angle2)
{
    internal Vector2 LocalCenter { get; } = localCenter;

    internal Vector2 Center1 { get; } = center1;

    internal Vector2 Center2 { get; } = center2;

    internal float Angle1 { get; } = angle1;

    internal float Angle2 { get; } = angle2;

    internal Pose GetPose(float fraction)
    {
        Vector2 center = Vector2.Lerp(Center1, Center2, fraction);
        Rotation rotation = Rotation.FromAngle(Angle1 + fraction * (Angle2 - Angle1));
        return new(center - rotation.Rotate(LocalCenter), rotation);
    }
}

internal enum TimeOfImpactState
{
    Failed,
    Overlapped,
    Hit,
    Separated,
}

internal readonly record struct TimeOfImpactResult(TimeOfImpactState State, float Fraction);

/// <summary>
/// Conservative advancement with separating-axis root finding, following Box2D's time of impact. A hit is reported when the shapes come within
/// the linear slop of touching; shapes that already overlap at the start report <see cref="TimeOfImpactState.Overlapped"/>.
/// </summary>
internal static class TimeOfImpact
{
    private const int MaxIterations = 20;
    private const int MaxRootIterations = 50;

    internal static TimeOfImpactResult Compute(in DistanceProxy proxyA, in Sweep sweepA, in DistanceProxy proxyB, in Sweep sweepB, float maxFraction, float linearSlop)
    {
        var target = MathF.Max(linearSlop, proxyA.Radius + proxyB.Radius - linearSlop);
        var tolerance = 0.25f * linearSlop;
        var t1 = 0f;
        for (var iteration = 0; iteration < MaxIterations; iteration++)
        {
            DistanceResult distance = DistanceQuery.Compute(proxyA, sweepA.GetPose(t1), proxyB, sweepB.GetPose(t1), useRadii: false, out SimplexCache cache);
            if (distance.Distance <= 0)
            {
                return new(TimeOfImpactState.Overlapped, 0);
            }

            if (distance.Distance < target + tolerance)
            {
                return new(TimeOfImpactState.Hit, t1);
            }

            SeparationFunction function = new(cache, proxyA, sweepA, proxyB, sweepB, t1);

            // Resolve the deepest points on this axis one at a time, at most once per vertex.
            var t2 = maxFraction;
            for (var pushBack = 0; pushBack < ConvexPolygon.MaxVertices; pushBack++)
            {
                var s2 = function.FindMinSeparation(proxyA, proxyB, t2, out var indexA, out var indexB);
                if (s2 > target + tolerance)
                {
                    return new(TimeOfImpactState.Separated, maxFraction);
                }

                if (s2 > target - tolerance)
                {
                    t1 = t2;
                    break;
                }

                var s1 = function.Evaluate(proxyA, proxyB, indexA, indexB, t1);
                if (s1 < target - tolerance)
                {
                    return new(TimeOfImpactState.Failed, t1);
                }

                if (s1 <= target + tolerance)
                {
                    return new(TimeOfImpactState.Hit, t1);
                }

                // Alternate secant and bisection steps to find where this axis reaches the target separation.
                var a1 = t1;
                var a2 = t2;
                for (var rootIteration = 0; rootIteration < MaxRootIterations; rootIteration++)
                {
                    var t = (rootIteration & 1) != 0 ? a1 + (target - s1) * (a2 - a1) / (s2 - s1) : 0.5f * (a1 + a2);
                    var s = function.Evaluate(proxyA, proxyB, indexA, indexB, t);
                    if (MathF.Abs(s - target) < tolerance)
                    {
                        t2 = t;
                        break;
                    }

                    if (s > target)
                    {
                        a1 = t;
                        s1 = s;
                    }
                    else
                    {
                        a2 = t;
                        s2 = s;
                    }
                }
            }
        }

        return new(TimeOfImpactState.Failed, t1);
    }

    private enum AxisKind
    {
        Points,
        FaceA,
        FaceB,
    }

    private readonly struct SeparationFunction
    {
        private readonly AxisKind _kind;
        private readonly Vector2 _axis;
        private readonly Vector2 _localPoint;
        private readonly Sweep _sweepA;
        private readonly Sweep _sweepB;

        internal SeparationFunction(in SimplexCache cache, in DistanceProxy proxyA, in Sweep sweepA, in DistanceProxy proxyB, in Sweep sweepB, float fraction)
        {
            _sweepA = sweepA;
            _sweepB = sweepB;
            Pose poseA = sweepA.GetPose(fraction);
            Pose poseB = sweepB.GetPose(fraction);
            if (cache.Count == 1)
            {
                _kind = AxisKind.Points;
                _axis = Vector2.Normalize(poseB.TransformPoint(proxyB.Points[cache.IndexB0]) - poseA.TransformPoint(proxyA.Points[cache.IndexA0]));
                return;
            }

            if (cache.IndexA0 == cache.IndexA1)
            {
                // Two points on B and one on A: separate along B's face.
                _kind = AxisKind.FaceB;
                Vector2 b1 = proxyB.Points[cache.IndexB0];
                Vector2 b2 = proxyB.Points[cache.IndexB1];
                _axis = FaceNormal(b1, b2);
                _localPoint = (b1 + b2) / 2;
                var side = Vector2.Dot(poseA.TransformPoint(proxyA.Points[cache.IndexA0]) - poseB.TransformPoint(_localPoint), poseB.Rotation.Rotate(_axis));
                _axis = side < 0 ? -_axis : _axis;
                return;
            }

            // Two points on A: separate along A's face.
            _kind = AxisKind.FaceA;
            Vector2 a1 = proxyA.Points[cache.IndexA0];
            Vector2 a2 = proxyA.Points[cache.IndexA1];
            _axis = FaceNormal(a1, a2);
            _localPoint = (a1 + a2) / 2;
            var sideA = Vector2.Dot(poseB.TransformPoint(proxyB.Points[cache.IndexB0]) - poseA.TransformPoint(_localPoint), poseA.Rotation.Rotate(_axis));
            _axis = sideA < 0 ? -_axis : _axis;
        }

        internal float FindMinSeparation(in DistanceProxy proxyA, in DistanceProxy proxyB, float fraction, out int indexA, out int indexB)
        {
            Pose poseA = _sweepA.GetPose(fraction);
            Pose poseB = _sweepB.GetPose(fraction);
            switch (_kind)
            {
                case AxisKind.Points:
                    indexA = proxyA.FindSupport(poseA.Rotation.InverseRotate(_axis));
                    indexB = proxyB.FindSupport(poseB.Rotation.InverseRotate(-_axis));
                    return Vector2.Dot(poseB.TransformPoint(proxyB.Points[indexB]) - poseA.TransformPoint(proxyA.Points[indexA]), _axis);
                case AxisKind.FaceA:
                {
                    Vector2 normal = poseA.Rotation.Rotate(_axis);
                    indexA = -1;
                    indexB = proxyB.FindSupport(poseB.Rotation.InverseRotate(-normal));
                    return Vector2.Dot(poseB.TransformPoint(proxyB.Points[indexB]) - poseA.TransformPoint(_localPoint), normal);
                }
                default:
                {
                    Vector2 normal = poseB.Rotation.Rotate(_axis);
                    indexB = -1;
                    indexA = proxyA.FindSupport(poseA.Rotation.InverseRotate(-normal));
                    return Vector2.Dot(poseA.TransformPoint(proxyA.Points[indexA]) - poseB.TransformPoint(_localPoint), normal);
                }
            }
        }

        internal float Evaluate(in DistanceProxy proxyA, in DistanceProxy proxyB, int indexA, int indexB, float fraction)
        {
            Pose poseA = _sweepA.GetPose(fraction);
            Pose poseB = _sweepB.GetPose(fraction);
            return _kind switch
            {
                AxisKind.Points => Vector2.Dot(poseB.TransformPoint(proxyB.Points[indexB]) - poseA.TransformPoint(proxyA.Points[indexA]), _axis),
                AxisKind.FaceA => Vector2.Dot(poseB.TransformPoint(proxyB.Points[indexB]) - poseA.TransformPoint(_localPoint), poseA.Rotation.Rotate(_axis)),
                _ => Vector2.Dot(poseA.TransformPoint(proxyA.Points[indexA]) - poseB.TransformPoint(_localPoint), poseB.Rotation.Rotate(_axis)),
            };
        }

        private static Vector2 FaceNormal(Vector2 start, Vector2 end)
        {
            Vector2 edge = end - start;
            return Vector2.Normalize(new(edge.Y, -edge.X));
        }
    }
}
