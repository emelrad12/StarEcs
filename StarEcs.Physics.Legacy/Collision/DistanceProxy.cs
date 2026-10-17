using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics.Legacy;

[InlineArray(ConvexPolygon.MaxVertices)]
internal struct ProxyPoints
{
    private Vector2 _element;
}

/// <summary>A convex point set with a rounding radius, in shape-local space, stored inline so queries allocate nothing.</summary>
internal struct DistanceProxy
{
    internal ProxyPoints Points;
    internal int Count;
    internal float Radius;

    internal static DistanceProxy FromPolygon(ConvexPolygon polygon)
    {
        DistanceProxy proxy = new() { Count = polygon.Vertices.Length };
        polygon.Vertices.CopyTo(proxy.Points);
        return proxy;
    }

    internal static DistanceProxy FromCircle(Vector2 center, float radius)
    {
        DistanceProxy proxy = new() { Count = 1, Radius = radius };
        proxy.Points[0] = center;
        return proxy;
    }

    internal static DistanceProxy FromPoint(Vector2 point) => FromCircle(point, 0);

    internal static DistanceProxy FromBox(Aabb box)
    {
        DistanceProxy proxy = new() { Count = 4 };
        proxy.Points[0] = box.Min;
        proxy.Points[1] = new(box.Max.X, box.Min.Y);
        proxy.Points[2] = box.Max;
        proxy.Points[3] = new(box.Min.X, box.Max.Y);
        return proxy;
    }

    internal readonly int FindSupport(Vector2 direction)
    {
        var best = 0;
        var bestValue = Vector2.Dot(Points[0], direction);
        for (var index = 1; index < Count; index++)
        {
            var value = Vector2.Dot(Points[index], direction);
            if (value > bestValue)
            {
                bestValue = value;
                best = index;
            }
        }

        return best;
    }
}
