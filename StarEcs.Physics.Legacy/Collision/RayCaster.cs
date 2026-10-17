using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>Fraction runs from 0 to 1 along the ray's translation; point and normal are in world space.</summary>
internal readonly record struct RayCastResult(float Fraction, Vector2 Point, Vector2 Normal);

/// <summary>Ray casts against single convex shapes. A ray that starts inside a shape does not hit it.</summary>
internal static class RayCaster
{
    internal static bool CastCircle(Vector2 localCenter, float radius, Pose pose, Vector2 origin, Vector2 translation, out RayCastResult hit)
    {
        hit = default;
        var length = translation.Length();
        if (length == 0)
        {
            return false;
        }

        Vector2 center = pose.TransformPoint(localCenter);
        Vector2 direction = translation / length;
        Vector2 start = origin - center;
        var closest = -Vector2.Dot(start, direction);
        Vector2 offset = start + closest * direction;
        var offsetSquared = offset.LengthSquared();
        if (offsetSquared > radius * radius)
        {
            return false;
        }

        var distance = closest - MathF.Sqrt(radius * radius - offsetSquared);
        if (distance < 0 || distance > length)
        {
            return false;
        }

        Vector2 point = start + distance * direction;
        hit = new(distance / length, center + point, Vector2.Normalize(point));
        return true;
    }

    internal static bool CastPolygon(ConvexPolygon polygon, Pose pose, Vector2 origin, Vector2 translation, out RayCastResult hit)
    {
        hit = default;
        Vector2 start = pose.InverseTransformPoint(origin);
        Vector2 direction = pose.Rotation.InverseRotate(translation);
        ReadOnlySpan<Vector2> vertices = polygon.Vertices;
        ReadOnlySpan<Vector2> normals = polygon.Normals;

        // Clip the ray against every face plane; the entry face is the last one that raised the lower bound.
        var lower = 0f;
        var upper = 1f;
        var entryFace = -1;
        for (var face = 0; face < vertices.Length; face++)
        {
            var numerator = Vector2.Dot(normals[face], vertices[face] - start);
            var denominator = Vector2.Dot(normals[face], direction);
            if (denominator == 0)
            {
                if (numerator < 0)
                {
                    return false;
                }
            }
            else if (denominator < 0 && numerator < lower * denominator)
            {
                lower = numerator / denominator;
                entryFace = face;
            }
            else if (denominator > 0 && numerator < upper * denominator)
            {
                upper = numerator / denominator;
            }

            if (upper < lower)
            {
                return false;
            }
        }

        if (entryFace < 0)
        {
            return false;
        }

        hit = new(lower, origin + lower * translation, pose.Rotation.Rotate(normals[entryFace]));
        return true;
    }
}
