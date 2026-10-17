using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// Contact manifolds for circle and convex-polygon pairs, following Box2D v3's approach. Everything is computed in shape A's local frame and
/// rotated back to world orientation at the end. Points whose separation exceeds the speculative distance are dropped.
/// </summary>
internal static class ManifoldBuilder
{
    internal static Manifold CollideCircles(Vector2 localCenterA, float radiusA, Pose poseA, Vector2 localCenterB, float radiusB, Pose poseB, float speculativeDistance)
    {
        Vector2 centerB = poseA.InverseMultiply(poseB).TransformPoint(localCenterB);
        var distance = Vector2.Distance(localCenterA, centerB);
        Vector2 normal = distance > float.Epsilon ? (centerB - localCenterA) / distance : Vector2.UnitX;
        var separation = distance - radiusA - radiusB;
        if (separation > speculativeDistance)
        {
            return default;
        }

        Vector2 surfaceA = localCenterA + radiusA * normal;
        Vector2 surfaceB = centerB - radiusB * normal;
        return SinglePoint(poseA, normal, (surfaceA + surfaceB) / 2, separation, 0);
    }

    internal static Manifold CollidePolygonAndCircle(ConvexPolygon polygonA, Pose poseA, Vector2 localCenterB, float radiusB, Pose poseB, float speculativeDistance)
    {
        Vector2 center = poseA.InverseMultiply(poseB).TransformPoint(localCenterB);
        ReadOnlySpan<Vector2> vertices = polygonA.Vertices;
        ReadOnlySpan<Vector2> normals = polygonA.Normals;

        var face = 0;
        var faceSeparation = float.MinValue;
        for (var index = 0; index < vertices.Length; index++)
        {
            var separation = Vector2.Dot(normals[index], center - vertices[index]);
            if (separation > faceSeparation)
            {
                faceSeparation = separation;
                face = index;
            }
        }

        if (faceSeparation - radiusB > speculativeDistance)
        {
            return default;
        }

        Vector2 faceStart = vertices[face];
        Vector2 faceEnd = vertices[(face + 1) % vertices.Length];
        if (faceSeparation > float.Epsilon && Vector2.Dot(center - faceStart, faceEnd - faceStart) < 0)
        {
            return CircleAgainstVertex(poseA, faceStart, center, radiusB, speculativeDistance);
        }

        if (faceSeparation > float.Epsilon && Vector2.Dot(center - faceEnd, faceStart - faceEnd) < 0)
        {
            return CircleAgainstVertex(poseA, faceEnd, center, radiusB, speculativeDistance);
        }

        Vector2 normal = normals[face];
        Vector2 onFace = center - Vector2.Dot(center - faceStart, normal) * normal;
        Vector2 onCircle = center - radiusB * normal;
        return SinglePoint(poseA, normal, (onFace + onCircle) / 2, Vector2.Dot(onCircle - onFace, normal), 0);
    }

