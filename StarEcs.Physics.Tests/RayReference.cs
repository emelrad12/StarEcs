using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Checks ray casts against <see cref="DoubleGeometry"/>, over every body of a space.</summary>
internal static class RayReference
{
    /// <summary>
    /// Checks a cast against the reference in doubles over every body. A ray that starts inside a body, or touching it and moving in, hits at zero the body it
    /// is deepest in. Otherwise the cast finds the first body it touches: within the touching band of its surface, never past a surface that the ray reaches,
    /// and never beyond the first such surface. A ray that comes within the band of a body without reaching its surface may hit it or pass it by: both are
    /// within the tolerance.
    /// </summary>
    public static void AssertMatches(PhysicsSpace space, Ray ray, bool found, in RayHit hit, string what)
    {
        List<Touch> touches = BruteRay(space, ray);
        Touch[] around = [.. touches.Where(touch => touch.Along == 0)];
        if (around.Length > 0)
        {
            double deepest = around.Max(touch => touch.Depth);
            // Bodies whose faces lie in one plane are equally deep, and which of them is then taken for the deepest is down to the last bit of a float.
            Entity[] deep = [.. around.Where(touch => touch.Depth >= deepest - 1e-6 * space.Table.Shapes[space.Bodies[touch.Entry].Shape].BoundRadius)
                .Select(touch => space.Bodies[touch.Entry].Entity)];
            Assert.IsTrue(found, $"{what}: it starts in a body");
            Assert.Contains(hit.Entity, deep, $"{what}: the body it is deepest in");
            Assert.AreEqual(0f, hit.Distance, what);
            return;
        }

        double firstSurface = touches.Select(touch => touch.Surface ?? double.PositiveInfinity).DefaultIfEmpty(double.PositiveInfinity).Min();
        if (!found)
        {
            Assert.IsTrue(double.IsPositiveInfinity(firstSurface), $"{what}: it reaches a surface {firstSurface} along it");
            return;
        }

        Entity entity = hit.Entity;
        Touch touched = touches.SingleOrDefault(touch => space.Bodies[touch.Entry].Entity == entity);
        Assert.AreEqual(entity, space.Bodies[touched.Entry].Entity, $"{what}: it comes within the band of the body it hit");
        double centreAlong = AssertTouching(space, touched.Entry, ray, hit, what);
        Assert.IsLessThanOrEqualTo(firstSurface + 2 * Band(space, space.Bodies[touched.Entry], ray), centreAlong, $"{what}: no later than the first surface at {firstSurface}");
    }

    /// <summary>Every body the ray comes within the touching band of: where it does, where it reaches the surface if it does, and how deep it starts.</summary>
    private static List<Touch> BruteRay(PhysicsSpace space, Ray ray)
    {
        var origin = new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ);
        Vector3D direction = DoubleGeometry.Of(ray.Direction);
        var touches = new List<Touch>();
        for (int index = 0; index < space.BodyCount; index++)
        {
            ref readonly BodyEntry body = ref space.Bodies[index];
            if (!CollisionFilter.Sees(ray.Mask, ray.Group, body.Filter.Layers, body.Filter.Group) || !body.Entity.IsAlive) continue;
            double bound = space.Table.Shapes[body.Shape].BoundRadius, band = Band(space, body, ray);
            var position = new Vector3D(body.StartX + body.Path.X, body.StartY + body.Path.Y, body.StartZ + body.Path.Z);
            double nearest = Math.Clamp(DoubleGeometry.Along(position, origin, direction), 0, ray.Length);
            Vector3D gap = DoubleGeometry.Minus(position, DoubleGeometry.At(origin, direction, nearest));
            if (Math.Sqrt(DoubleGeometry.Dot(gap, gap)) > bound + ray.Radius + 1) continue;
            if (DoubleGeometry.Enter(space, body, origin, direction, ray.Length, ray.Radius, band) is not { } along) continue;

            double? surface = DoubleGeometry.Enter(space, body, origin, direction, ray.Length, ray.Radius, band, level: 0);
            double depth = along == 0 ? Math.Max(-DoubleGeometry.DistanceAlong(space, body, origin, direction, 0, ray.Radius), 0) : 0;
            touches.Add(new Touch(index, along, surface, depth));
        }

