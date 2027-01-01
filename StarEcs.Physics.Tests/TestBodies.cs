using System.Numerics;

namespace StarEcs.Physics.Tests;

/// <summary>Spawns test bodies with the values a test names and sensible values for the rest: unit mass and inertia, no drag, every layer.</summary>
internal static class TestBodies
{
    internal const uint AllLayers = uint.MaxValue;

    internal static Entity<TWorld, TestShip> Ship<TWorld>(int shape, Vector3D position = default, Vector3 velocity = default, double mass = 1, uint layers = AllLayers,
        uint mask = AllLayers, uint group = 0, float inertia = 1) where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestShip> ship = Ecs.Spawn<TWorld, TestShip>();
        ship.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        ship.Set(new RotationComponent { W = 1 });
        ship.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        ship.Set(new MassComponent { Kilograms = mass });
        ship.Set(new InertiaComponent { X = inertia, Y = inertia, Z = inertia });
        ship.Set(new ShapeComponent { Id = shape });
        ship.Set(new CollisionFilterComponent { Layers = layers, Mask = mask, Group = group });
        return ship.Commit();
    }

    internal static Entity<TWorld, TestDrifter> Drifter<TWorld>(Vector3D position = default, Vector3 velocity = default) where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestDrifter> drifter = Ecs.Spawn<TWorld, TestDrifter>();
        drifter.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        drifter.Set(new RotationComponent { W = 1 });
        drifter.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        drifter.Set(new MassComponent { Kilograms = 1 });
        drifter.Set(new InertiaComponent { X = 1, Y = 1, Z = 1 });
        return drifter.Commit();
    }

    internal static Entity<TWorld, TestRock> Rock<TWorld>(int shape, Vector3D position = default, uint layers = AllLayers, uint mask = AllLayers, uint group = 0)
        where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestRock> rock = Ecs.Spawn<TWorld, TestRock>();
        rock.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        rock.Set(new RotationComponent { W = 1 });
        rock.Set(new ShapeComponent { Id = shape });
        rock.Set(new CollisionFilterComponent { Layers = layers, Mask = mask, Group = group });
        return rock.Commit();
    }

    internal static Entity<TWorld, TestBullet> Bullet<TWorld>(Vector3D position = default, Vector3 velocity = default, float radius = 0, double mass = 1, uint layers = AllLayers,
        uint mask = AllLayers, uint group = 0, bool interceptor = false, float restitution = 0, float friction = 0) where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestBullet> bullet = Ecs.Spawn<TWorld, TestBullet>();
        bullet.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        bullet.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        bullet.Set(new MassComponent { Kilograms = mass });
        bullet.Set(new ParticleComponent { Radius = radius, Restitution = restitution, Friction = friction });
        bullet.Set(new CollisionFilterComponent { Layers = layers, Mask = mask, Group = group });
        if (interceptor) bullet.SetTag<Interceptor>();
        return bullet.Commit();
    }

    internal static Entity<TWorld, TestSpark> Spark<TWorld>(Vector3D position = default, Vector3 velocity = default, float radius = 0) where TWorld : struct, IWorld
    {
        SpawnReservation<TWorld, TestSpark> spark = Ecs.Spawn<TWorld, TestSpark>();
        spark.Set(new PositionComponent { X = position.X, Y = position.Y, Z = position.Z });
        spark.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        spark.Set(new MassComponent { Kilograms = 1 });
        spark.Set(new ParticleComponent { Radius = radius });
        return spark.Commit();
    }

    /// <summary>Spawns a hull of a thousand tonnes that has a floor below and a wall 1 m thick on either side along Y. It is 10 m wide inside.</summary>
    internal static Entity<TWorld> OpenHull<TWorld>(PhysicsSpace space, Vector3D position = default) where TWorld : struct, IWorld
    {
        int shape = space.Shapes.Register(new ShapeDefinition(new[]
        {
            Primitive.Box(new Vector3(0, 0, -5.5f), Quaternion.Identity, new Vector3(6, 6, 0.5f)), Primitive.Box(new Vector3(0, 5.5f, 0), Quaternion.Identity, new Vector3(6, 0.5f, 6)),
            Primitive.Box(new Vector3(0, -5.5f, 0), Quaternion.Identity, new Vector3(6, 0.5f, 6)),
        }, 0, 0.4f));
        return Ship<TWorld>(shape, position, mass: 1e6, inertia: 3e7f);
    }

    /// <summary>A unit vector that points anywhere.</summary>
    internal static Vector3 Direction(Random random) => Vector3.Transform(Vector3.UnitX, Turn(random));

    /// <summary>A rotation by any angle about any axis.</summary>
    internal static Quaternion Turn(Random random) =>
        Quaternion.CreateFromYawPitchRoll(random.NextSingle() * MathF.Tau, random.NextSingle() * MathF.Tau, random.NextSingle() * MathF.Tau);

    /// <summary>Where <paramref name="body"/> is in the frame of <paramref name="hull"/>.</summary>
    internal static Vector3 PlaceOf<TWorld>(this Entity<TWorld> hull, Entity<TWorld> body) where TWorld : struct, IWorld =>
        Vector3.Transform(body.Position() - hull.Position(), Quaternion.Conjugate(hull.Rotation()));

    /// <summary>Registers a capsule around the body origin, its segment along local <paramref name="axis"/>.</summary>
    internal static int Capsule(this ShapeRegistry shapes, Vector3 axis, float halfLength, float radius, float restitution = 0, float friction = 0) =>
        shapes.Register(new ShapeDefinition(new[] { Primitive.Capsule(-axis * halfLength, axis * halfLength, radius) }, restitution, friction));

    /// <summary>Registers a box around the body origin.</summary>
    internal static int Box(this ShapeRegistry shapes, Vector3 halfExtents, float restitution = 0, float friction = 0) =>
        shapes.Register(new ShapeDefinition(new[] { Primitive.Box(Vector3.Zero, Quaternion.Identity, halfExtents) }, restitution, friction));

    /// <summary>Registers the hull of <paramref name="points"/>.</summary>
    internal static int Hull(this ShapeRegistry shapes, Vector3[] points, float restitution = 0, float friction = 0) =>
        shapes.Register(new ShapeDefinition(new[] { Primitive.Hull(points) }, restitution, friction));

    /// <summary>Every contact of the space's most recent step call, buffer after buffer.</summary>
    internal static List<Contact> All(this ContactList contacts)
    {
        var all = new List<Contact>();
        for (int buffer = 0; buffer < contacts.BufferCount; buffer++) all.AddRange(contacts.GetBuffer(buffer).ToArray());
        return all;
    }

    internal static Vector3D Position<TEntity>(this TEntity body) where TEntity : struct, IEntity =>
        body.Read<PositionComponent>() is var p ? new Vector3D(p.X, p.Y, p.Z) : default;

    internal static Vector3 Linear<TEntity>(this TEntity body) where TEntity : struct, IEntity =>
        body.Read<LinearVelocityComponent>() is var v ? new Vector3(v.X, v.Y, v.Z) : default;

    internal static Vector3 Angular<TEntity>(this TEntity body) where TEntity : struct, IEntity =>
        body.Read<AngularVelocityComponent>() is var w ? new Vector3(w.X, w.Y, w.Z) : default;

    internal static Quaternion Rotation<TEntity>(this TEntity body) where TEntity : struct, IEntity =>
        body.Read<RotationComponent>() is var q ? new Quaternion(q.X, q.Y, q.Z, q.W) : default;

    /// <summary>
    /// The gap between two single-primitive bodies where they stand, measured in a frame at <paramref name="a"/>'s origin: negative when they overlap. Two
    /// boxes are measured as the depth of their overlap along the separating axes, negated, or zero when they do not overlap.
    /// </summary>
    internal static float Gap<TA, TB>(this PhysicsSpace space, TA a, TB b) where TA : struct, IEntity where TB : struct, IEntity
    {
        WorldPrimitive primitiveA = Placed(space, a, a.Position()), primitiveB = Placed(space, b, a.Position());
        if (primitiveA.Kind == PrimitiveKind.Box && primitiveB.Kind == PrimitiveKind.Box)
            return PrimitiveMath.SweepBoxes(primitiveA, primitiveB, Vector3.Zero, 1, 0, out SweepHit hit) ? -hit.Depth : 0;
        return PrimitiveMath.Measure(primitiveA, primitiveB).Distance;
    }

    /// <summary>How deep the pieces of two bodies that overlap most are in each other, or zero if none overlap.</summary>
    internal static float Overlap<TA, TB>(this PhysicsSpace space, TA a, TB b) where TA : struct, IEntity where TB : struct, IEntity
    {
        ShapeTable table = space.Shapes.Table;
        ShapeData shapeA = table.Shapes[a.Read<ShapeComponent>().Id], shapeB = table.Shapes[b.Read<ShapeComponent>().Id];
        return ShapeMath.SweepShapes(table, shapeA, a.Rotation(), shapeB, b.Rotation(), b.Position() - a.Position(), Vector3.Zero, out SweepHit hit) ? hit.Depth : 0;
    }

    private static WorldPrimitive Placed<TEntity>(PhysicsSpace space, TEntity body, Vector3D origin) where TEntity : struct, IEntity
    {
        ShapeTable table = space.Shapes.Table;
        PrimitiveData data = table.PrimitivesOf(table.Shapes[body.Read<ShapeComponent>().Id])[0];
        Vector3D position = body.Position();
        var offset = new Vector3((float)(position.X - origin.X), (float)(position.Y - origin.Y), (float)(position.Z - origin.Z));
        return WorldPrimitive.Place(data, offset, body.Has<RotationComponent>() ? body.Rotation() : Quaternion.Identity);
    }

    /// <summary>Registers a sphere of <paramref name="radius"/> around the body origin.</summary>
    internal static int Sphere(this ShapeRegistry shapes, float radius, float restitution = 0, float friction = 0) =>
        shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, radius) }, restitution, friction));
}

/// <summary>A world position in doubles, for test arguments.</summary>
internal readonly record struct Vector3D(double X, double Y, double Z)
{
    public static Vector3D operator +(Vector3D a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vector3 operator -(Vector3D a, Vector3D b) => new((float)(a.X - b.X), (float)(a.Y - b.Y), (float)(a.Z - b.Z));
}
