using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>An entity of any registered archetype; <c>PhysicsWorld.TryGet</c> converts it back to a typed handle.</summary>
public readonly record struct PhysicsEntity
{
    internal PhysicsEntity(int registration, int slot, uint generation)
    {
        Registration = registration;
        Slot = slot;
        Generation = generation;
    }

    internal int Registration { get; }

    internal int Slot { get; }

    internal uint Generation { get; }
}

/// <summary>Fraction runs from 0 to 1 along the ray's translation.</summary>
public readonly record struct RayHit(PhysicsEntity Entity, Vector2 Point, Vector2 Normal, float Fraction);
