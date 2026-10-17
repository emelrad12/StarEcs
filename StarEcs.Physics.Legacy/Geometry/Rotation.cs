using System.Numerics;

namespace StarEcs.Physics.Legacy;

internal readonly struct Rotation(float cos, float sin)
{
    internal static readonly Rotation Identity = new(1, 0);

    internal float Cos { get; } = cos;

    internal float Sin { get; } = sin;

    internal static Rotation FromAngle(float angle)
    {
        var (sin, cos) = MathF.SinCos(angle);
        return new(cos, sin);
    }

    internal Vector2 Rotate(Vector2 vector) => new(Cos * vector.X - Sin * vector.Y, Sin * vector.X + Cos * vector.Y);

    internal Vector2 InverseRotate(Vector2 vector) => new(Cos * vector.X + Sin * vector.Y, Cos * vector.Y - Sin * vector.X);

    /// <summary>The rotation that takes this rotation to <paramref name="other"/>.</summary>
    internal Rotation InverseMultiply(Rotation other) => new(Cos * other.Cos + Sin * other.Sin, Cos * other.Sin - Sin * other.Cos);

    /// <summary>Wraps an angle into (-π, π].</summary>
    internal static float NormalizeAngle(float angle) => angle - 2 * MathF.PI * MathF.Ceiling((angle - MathF.PI) / (2 * MathF.PI));
}