    internal static Manifold CollidePolygons(ConvexPolygon polygonA, Pose poseA, ConvexPolygon polygonB, Pose poseB, float speculativeDistance, float linearSlop)
    {
        Pose relative = poseA.InverseMultiply(poseB);
        var countB = polygonB.Vertices.Length;
        Span<Vector2> verticesB = stackalloc Vector2[countB];
        Span<Vector2> normalsB = stackalloc Vector2[countB];
        for (var index = 0; index < countB; index++)
        {
            verticesB[index] = relative.TransformPoint(polygonB.Vertices[index]);
            normalsB[index] = relative.Rotation.Rotate(polygonB.Normals[index]);
        }

        ReadOnlySpan<Vector2> verticesA = polygonA.Vertices;
        ReadOnlySpan<Vector2> normalsA = polygonA.Normals;
        var (edgeA, separationA) = FindMaxSeparation(verticesA, normalsA, verticesB);
        var (edgeB, separationB) = FindMaxSeparation(verticesB, normalsB, verticesA);
        if (separationA > speculativeDistance || separationB > speculativeDistance)
        {
            return default;
        }

        // Prefer A as the reference so the manifold does not flicker between equally separated faces.
        var flip = separationB > 0.1f * linearSlop + separationA;
        ReadOnlySpan<Vector2> reference = flip ? verticesB : verticesA;
        ReadOnlySpan<Vector2> incident = flip ? verticesA : verticesB;
        var referenceEdge = flip ? edgeB : edgeA;
        Vector2 referenceNormal = flip ? normalsB[edgeB] : normalsA[edgeA];
        var incidentEdge = FindIncidentEdge(referenceNormal, flip ? normalsA : normalsB);
        var separation = MathF.Max(separationA, separationB);

        var i11 = referenceEdge;
        var i12 = (referenceEdge + 1) % reference.Length;
        var i21 = incidentEdge;
        var i22 = (incidentEdge + 1) % incident.Length;
        if (separation > 0.1f * linearSlop)
        {
            // Separated polygons: when the closest features are two vertices, use the vertex-to-vertex direction instead of a face normal.
            var (fraction1, fraction2) = SegmentDistance(reference[i11], reference[i12], incident[i21], incident[i22]);
            if (fraction1 is 0 or 1 && fraction2 is 0 or 1)
            {
                var referenceVertex = fraction1 == 0 ? i11 : i12;
                var incidentVertex = fraction2 == 0 ? i21 : i22;
                return VertexToVertex(poseA, reference[referenceVertex], incident[incidentVertex], referenceVertex, incidentVertex, flip, speculativeDistance);
            }
        }

        return ClipEdges(poseA, reference, incident, i11, i12, i21, i22, flip, speculativeDistance);
    }

    private static Manifold CircleAgainstVertex(Pose poseA, Vector2 vertex, Vector2 center, float radius, float speculativeDistance)
    {
        var distance = Vector2.Distance(vertex, center);
        if (distance - radius > speculativeDistance)
        {
            return default;
        }

        Vector2 normal = (center - vertex) / distance;
        Vector2 onCircle = center - radius * normal;
        return SinglePoint(poseA, normal, (vertex + onCircle) / 2, distance - radius, 0);
    }

    private static (int Edge, float Separation) FindMaxSeparation(ReadOnlySpan<Vector2> vertices, ReadOnlySpan<Vector2> normals, ReadOnlySpan<Vector2> otherVertices)
    {
        var bestEdge = 0;
        var bestSeparation = float.MinValue;
        for (var edge = 0; edge < vertices.Length; edge++)
        {
            var separation = float.MaxValue;
            foreach (var other in otherVertices)
            {
                separation = MathF.Min(separation, Vector2.Dot(normals[edge], other - vertices[edge]));
            }

            if (separation > bestSeparation)
            {
                bestSeparation = separation;
                bestEdge = edge;
            }
        }

        return (bestEdge, bestSeparation);
    }

    private static int FindIncidentEdge(Vector2 referenceNormal, ReadOnlySpan<Vector2> incidentNormals)
    {
        var edge = 0;
        var minDot = float.MaxValue;
        for (var index = 0; index < incidentNormals.Length; index++)
        {
            var dot = Vector2.Dot(referenceNormal, incidentNormals[index]);
            if (dot < minDot)
            {
                minDot = dot;
                edge = index;
            }
        }

        return edge;
    }

    private static Manifold VertexToVertex(Pose poseA, Vector2 referenceVertex, Vector2 incidentVertex, int referenceIndex, int incidentIndex, bool flip,
        float speculativeDistance)
    {
        var distance = Vector2.Distance(referenceVertex, incidentVertex);
        if (distance > speculativeDistance)
        {
            return default;
        }

        Vector2 normal = (incidentVertex - referenceVertex) / distance;
        var id = flip ? MakeId(incidentIndex, referenceIndex) : MakeId(referenceIndex, incidentIndex);
        return SinglePoint(poseA, flip ? -normal : normal, (referenceVertex + incidentVertex) / 2, distance, id);
    }

