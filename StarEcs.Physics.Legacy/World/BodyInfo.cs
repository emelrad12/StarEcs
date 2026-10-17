namespace StarEcs.Physics.Legacy;

internal enum BodyKind : byte
{
    Inactive,
    Static,
    Dynamic,
    Moving,
    Caster,
}

/// <summary>Per-step, non-solver data of one gathered entity. Casters keep their cast filter in <see cref="Filter"/>.</summary>
internal struct BodyInfo
{
    internal BodyKey Key;
    internal BodyKind Kind;
    internal Shape2D? Shape;
    internal CollisionFilter Filter;
    internal float Friction;
    internal float Restitution;
    internal bool IsSensor;
    internal bool CollisionsDisabled;
    internal bool Teleported;
    internal CasterMode CastMode;
    internal float CastLength;
    internal bool CastDisabled;

    internal readonly bool HasActiveCollider => Kind is BodyKind.Static or BodyKind.Dynamic && !CollisionsDisabled;

    internal readonly bool IsSolid => HasActiveCollider && !IsSensor;
}

internal readonly record struct Proxy(int Body, int Part);
