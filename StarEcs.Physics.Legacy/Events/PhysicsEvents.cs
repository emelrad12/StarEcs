using System.Numerics;

namespace StarEcs.Physics.Legacy;

/// <summary>The normal points from the first entity of the dispatched pair to the second.</summary>
public readonly record struct ContactBeginEvent(Vector2 Point, Vector2 Normal, float ApproachSpeed);

public readonly struct ContactEndEvent;

public readonly record struct ContactHitEvent(Vector2 Point, Vector2 Normal, float ApproachSpeed, float NormalImpulse);

public readonly struct SensorBeginEvent;

public readonly struct SensorEndEvent;

/// <summary>Fraction runs from 0 to 1 along the caster's sweep or beam; distance is in world units from the sweep start.</summary>
public readonly record struct CastHitEvent(Vector2 Point, Vector2 Normal, float Fraction, float Distance);

public interface IContactBeginHandler<TWorld, TA, TB> where TA : struct, IArchetypeSchema<TA> where TB : struct, IArchetypeSchema<TB>
{
    void OnContactBegin(Entity<TWorld, TA> a, Entity<TWorld, TB> b, in ContactBeginEvent contact);
}

public interface IContactEndHandler<TWorld, TA, TB> where TA : struct, IArchetypeSchema<TA> where TB : struct, IArchetypeSchema<TB>
{
    void OnContactEnd(Entity<TWorld, TA> a, Entity<TWorld, TB> b, in ContactEndEvent contact);
}

public interface IContactHitHandler<TWorld, TA, TB> where TA : struct, IArchetypeSchema<TA> where TB : struct, IArchetypeSchema<TB>
{
    void OnContactHit(Entity<TWorld, TA> a, Entity<TWorld, TB> b, in ContactHitEvent hit);
}

public interface ISensorBeginHandler<TWorld, TSensor, TVisitor> where TSensor : struct, IArchetypeSchema<TSensor> where TVisitor : struct, IArchetypeSchema<TVisitor>
{
    void OnSensorBegin(Entity<TWorld, TSensor> sensor, Entity<TWorld, TVisitor> visitor, in SensorBeginEvent overlap);
}

public interface ISensorEndHandler<TWorld, TSensor, TVisitor> where TSensor : struct, IArchetypeSchema<TSensor> where TVisitor : struct, IArchetypeSchema<TVisitor>
{
    void OnSensorEnd(Entity<TWorld, TSensor> sensor, Entity<TWorld, TVisitor> visitor, in SensorEndEvent overlap);
}

public interface ICastHitHandler<TWorld, TCaster, TTarget> where TCaster : struct, IArchetypeSchema<TCaster> where TTarget : struct, IArchetypeSchema<TTarget>
{
    void OnCastHit(Entity<TWorld, TCaster> caster, Entity<TWorld, TTarget> target, in CastHitEvent hit);
}
