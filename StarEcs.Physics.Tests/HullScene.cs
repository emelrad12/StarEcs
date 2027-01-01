using System.Numerics;

namespace StarEcs.Physics.Tests;

/// <summary>Where a ray of a <see cref="HullScene"/> starts and what it is aimed at.</summary>
internal enum HullRay
{
    /// <summary>From outside at a place inside a piece of a hull.</summary>
    Aimed,

    /// <summary>From inside a piece.</summary>
    StartingInside,

    /// <summary>From a face of a piece.</summary>
    StartingOnAFace,

    /// <summary>From an edge or a corner of a piece.</summary>
    StartingOnAnEdge,

    /// <summary>From at most 2 cm in front of or behind a face.</summary>
    StartingNearAFace,

    /// <summary>Along an axis of the world, some of them along a face.</summary>
    AlongAnAxis,

    /// <summary>From outside past an edge, at most 2 cm beside it.</summary>
    PastAnEdge,

    /// <summary>With no length or up to 2 cm, near a face.</summary>
    WithoutLength,
}

/// <summary>
/// A seeded scene of immovable hulls made of up to forty pieces each: boxes in line with the hull, turned ones, spheres and capsules. In a convex scene convex hulls
/// take the place of the boxes, half of them with the corners cut off. Half of the hulls are turned themselves. It gives rays of every <see cref="HullRay"/> kind at them.
/// </summary>
internal sealed class HullScene
{
    private readonly Random _random;
    private readonly List<Primitive[]> _shapes = [];
    private readonly List<(int Shape, Vector3D Position, Quaternion Rotation)> _hulls = [];

    /// <summary>How long rays are, at most.</summary>
    private readonly float _reach;

    private HullScene(int seed, float reach) => (_random, _reach) = (new Random(seed), reach);

    /// <param name="far">How far from the world's origin the scene lies, in metres.</param>
    /// <param name="spread">How far from the scene's middle the hulls lie along each axis, at most.</param>
    /// <param name="reach">How long the rays are, at most. They start up to half as far from the hull that they are aimed at.</param>
    /// <param name="filters">Whether the hulls are on different layers and in different groups. Otherwise every ray sees all of them.</param>
    public static HullScene Build<TWorld>(PhysicsSpace space, int seed, double far, bool onlyBoxes = false, bool filters = false, int hulls = 60, float spread = 500, float reach = 3000,
        bool convex = false)
        where TWorld : struct, IWorld
    {
        var scene = new HullScene(seed, reach);
        for (int shape = 0; shape < 12; shape++)
        {
            var pieces = new Primitive[1 + scene._random.Next(40)];
            for (int piece = 0; piece < pieces.Length; piece++) pieces[piece] = scene.Piece(turned: shape % 3 == 1 || (shape % 3 == 2 && scene._random.Next(2) == 0), onlyBoxes);
            scene._shapes.Add(pieces);
            space.Shapes.Register(new ShapeDefinition(convex ? [.. pieces.Select((piece, index) => piece.Kind == PrimitiveKind.Box ? Convex(piece, isCut: index % 2 == 1) : piece)] : pieces, 0, 0));
        }

        for (int index = 0; index < hulls; index++)
        {
            int shape = scene._random.Next(scene._shapes.Count);
            var position = new Vector3D(far + scene.Whole(spread), scene.Whole(spread), scene.Whole(spread));
            Quaternion rotation = index % 2 == 0 ? Quaternion.Identity : scene.Turn();
            Entity<TWorld> rock = TestBodies.Rock<TWorld>(shape + 1, position, layers: filters ? 1u << (index % 3) : TestBodies.AllLayers, group: filters ? (uint)(index % 4) : 0);
            rock.Set(new RotationComponent { X = rotation.X, Y = rotation.Y, Z = rotation.Z, W = rotation.W });
            scene._hulls.Add((shape, position, rotation));
        }

        space.StepBodies<TWorld>(0.1);
        return scene;
    }

    public Ray[] Rays(HullRay kind, int count)
    {
        var rays = new Ray[count];
        for (int index = 0; index < count; index++) rays[index] = Ray(kind);
        return rays;
    }

