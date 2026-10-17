using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>Position and rotation of a shape's local frame in world space.</summary>
internal readonly struct Pose(Vector2 position, Rotation rotation)
{
    internal Vector2 Position { get; } = position;

    internal Rotation Rotation { get; } = rotation;

    internal Vector2 TransformPoint(Vector2 local) => Rotation.Rotate(local) + Position;

    internal Vector2 InverseTransformPoint(Vector2 world) => Rotation.InverseRotate(world - Position);

    /// <summary>The pose of <paramref name="other"/> expressed in this pose's frame.</summary>
    internal Pose InverseMultiply(Pose other) => new(Rotation.InverseRotate(other.Position - Position), Rotation.InverseMultiply(other.Rotation));
}
