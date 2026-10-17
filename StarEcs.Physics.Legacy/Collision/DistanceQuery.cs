using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>Witness points in world space; the normal points from A to B and is zero when the shapes overlap.</summary>
internal readonly record struct DistanceResult(Vector2 PointA, Vector2 PointB, Vector2 Normal, float Distance);

/// <summary>Proxy point indices of the final GJK simplex, used to build time-of-impact separating axes.</summary>
internal struct SimplexCache
{
    internal int Count;
    internal int IndexA0;
    internal int IndexA1;
    internal int IndexB0;
    internal int IndexB1;
}

/// <summary>Gilbert–Johnson–Keerthi distance between two convex proxies, following Box2D. It works in A's local frame.</summary>
internal static class DistanceQuery
{
    private const int MaxIterations = 20;

    internal static DistanceResult Compute(in DistanceProxy proxyA, Pose poseA, in DistanceProxy proxyB, Pose poseB) =>
        Compute(proxyA, poseA, proxyB, poseB, useRadii: true, out _);

    internal static DistanceResult Compute(in DistanceProxy proxyA, Pose poseA, in DistanceProxy proxyB, Pose poseB, bool useRadii, out SimplexCache cache)
    {
        Pose relative = poseA.InverseMultiply(poseB);
        ProxyPoints pointsB = default;
        for (var index = 0; index < proxyB.Count; index++)
        {
            pointsB[index] = relative.TransformPoint(proxyB.Points[index]);
        }

        Simplex simplex = new() { Count = 1 };
        simplex.V1 = SimplexVertex.Create(proxyA.Points[0], 0, pointsB[0], 0);
        Span<int> savedA = stackalloc int[3];
        Span<int> savedB = stackalloc int[3];
        for (var iteration = 0; iteration < MaxIterations; iteration++)
        {
            var savedCount = simplex.Count;
            for (var index = 0; index < savedCount; index++)
            {
                savedA[index] = simplex[index].IndexA;
                savedB[index] = simplex[index].IndexB;
            }

            if (simplex.Count == 2)
            {
                simplex.Solve2();
            }
            else if (simplex.Count == 3)
            {
                simplex.Solve3();
            }

            if (simplex.Count == 3)
            {
                break;
            }

            Vector2 direction = simplex.SearchDirection();
            if (direction.LengthSquared() < float.Epsilon * float.Epsilon)
            {
                break;
            }

            // Support of the Minkowski difference B - A along the search direction.
            var indexA = proxyA.FindSupport(-direction);
            var indexB = FindSupport(pointsB, proxyB.Count, direction);
            var duplicate = false;
            for (var index = 0; index < savedCount; index++)
            {
                duplicate |= savedA[index] == indexA && savedB[index] == indexB;
            }

            if (duplicate)
            {
                break;
            }

            simplex[simplex.Count++] = SimplexVertex.Create(proxyA.Points[indexA], indexA, pointsB[indexB], indexB);
        }

        cache = new() { Count = simplex.Count, IndexA0 = simplex.V1.IndexA, IndexB0 = simplex.V1.IndexB, IndexA1 = simplex.V2.IndexA, IndexB1 = simplex.V2.IndexB };
        var (localA, localB) = simplex.WitnessPoints();
        var distance = Vector2.Distance(localA, localB);
        Vector2 normal = distance > float.Epsilon ? (localB - localA) / distance : Vector2.Zero;
        if (useRadii)
        {
            var radii = proxyA.Radius + proxyB.Radius;
            if (distance > radii && distance > float.Epsilon)
            {
                distance -= radii;
                localA += proxyA.Radius * normal;
                localB -= proxyB.Radius * normal;
            }
            else
            {
                localA = localB = (localA + localB) / 2;
                distance = 0;
            }
        }

        return new(poseA.TransformPoint(localA), poseA.TransformPoint(localB), poseA.Rotation.Rotate(normal), distance);
    }

    private static int FindSupport(in ProxyPoints points, int count, Vector2 direction)
    {
        var best = 0;
        var bestValue = Vector2.Dot(points[0], direction);
        for (var index = 1; index < count; index++)
        {
            var value = Vector2.Dot(points[index], direction);
            if (value > bestValue)
            {
                bestValue = value;
                best = index;
            }
        }

        return best;
    }

    private struct SimplexVertex
    {
        internal Vector2 PointA;
        internal Vector2 PointB;
        internal Vector2 Difference;
        internal float Weight;
        internal int IndexA;
        internal int IndexB;

        internal static SimplexVertex Create(Vector2 pointA, int indexA, Vector2 pointB, int indexB) =>
            new() { PointA = pointA, IndexA = indexA, PointB = pointB, IndexB = indexB, Difference = pointB - pointA, Weight = 1 };
    }

