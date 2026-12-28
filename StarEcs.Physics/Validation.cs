using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace StarEcs.Physics;

/// <summary>
/// The single input contract enforced at every entry boundary of <c>StarEcs.Physics</c> (<see cref="ShapeRegistry.Register"/>, component
/// <see cref="IColumnarValidator{TReadOnlyRef}"/> implementations and <see cref="RigidMotion.Step"/>), so internal motion, tree and contact code can rely
/// on these invariants without repeating checks. The rules for single values are public, so that whoever loads a body from data can say which value is wrong before it is spawned.
/// </summary>
public static class PhysicsValidation
{
    internal const float UnitQuaternionTolerance = 1e-4f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsFinite(double x, double y, double z) => double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsFinite(float x, float y, float z) => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsFinite(Vector3 value) => IsFinite(value.X, value.Y, value.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsFinite(Quaternion value) => IsFinite(value.X, value.Y, value.Z) && float.IsFinite(value.W);

    /// <summary>The lanes, one bit each, in which one of three values is infinite or not a number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint NotFinite(Vector256<double> x, Vector256<double> y, Vector256<double> z)
    {
        // Times zero, only a value that is not finite gives anything but zero, and that stays in every sum.
        Vector256<double> all = x * 0.0 + y * 0.0 + z * 0.0;
        return ~Vector256.Equals(all, all).ExtractMostSignificantBits() & 0xF;
    }

    /// <summary>Whether <paramref name="value"/> can be a drag coefficient, a radius or a friction coefficient: finite and at least zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNonNegativeFinite(float value) => float.IsFinite(value) && value >= 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsNonNegativeFinite(Vector3 value) => IsNonNegativeFinite(value.X) && IsNonNegativeFinite(value.Y) && IsNonNegativeFinite(value.Z);

    /// <summary>Whether <paramref name="value"/> says how much something bounces: from 0 to 1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRestitution(float value) => value >= 0 && value <= 1;

    /// <summary>Whether <paramref name="kilograms"/> is finite, positive and produces a finite positive <c>float</c> inverse mass.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsValidMass(double kilograms)
    {
        float inverse = (float)(1.0 / kilograms);
        return double.IsFinite(kilograms) && kilograms > 0 && float.IsFinite(inverse) && inverse > 0;
    }

    /// <summary>Whether a principal moment of inertia is finite, positive and produces a finite positive <c>float</c> inverse.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsValidInertia(float value)
    {
        float inverse = 1f / value;
        return float.IsFinite(value) && value > 0 && float.IsFinite(inverse) && inverse > 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidInertia(Vector3 inertia) => IsValidInertia(inertia.X) && IsValidInertia(inertia.Y) && IsValidInertia(inertia.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsUnitQuaternion(float x, float y, float z, float w) => IsUnitQuaternion(new Quaternion(x, y, z, w));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsUnitQuaternion(Quaternion rotation)
    {
        float length = rotation.Length();
        return float.IsFinite(length) && MathF.Abs(length - 1) <= UnitQuaternionTolerance;
    }
}
