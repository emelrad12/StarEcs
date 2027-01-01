using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Builds placed primitives the way the step does, through a <see cref="ShapeRegistry"/>, and checks what the primitive tests return.</summary>
internal static class TestPrimitives
{
    internal static WorldPrimitive Sphere(float x, float y, float z, float radius) => Place(Primitive.Sphere(new Vector3(x, y, z), radius));

    /// <summary>A capsule whose segment runs <paramref name="halfLength"/> each way from <paramref name="centre"/> along unit vector <paramref name="axis"/>.</summary>
    internal static WorldPrimitive Capsule(Vector3 centre, Vector3 axis, float halfLength, float radius) =>
        Place(Primitive.Capsule(centre - axis * halfLength, centre + axis * halfLength, radius));

    internal static WorldPrimitive Box(Vector3 centre, Vector3 halfExtents) => Box(centre, Quaternion.Identity, halfExtents);

    internal static WorldPrimitive Box(Vector3 centre, Quaternion rotation, Vector3 halfExtents) => Place(Primitive.Box(centre, rotation, halfExtents));

    internal static WorldPrimitive Hull(Vector3[] points) => Place(Primitive.Hull(points));

    internal static WorldPrimitive Place(Primitive primitive) => Place(primitive, Vector3.Zero, Quaternion.Identity);

    /// <summary>The primitive of a body at <paramref name="origin"/>, turned by <paramref name="rotation"/>.</summary>
    internal static WorldPrimitive Place(Primitive primitive, Vector3 origin, Quaternion rotation)
    {
        var registry = new ShapeRegistry();
        int id = registry.Register(new ShapeDefinition(new[] { primitive }, 0, 0));
        return WorldPrimitive.Place(registry.Table.PrimitivesOf(registry.Table.Shapes[id])[0], origin, rotation);
    }

    internal static WorldPrimitive Moved(this WorldPrimitive primitive, Vector3 by)
    {
        primitive.Centre += by;
        return primitive;
    }

    internal static Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);

    internal static void AreNear(Vector3 expected, Vector3 actual, float tolerance, string what) =>
        Assert.IsLessThanOrEqualTo(tolerance, Vector3.Distance(expected, actual), $"{what}: expected {expected}, was {actual}.");

    /// <summary>Asserts that <paramref name="b"/>, moving by <paramref name="motion"/>, hits <paramref name="a"/> at a time and normal close to those given.</summary>
    /// <remarks>
    /// The swept test reports the moment the gap is within the tolerance, so a grazing hit comes slightly early, where the normal has not finished turning:
    /// grazing cases pass a wider <paramref name="timeTolerance"/> and <paramref name="normalTolerance"/>.
    /// </remarks>
    internal static SweepHit AssertSweepHits(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float time, Vector3 normal, float timeTolerance = -1,
        float normalTolerance = 2e-3f)
    {
        Assert.IsTrue(PrimitiveMath.Sweep(a, b, motion, 1, out SweepHit hit), "The swept test found no hit.");
        float tolerance = PrimitiveMath.Tolerance(a, b);
        if (timeTolerance < 0) timeTolerance = tolerance / motion.Length() + 1e-5f;
        Assert.AreEqual(time, hit.Time, timeTolerance, "time of impact");
        Assert.AreEqual(0f, hit.Depth, "depth of a hit in motion");
        AreNear(normal, hit.Normal, normalTolerance, "normal");
        if (a.Kind != PrimitiveKind.Box || b.Kind != PrimitiveKind.Box)
        {
            // Within the tolerance of touching, never inside.
            float gap = PrimitiveMath.Measure(a, b.Moved(motion * hit.Time)).Distance;
            Assert.IsTrue(gap >= -1e-4f && gap <= tolerance, $"The gap at the reported time is {gap}.");
        }

        return hit;
    }

    internal static void AssertSweepMisses(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float latest = 1) =>
        Assert.IsFalse(PrimitiveMath.Sweep(a, b, motion, latest, out SweepHit hit), $"The swept test hit at time {hit.Time}.");

    /// <summary>Asserts a contact at the start of the tick with the given depth and normal.</summary>
    internal static SweepHit AssertSweepOverlaps(in WorldPrimitive a, in WorldPrimitive b, Vector3 motion, float depth, Vector3 normal)
    {
        Assert.IsTrue(PrimitiveMath.Sweep(a, b, motion, 1, out SweepHit hit), "The swept test found no overlap.");
        Assert.AreEqual(0f, hit.Time, "time of an overlap");
        Assert.AreEqual(depth, hit.Depth, 1e-4f, "depth");
        AreNear(normal, hit.Normal, 2e-3f, "normal");
        return hit;
    }

    internal static Separation AssertMeasures(in WorldPrimitive a, in WorldPrimitive b, float distance, Vector3 normal)
    {
        Separation separation = PrimitiveMath.Measure(a, b);
        Assert.AreEqual(distance, separation.Distance, 1e-4f, "distance");
        AreNear(normal, separation.Normal, 1e-4f, "normal");
        AreNear(separation.PointA + separation.Normal * separation.Distance, separation.PointB, 1e-4f, "point B from point A along the normal");
        return separation;
    }
}