        return touches;
    }

    /// <summary>
    /// The ray's ball at the hit, found from the hit's point and normal, is on the ray, touches the body's surface within the band and has not passed the
    /// surface, which advancement never does; its distance is the hit's. Returns how far along the ray the ball is.
    /// </summary>
    private static double AssertTouching(PhysicsSpace space, int entry, Ray ray, in RayHit hit, string what)
    {
        ref readonly BodyEntry body = ref space.Bodies[entry];
        double band = Band(space, body, ray), allowed = 2 * band;
        var origin = new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ);
        Vector3D direction = DoubleGeometry.Of(ray.Direction);
        var centre = new Vector3D(hit.PointX + hit.NormalX * ray.Radius, hit.PointY + hit.NormalY * ray.Radius, hit.PointZ + hit.NormalZ * ray.Radius);
        double centreAlong = DoubleGeometry.Along(centre, origin, direction);
        Assert.AreEqual(0, DoubleGeometry.FromLine(centre, origin, direction), allowed, $"{what}: the ball is on the ray");
        Assert.AreEqual(0, DoubleGeometry.DistanceAlong(space, body, origin, direction, centreAlong, ray.Radius), allowed, $"{what}: the ball touches the surface");
        if (DoubleGeometry.Enter(space, body, origin, direction, ray.Length, ray.Radius, band, level: 0) is { } surface)
            Assert.IsLessThanOrEqualTo(surface + allowed, centreAlong, $"{what}: no later than the surface at {surface}");
        Assert.AreEqual(centreAlong, hit.Distance, allowed + 2 * (MathF.BitIncrement(hit.Distance) - hit.Distance), $"{what}: the distance is the ball's");
        return centreAlong;
    }

    private readonly record struct Touch(int Entry, double Along, double? Surface, double Depth);

    /// <summary>How near a surface counts as touching: the casts' tolerance for a ball of the ray's radius against the body's primitives, at their own scale.</summary>
    private static double Band(PhysicsSpace space, in BodyEntry body, Ray ray) =>
        Math.Max(0.01, 0.001 * ray.Radius) + 1e-6 * (space.Table.Shapes[body.Shape].BoundRadius + ray.Radius);

    /// <summary>
    /// How far along a ray the first surface is, if the ray plainly goes through it: it starts clear of every piece, and passes from the touching band before
    /// one piece to as far behind its surface within half a metre, with no other piece's band before that surface. Null for any other ray.
    /// </summary>
    public static double? ClearSurface(PhysicsSpace space, Ray ray)
    {
        var origin = new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ);
        Vector3D direction = DoubleGeometry.Of(ray.Direction);
        var entries = new List<(double Band, double? Surface, double? Behind)>();
        for (int index = 0; index < space.BodyCount; index++)
        {
            ref readonly BodyEntry body = ref space.Bodies[index];
            double band = Band(space, body, ray);
            for (int piece = 0; piece < space.Table.Shapes[body.Shape].Count; piece++)
            {
                double? Enter(double level) => DoubleGeometry.EnterPiece(space, space.Bodies[index], piece, origin, direction, ray.Length, ray.Radius, band, level);
                if (Enter(band) is { } first) entries.Add((first, Enter(0), Enter(-band)));
            }
        }

        if (entries.Count == 0) return null;
        (double near, double? surface, double? behind) = entries.MinBy(entry => entry.Band);
        return near > 0 && surface is not null && behind - near < 0.5 && entries.Count(entry => entry.Band <= surface) == 1 ? surface : null;
    }

    /// <summary>Whether a ray starts within the touching band of the surface of the body that <paramref name="entity"/> names.</summary>
    public static bool StartsAtTheSurface(PhysicsSpace space, Ray ray, Entity entity)
    {
        ref readonly BodyEntry body = ref space.Bodies[EntryOf(space, entity)];
        return Math.Abs(DoubleGeometry.Distance(space, body, new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ))) <= Band(space, body, ray);
    }

    /// <summary>Whether a ray starts within the touching band of the surface of some body that it then never gets deeper into than that band.</summary>
    public static bool OnlyGrazesItsStart(PhysicsSpace space, Ray ray)
    {
        var origin = new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ);
        for (int index = 0; index < space.BodyCount; index++)
        {
            ref readonly BodyEntry body = ref space.Bodies[index];
            double band = Band(space, body, ray);
            if (Math.Abs(DoubleGeometry.Distance(space, body, origin)) > band) continue;
            for (int piece = 0; piece < space.Table.Shapes[body.Shape].Count; piece++)
                if (DoubleGeometry.EnterPiece(space, body, piece, origin, DoubleGeometry.Of(ray.Direction), 1e-3, 0, band) is not null
                    && !DoubleGeometry.GoesDeeper(space, body, piece, origin, DoubleGeometry.Of(ray.Direction), ray.Length, band))
                    return true;
        }

        return false;
    }

    /// <summary>How far a hit's point is from the surface of the body it names: negative inside.</summary>
    public static double FromSurface(PhysicsSpace space, in RayHit hit) =>
        DoubleGeometry.Distance(space, space.Bodies[EntryOf(space, hit.Entity)], new Vector3D(hit.PointX, hit.PointY, hit.PointZ));

    private static int EntryOf(PhysicsSpace space, Entity entity) => Array.FindIndex(space.Bodies, 0, space.BodyCount, body => body.Entity == entity);
}
