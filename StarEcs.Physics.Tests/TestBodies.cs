using System.Numerics;

namespace StarEcs.Physics.Tests;

/// <summary>Spawns test bodies with the values a test names and sensible values for the rest: unit mass and inertia, no drag, every layer.</summary>
internal static class TestBodies
{
    internal const uint AllLayers = uint.MaxValue;

    internal static Entity<TWorld, TestShip> Ship<TWorld>(int shape, Vector3D position = default, Vector3 velocity = default, double mass = 1, uint layers = AllLayers,
        uint mask = AllLayers, uint group = 0) where TWorld : struct, IWorld
    {
        Entity<TWorld, TestShip> ship = Ecs.Spawn<TWorld, TestShip>();
        ship.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        ship.Set(new RotationComponent { W = 1 });
        ship.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        ship.Set(new MassComponent { Kilograms = mass });
        ship.Set(new InertiaComponent { X = 1, Y = 1, Z = 1 });
        ship.Set(new ShapeComponent { Id = shape });
        ship.Set(new CollisionFilterComponent { Layers = layers, Mask = mask, Group = group });
        return ship;
    }

    internal static Entity<TWorld, TestRock> Rock<TWorld>(int shape, Vector3D position = default, uint layers = AllLayers, uint mask = AllLayers, uint group = 0)
        where TWorld : struct, IWorld
    {
        Entity<TWorld, TestRock> rock = Ecs.Spawn<TWorld, TestRock>();
        rock.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        rock.Set(new RotationComponent { W = 1 });
        rock.Set(new ShapeComponent { Id = shape });
        rock.Set(new CollisionFilterComponent { Layers = layers, Mask = mask, Group = group });
        return rock;
    }

    internal static Entity<TWorld, TestBullet> Bullet<TWorld>(Vector3D position = default, Vector3 velocity = default, float radius = 0, double mass = 1, uint layers = AllLayers,
        uint mask = AllLayers, uint group = 0, bool interceptor = false) where TWorld : struct, IWorld
    {
        Entity<TWorld, TestBullet> bullet = Ecs.Spawn<TWorld, TestBullet>();
        bullet.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        bullet.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        bullet.Set(new MassComponent { Kilograms = mass });
        bullet.Set(new ParticleComponent { Radius = radius });
        bullet.Set(new CollisionFilterComponent { Layers = layers, Mask = mask, Group = group });
        if (interceptor) bullet.SetTag<Interceptor>();
        return bullet;
    }

    /// <summary>Registers a sphere of <paramref name="radius"/> around the body origin.</summary>
    internal static int Sphere(this ShapeRegistry shapes, float radius, float restitution = 0, float friction = 0) =>
        shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, radius) }, restitution, friction));
}

/// <summary>A world position in doubles, for test arguments.</summary>
internal readonly record struct Vector3D(double X, double Y, double Z);