    private Ray Ray(HullRay kind)
    {
        (int shape, Vector3D position, Quaternion rotation) = _hulls[_random.Next(_hulls.Count)];
        Primitive piece = _shapes[shape][_random.Next(_shapes[shape].Length)];
        // A place in the piece's own frame, as shares of the box round it.
        Vector3 half = piece.Kind == PrimitiveKind.Box ? piece.HalfExtents : new Vector3(piece.Radius, piece.Radius + piece.HalfLength, piece.Radius);
        Vector3 share = Cube(1);
        int axis = _random.Next(3);
        if (kind is HullRay.StartingOnAFace or HullRay.StartingOnAnEdge or HullRay.StartingNearAFace or HullRay.PastAnEdge) share[axis] = Side();
        if (kind is HullRay.StartingOnAnEdge or HullRay.PastAnEdge) share[(axis + 1) % 3] = Side();
        if (kind == HullRay.StartingOnAnEdge && _random.Next(3) == 0) share[(axis + 2) % 3] = Side();
        Vector3 local = share * half;
        if (kind == HullRay.PastAnEdge) local[axis] += Between(-0.02f, 0.02f);
        // Not at the very limit of the touching tolerance, where a float decides whether the start counts as touching.
        if (kind == HullRay.StartingNearAFace) local[axis] += Side() * (_random.Next(2) == 0 ? Between(0, 0.0095f) : Between(0.0105f, 0.02f));
        if (kind == HullRay.PastAnEdge) local[(axis + 1) % 3] += Between(-0.02f, 0.02f);

        Vector3 at = Placed(local), way = Vector3.Normalize(Cube(1) + new Vector3(1e-3f)), from = at;
        float length = Between(1, _reach);
        switch (kind)
        {
            case HullRay.Aimed or HullRay.PastAnEdge:
                from -= way * Between(1, _reach / 2);
                break;
            case HullRay.AlongAnAxis:
                way = Vector3.Zero;
                way[_random.Next(3)] = Side();
                from -= way * (_random.Next(3) == 0 ? 0 : MathF.Round(Between(1, _reach / 2)));
                break;
            case HullRay.WithoutLength:
                length = _random.Next(2) == 0 ? 0 : Between(0, 0.02f);
                from += way * Between(-0.02f, 0.02f);
                break;
        }

        return new Ray(position.X + from.X, position.Y + from.Y, position.Z + from.Z, way, length, 0, TestBodies.AllLayers, 0);

        Vector3 Placed(Vector3 place) => Vector3.Transform(piece.Centre + Vector3.Transform(place, piece.Rotation), rotation);
    }

    /// <summary>A convex hull in the place of a box. If its corners are cut off, the middles of the box's faces are still on it.</summary>
    private static Primitive Convex(Primitive box, bool isCut)
    {
        Vector3[] corners = TestHulls.BoxCorners(box.HalfExtents);
        if (isCut) corners = [.. corners.SelectMany(corner => new[] { corner with { X = corner.X * 0.6f }, corner with { Y = corner.Y * 0.6f }, corner with { Z = corner.Z * 0.6f } })];
        return Primitive.Hull(corners.Select(corner => box.Centre + Vector3.Transform(corner, box.Rotation)).ToArray());
    }

    /// <summary>A piece whose place and sizes are whole metres, so that faces of different pieces often lie in one plane.</summary>
    private Primitive Piece(bool turned, bool onlyBoxes)
    {
        Vector3 centre = Cube(40);
        centre = new Vector3(MathF.Round(centre.X), MathF.Round(centre.Y), MathF.Round(centre.Z));
        Quaternion rotation = turned ? Turn() : Quaternion.Identity;
        return onlyBoxes ? Box() : _random.Next(10) switch
        {
            0 => Primitive.Sphere(centre, MathF.Ceiling(Between(0.5f, 12))),
            1 => Primitive.Capsule(centre, rotation, MathF.Ceiling(Between(0.5f, 15)), MathF.Ceiling(Between(0.5f, 6))),
            _ => Box(),
        };

        Primitive Box() => Primitive.Box(centre, rotation, new Vector3(MathF.Ceiling(Between(0.5f, 20)), MathF.Ceiling(Between(0.5f, 20)), MathF.Ceiling(Between(0.5f, 20))));
    }

    private double Whole(float size) => Math.Round((double)Between(-size, size));

    private float Side() => _random.Next(2) == 0 ? -1 : 1;

    private float Between(float low, float high) => low + (high - low) * _random.NextSingle();

    private Vector3 Cube(float size) => new(Between(-size, size), Between(-size, size), Between(-size, size));

    private Quaternion Turn() => Quaternion.Normalize(new Quaternion(Between(-1, 1), Between(-1, 1), Between(-1, 1), Between(-1, 1)));
}