    private struct Simplex
    {
        internal SimplexVertex V1;
        internal SimplexVertex V2;
        internal SimplexVertex V3;
        internal int Count;

        internal SimplexVertex this[int index]
        {
            readonly get => index switch { 0 => V1, 1 => V2, _ => V3 };
            set
            {
                switch (index)
                {
                    case 0: V1 = value; break;
                    case 1: V2 = value; break;
                    default: V3 = value; break;
                }
            }
        }

        internal readonly Vector2 SearchDirection()
        {
            if (Count == 1)
            {
                return -V1.Difference;
            }

            Vector2 edge = V2.Difference - V1.Difference;
            return PolygonMath.Cross(edge, -V1.Difference) > 0 ? new(-edge.Y, edge.X) : new(edge.Y, -edge.X);
        }

        internal readonly (Vector2 A, Vector2 B) WitnessPoints() => Count switch
        {
            1 => (V1.PointA, V1.PointB),
            2 => (V1.Weight * V1.PointA + V2.Weight * V2.PointA, V1.Weight * V1.PointB + V2.Weight * V2.PointB),
            _ => (V1.Weight * V1.PointA + V2.Weight * V2.PointA + V3.Weight * V3.PointA, V1.Weight * V1.PointA + V2.Weight * V2.PointA + V3.Weight * V3.PointA),
        };

        // Reduces a segment simplex to the feature closest to the origin, with barycentric weights.
        internal void Solve2()
        {
            Vector2 w1 = V1.Difference;
            Vector2 w2 = V2.Difference;
            Vector2 e12 = w2 - w1;
            var d12Second = -Vector2.Dot(w1, e12);
            if (d12Second <= 0)
            {
                V1.Weight = 1;
                Count = 1;
                return;
            }

            var d12First = Vector2.Dot(w2, e12);
            if (d12First <= 0)
            {
                V2.Weight = 1;
                V1 = V2;
                Count = 1;
                return;
            }

            var inverse = 1 / (d12First + d12Second);
            V1.Weight = d12First * inverse;
            V2.Weight = d12Second * inverse;
            Count = 2;
        }

        // Reduces a triangle simplex to the vertex, edge or interior region that contains the origin's closest point.
        internal void Solve3()
        {
            Vector2 w1 = V1.Difference;
            Vector2 w2 = V2.Difference;
            Vector2 w3 = V3.Difference;

            Vector2 e12 = w2 - w1;
            var d12First = Vector2.Dot(w2, e12);
            var d12Second = -Vector2.Dot(w1, e12);
            Vector2 e13 = w3 - w1;
            var d13First = Vector2.Dot(w3, e13);
            var d13Second = -Vector2.Dot(w1, e13);
            Vector2 e23 = w3 - w2;
            var d23First = Vector2.Dot(w3, e23);
            var d23Second = -Vector2.Dot(w2, e23);

            var n123 = PolygonMath.Cross(e12, e13);
            var d123First = n123 * PolygonMath.Cross(w2, w3);
            var d123Second = n123 * PolygonMath.Cross(w3, w1);
            var d123Third = n123 * PolygonMath.Cross(w1, w2);

            if (d12Second <= 0 && d13Second <= 0)
            {
                V1.Weight = 1;
                Count = 1;
                return;
            }

            if (d12First > 0 && d12Second > 0 && d123Third <= 0)
            {
                var inverse = 1 / (d12First + d12Second);
                V1.Weight = d12First * inverse;
                V2.Weight = d12Second * inverse;
                Count = 2;
                return;
            }

            if (d13First > 0 && d13Second > 0 && d123Second <= 0)
            {
                var inverse = 1 / (d13First + d13Second);
                V1.Weight = d13First * inverse;
                V3.Weight = d13Second * inverse;
                V2 = V3;
                Count = 2;
                return;
            }

            if (d12First <= 0 && d23Second <= 0)
            {
                V2.Weight = 1;
                V1 = V2;
                Count = 1;
                return;
            }

            if (d13First <= 0 && d23First <= 0)
            {
                V3.Weight = 1;
                V1 = V3;
                Count = 1;
                return;
            }

            if (d23First > 0 && d23Second > 0 && d123First <= 0)
            {
                var inverse = 1 / (d23First + d23Second);
                V2.Weight = d23First * inverse;
                V3.Weight = d23Second * inverse;
                V1 = V3;
                Count = 2;
                return;
            }

            var interior = 1 / (d123First + d123Second + d123Third);
            V1.Weight = d123First * interior;
            V2.Weight = d123Second * interior;
            V3.Weight = d123Third * interior;
            Count = 3;
        }
    }
}