    // Clips the incident edge against the side planes of the reference edge and keeps each clipped vertex as a point midway to the reference face.
    private static Manifold ClipEdges(Pose poseA, ReadOnlySpan<Vector2> reference, ReadOnlySpan<Vector2> incident, int i11, int i12, int i21, int i22, bool flip,
        float speculativeDistance)
    {
        Vector2 v11 = reference[i11];
        Vector2 v12 = reference[i12];
        Vector2 v21 = incident[i21];
        Vector2 v22 = incident[i22];
        Vector2 tangent = Vector2.Normalize(v12 - v11);
        Vector2 normal = new(tangent.Y, -tangent.X);

        var lower1 = 0f;
        var upper1 = Vector2.Dot(v12 - v11, tangent);
        // The incident edge runs against the tangent because both polygons wind counter-clockwise.
        var upper2 = Vector2.Dot(v21 - v11, tangent);
        var lower2 = Vector2.Dot(v22 - v11, tangent);
        Vector2 lower = lower2 < lower1 && upper2 - lower2 > float.Epsilon ? Vector2.Lerp(v22, v21, (lower1 - lower2) / (upper2 - lower2)) : v22;
        Vector2 upper = upper2 > upper1 && upper2 - lower2 > float.Epsilon ? Vector2.Lerp(v22, v21, (upper1 - lower2) / (upper2 - lower2)) : v21;
        var separationLower = Vector2.Dot(lower - v11, normal);
        var separationUpper = Vector2.Dot(upper - v11, normal);
        lower -= 0.5f * separationLower * normal;
        upper -= 0.5f * separationUpper * normal;

        Manifold manifold = new() { Normal = poseA.Rotation.Rotate(flip ? -normal : normal) };
        if (flip)
        {
            AddPoint(ref manifold, poseA, upper, separationUpper, MakeId(i21, i12), speculativeDistance);
            AddPoint(ref manifold, poseA, lower, separationLower, MakeId(i22, i11), speculativeDistance);
        }
        else
        {
            AddPoint(ref manifold, poseA, lower, separationLower, MakeId(i11, i22), speculativeDistance);
            AddPoint(ref manifold, poseA, upper, separationUpper, MakeId(i12, i21), speculativeDistance);
        }

        return manifold;
    }

    private static void AddPoint(ref Manifold manifold, Pose poseA, Vector2 localPoint, float separation, ushort id, float speculativeDistance)
    {
        if (separation > speculativeDistance)
        {
            return;
        }

        manifold.Points[manifold.PointCount++] = new() { AnchorA = poseA.Rotation.Rotate(localPoint), Separation = separation, Id = id };
    }

    private static Manifold SinglePoint(Pose poseA, Vector2 localNormal, Vector2 localPoint, float separation, ushort id)
    {
        Manifold manifold = new() { Normal = poseA.Rotation.Rotate(localNormal), PointCount = 1 };
        manifold.Points[0] = new() { AnchorA = poseA.Rotation.Rotate(localPoint), Separation = separation, Id = id };
        return manifold;
    }

    private static ushort MakeId(int featureA, int featureB) => (ushort)((byte)featureA << 8 | (byte)featureB);

    // Closest points between segments p1-q1 and p2-q2, as fractions along each segment.
    private static (float Fraction1, float Fraction2) SegmentDistance(Vector2 p1, Vector2 q1, Vector2 p2, Vector2 q2)
    {
        Vector2 d1 = q1 - p1;
        Vector2 d2 = q2 - p2;
        Vector2 r = p1 - p2;
        var dd1 = Vector2.Dot(d1, d1);
        var dd2 = Vector2.Dot(d2, d2);
        var rd1 = Vector2.Dot(r, d1);
        var rd2 = Vector2.Dot(r, d2);
        var d12 = Vector2.Dot(d1, d2);
        var denominator = dd1 * dd2 - d12 * d12;

        var fraction1 = denominator != 0 ? Math.Clamp((d12 * rd2 - rd1 * dd2) / denominator, 0, 1) : 0;
        var fraction2 = (d12 * fraction1 + rd2) / dd2;
        if (fraction2 < 0)
        {
            fraction2 = 0;
            fraction1 = Math.Clamp(-rd1 / dd1, 0, 1);
        }
        else if (fraction2 > 1)
        {
            fraction2 = 1;
            fraction1 = Math.Clamp((d12 - rd1) / dd1, 0, 1);
        }

        return (fraction1, fraction2);
    }
}
