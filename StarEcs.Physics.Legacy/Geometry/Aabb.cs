using System.Numerics;

namespace StarEcs.Physics.Legacy;

public readonly record struct Aabb(Vector2 Min, Vector2 Max)
{
    public bool Overlaps(Aabb other) => Min.X <= other.Max.X && other.Min.X <= Max.X && Min.Y <= other.Max.Y && other.Min.Y <= Max.Y;

    public bool Contains(Vector2 point) => Min.X <= point.X && point.X <= Max.X && Min.Y <= point.Y && point.Y <= Max.Y;

    public Aabb Inflate(float amount) => new(Min - new Vector2(amount), Max + new Vector2(amount));

    public static Aabb Union(Aabb first, Aabb second) => new(Vector2.Min(first.Min, second.Min), Vector2.Max(first.Max, second.Max));
}
