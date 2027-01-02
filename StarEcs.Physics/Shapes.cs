using System.Numerics;
using static System.FormattableString;

namespace StarEcs.Physics;

/// <summary>The kinds of primitive a shape is made of.</summary>
public enum PrimitiveKind : byte
{
    /// <summary>A sphere around its centre.</summary>
    Sphere,

    /// <summary>A segment with a radius around it: a cylinder with hemispherical ends.</summary>
    Capsule,

    /// <summary>An oriented box.</summary>
    Box,

    /// <summary>The smallest convex solid around a set of points.</summary>
    Hull,
}

/// <summary>
/// One sphere, capsule, oriented box or convex hull in a body's local frame. Build it with <see cref="Sphere"/>,
/// <see cref="Capsule(Vector3, Quaternion, float, float)"/>, <see cref="Box"/> or <see cref="Hull"/>, which leave the fields a kind does not use at zero. A
/// capsule is a segment of <see cref="HalfLength"/> each way along its local Y axis, with <see cref="Radius"/> around it. A hull is given by
/// <see cref="Points"/> alone, which lie in the body's frame.
/// </summary>
public readonly record struct Primitive(PrimitiveKind Kind, Vector3 Centre, Quaternion Rotation, float Radius, float HalfLength, Vector3 HalfExtents, ReadOnlyMemory<Vector3> Points)
{
    /// <summary>A sphere of <paramref name="radius"/> around <paramref name="centre"/>.</summary>
    public static Primitive Sphere(Vector3 centre, float radius) => new(PrimitiveKind.Sphere, centre, Quaternion.Identity, radius, 0, Vector3.Zero, default);

    /// <summary>
    /// A capsule around <paramref name="centre"/> whose segment runs <paramref name="halfLength"/> each way along its local Y axis, turned by
    /// <paramref name="rotation"/>, with <paramref name="radius"/> around it.
    /// </summary>
    public static Primitive Capsule(Vector3 centre, Quaternion rotation, float halfLength, float radius) =>
        new(PrimitiveKind.Capsule, centre, rotation, radius, halfLength, Vector3.Zero, default);

    /// <summary>A capsule around the segment from <paramref name="from"/> to <paramref name="to"/>, which must differ.</summary>
    public static Primitive Capsule(Vector3 from, Vector3 to, float radius)
    {
        Vector3 axis = to - from;
        float length = axis.Length();
        Quaternion rotation = length > 0 ? RotationBetween(Vector3.UnitY, axis / length) : Quaternion.Identity;
        return new(PrimitiveKind.Capsule, (from + to) * 0.5f, rotation, radius, length * 0.5f, Vector3.Zero, default);
    }

    /// <summary>A box around <paramref name="centre"/> reaching <paramref name="halfExtents"/> each way along its local axes, turned by <paramref name="rotation"/>.</summary>
    public static Primitive Box(Vector3 centre, Quaternion rotation, Vector3 halfExtents) => new(PrimitiveKind.Box, centre, rotation, 0, 0, halfExtents, default);

    /// <summary>
    /// The smallest convex solid around <paramref name="points"/>, 4 to 64 of them in the body's frame that do not all lie in one plane. Points inside the solid
    /// change nothing. A concave body is a shape of several hulls.
    /// </summary>
    public static Primitive Hull(ReadOnlyMemory<Vector3> points) => new(PrimitiveKind.Hull, Vector3.Zero, Quaternion.Identity, 0, 0, Vector3.Zero, points);

    /// <summary>
    /// The flat faces of a hull, as registration works them out: each has its corners in the body's frame, counter-clockwise as seen from outside. It is for
    /// showing a hull, and works the solid out anew each time. Throws <see cref="InvalidOperationException"/> for another kind of primitive, and for a hull that
    /// no registry accepts.
    /// </summary>
    public Vector3[][] FindHullFaces()
    {
        if (Kind != PrimitiveKind.Hull) throw new InvalidOperationException($"Only a hull has faces to find, and this is a {Kind}.");
        HullData solid = ShapeRegistry.TryBuild(Points.Span) ?? throw new InvalidOperationException("The points of this hull make no solid that can be registered.");
        var faces = new Vector3[solid.FaceCount][];
        for (int face = 0; face < faces.Length; face++)
        {
            ReadOnlySpan<byte> loop = solid.FaceCorners(face);
            faces[face] = new Vector3[loop.Length];
            for (int corner = 0; corner < loop.Length; corner++) faces[face][corner] = solid.Centre + solid.Corner(loop[corner]);
        }

        return faces;
    }

    /// <summary>The shortest rotation that turns unit vector <paramref name="from"/> onto unit vector <paramref name="to"/>.</summary>
    private static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        float dot = Vector3.Dot(from, to);
        if (dot < -0.999999f)
        {
            Vector3 axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitZ, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        Vector3 cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1 + dot));
    }
}

/// <summary>
/// A shape to register: its primitives, how much it bounces (0 to 1) and its friction coefficient (0 or more). The primitives are copied at registration.
/// </summary>
public sealed record ShapeDefinition(ReadOnlyMemory<Primitive> Primitives, float Restitution, float Friction);

/// <summary>A registered primitive with everything the step needs worked out: its local axes, its bounding sphere and its size.</summary>
internal struct PrimitiveData
{
    public PrimitiveKind Kind;
    public Vector3 Centre;

    /// <summary>The primitive's local axes in the body frame. A capsule's segment runs along <see cref="AxisY"/>, and a hull's axes are the body's.</summary>
    public Vector3 AxisX, AxisY, AxisZ;

    public float Radius;
    public float HalfLength;

    /// <summary>Half the size of a box, or of a hull's bounding box, along the axes.</summary>
    public Vector3 HalfExtents;

    /// <summary>The radius of the sphere around <see cref="Centre"/> that holds the primitive.</summary>
    public float BoundRadius;

    /// <summary>The corners, faces and edges of a hull or a box, around <see cref="Centre"/> along the axes; null for the round kinds.</summary>
    public HullData? Hull;
}

/// <summary>
/// A registered shape: where its primitives are in the registry's table, its surface values, the sphere around the body origin that holds it, for a shape of
/// more than <see cref="ShapeMath.MaxPiecesWithoutTree"/> primitives a tree of their bounding boxes in the body's frame, and how far it reaches when it is turned,
/// unless it is a single sphere around the body origin, which reaches equally far every way.
/// </summary>
internal readonly record struct ShapeData(int First, int Count, float Restitution, float Friction, float BoundRadius, BoxTree? Pieces, ShapeExtents? Extents);

/// <summary>The registry's contents at one moment. Registration publishes a new table, so a table a step holds never changes.</summary>
internal sealed class ShapeTable(ShapeData[] shapes, PrimitiveData[] primitives, HullBoxes[] hulls, int shapeCount)
{
    internal static readonly ShapeTable Empty = new([default], [], [new HullBoxes([])], 1);

    /// <summary>Indexed by shape id. Entry 0 is unused, because id 0 is not a shape.</summary>
    internal readonly ShapeData[] Shapes = shapes;

    internal readonly PrimitiveData[] Primitives = primitives;

    /// <summary>Each shape's primitives as rays without a radius want them, by shape id.</summary>
    internal readonly HullBoxes[] Hulls = hulls;

    /// <summary>One past the highest shape id.</summary>
    internal readonly int ShapeCount = shapeCount;

    internal bool Contains(int id) => (uint)(id - 1) < (uint)(ShapeCount - 1);

    internal ReadOnlySpan<PrimitiveData> PrimitivesOf(scoped in ShapeData shape) => Primitives.AsSpan(shape.First, shape.Count);
}

/// <summary>
/// The shapes of one <see cref="PhysicsSpace"/>. A shape is registered once, never changes and is never removed; a body names it by id in its
/// <see cref="ShapeComponent"/>. Register shapes from one thread, while no step call is running.
/// </summary>
public sealed class ShapeRegistry
{
    private ShapeTable _table = ShapeTable.Empty;
    private readonly BoxTreeScratch _scratch = new();

    internal ShapeTable Table => Volatile.Read(ref _table);

    /// <summary>The number of registered shapes. Their ids are 1 to this number.</summary>
    internal int Count => Table.ShapeCount - 1;

    /// <summary>
    /// Registers <paramref name="definition"/> and returns its id, which is 1 for the first shape. Throws <see cref="ArgumentException"/> listing every problem
    /// when the definition has no primitives, a non-finite number, a size that is not greater than zero, a rotation that is not a unit quaternion, a
    /// restitution outside 0 to 1, a negative friction, or a hull with fewer than 4 or more than 64 points or whose points all lie in one plane.
    /// </summary>
    public int Register(ShapeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ReadOnlySpan<Primitive> primitives = definition.Primitives.Span;
        var hulls = new HullData?[primitives.Length];
        List<string> problems = Validate(definition, primitives, hulls);
        if (problems.Count > 0) throw new ArgumentException($"The shape definition is invalid: {string.Join("; ", problems)}.", nameof(definition));

        ShapeTable table = Table;
        var allPrimitives = new PrimitiveData[table.Primitives.Length + primitives.Length];
        table.Primitives.CopyTo(allPrimitives, 0);
        float boundRadius = 0;
        for (int index = 0; index < primitives.Length; index++)
        {
            PrimitiveData data = Convert(primitives[index], hulls[index]);
            allPrimitives[table.Primitives.Length + index] = data;
            boundRadius = MathF.Max(boundRadius, data.Centre.Length() + data.BoundRadius);
        }

        ReadOnlySpan<PrimitiveData> pieces = allPrimitives.AsSpan(table.Primitives.Length);
        bool isBall = pieces.Length == 1 && pieces[0].Kind == PrimitiveKind.Sphere && pieces[0].Centre == Vector3.Zero;
        var shapes = new ShapeData[table.ShapeCount + 1];
        Array.Copy(table.Shapes, shapes, table.ShapeCount);
        shapes[table.ShapeCount] = new ShapeData(table.Primitives.Length, primitives.Length, definition.Restitution, definition.Friction, boundRadius,
            BuildTree(pieces), isBall ? null : new ShapeExtents(pieces));
        HullBoxes[] boxes = [.. table.Hulls, new HullBoxes(pieces)];
        Volatile.Write(ref _table, new ShapeTable(shapes, allPrimitives, boxes, table.ShapeCount + 1));
        return table.ShapeCount;
    }

    /// <summary>The tree of a shape's pieces, in the body's frame, or null when it has few enough to test each.</summary>
    private BoxTree? BuildTree(ReadOnlySpan<PrimitiveData> pieces)
    {
        int count = pieces.Length;
        if (count <= ShapeMath.MaxPiecesWithoutTree) return null;
        var boxes = new Bounds[count];
        for (int index = 0; index < count; index++)
        {
            WorldPrimitive piece = WorldPrimitive.Place(pieces[index], Vector3.Zero, Quaternion.Identity);
            Vector3 extents = piece.Extents(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
            boxes[index] = new Bounds(Double3.Of(piece.Centre - extents), Double3.Of(piece.Centre + extents));
        }

        var tree = new BoxTree(_scratch);
        tree.Build(boxes);
        return tree;
    }

    /// <summary>Lists every problem of the definition, and works out <paramref name="hulls"/>, one for each valid hull or box.</summary>
    private static List<string> Validate(ShapeDefinition definition, ReadOnlySpan<Primitive> primitives, HullData?[] hulls)
    {
        var problems = new List<string>();
        if (primitives.IsEmpty) problems.Add("it has no primitives");
        if (!PhysicsValidation.IsRestitution(definition.Restitution)) problems.Add(Invariant($"restitution {definition.Restitution} is not from 0 to 1"));
        if (!PhysicsValidation.IsNonNegativeFinite(definition.Friction)) problems.Add(Invariant($"friction {definition.Friction} is not a finite number of at least 0"));
        for (int index = 0; index < primitives.Length; index++)
        {
            Primitive primitive = primitives[index];
            string name = Invariant($"primitive {index}");
            bool finiteCentre = PhysicsValidation.IsFinite(primitive.Centre);
            if (!finiteCentre) problems.Add(Invariant($"{name} has a centre that is not finite"));
            float boundRadius = 0;
            bool sizesValid = primitive.Kind switch
            {
                PrimitiveKind.Sphere => CheckSize(problems, name, "radius", primitive.Radius),
                PrimitiveKind.Capsule => CheckSize(problems, name, "radius", primitive.Radius) & CheckSize(problems, name, "half length", primitive.HalfLength),
                PrimitiveKind.Box => CheckSize(problems, name, "half extent X", primitive.HalfExtents.X) & CheckSize(problems, name, "half extent Y", primitive.HalfExtents.Y)
                    & CheckSize(problems, name, "half extent Z", primitive.HalfExtents.Z),
                PrimitiveKind.Hull => CheckPoints(problems, name, primitive.Points.Span),
                _ => false,
            };

            switch (primitive.Kind)
            {
                case PrimitiveKind.Sphere:
                    boundRadius = primitive.Radius;
                    break;
                case PrimitiveKind.Capsule:
                    CheckRotation(problems, name, primitive.Rotation);
                    boundRadius = primitive.HalfLength + primitive.Radius;
                    break;
                case PrimitiveKind.Box:
                    CheckRotation(problems, name, primitive.Rotation);
                    boundRadius = primitive.HalfExtents.Length();
                    if (sizesValid) hulls[index] = HullData.Box(primitive.HalfExtents);
                    break;
                case PrimitiveKind.Hull:
                    if (!sizesValid) break;
                    boundRadius = Farthest(primitive.Points.Span);
                    if (!float.IsFinite(boundRadius)) break;
                    hulls[index] = HullData.Around(primitive.Points.Span);
                    if (hulls[index] is null) problems.Add(Invariant($"{name} is flat: its points all lie in one plane"));
                    break;
                default:
                    problems.Add(Invariant($"{name} has the unknown kind {primitive.Kind}"));
                    break;
            }

            if (sizesValid && !float.IsFinite(boundRadius))
                problems.Add(Invariant($"{name} has a bound radius that is not finite"));
            else if (sizesValid && finiteCentre && !float.IsFinite(primitive.Centre.Length() + boundRadius))
                problems.Add(Invariant($"{name} has a centre plus bound radius that is not finite"));
        }

        return problems;
    }

    private static bool CheckSize(List<string> problems, string name, string what, float value)
    {
        if (float.IsFinite(value) && value > 0) return true;
        problems.Add(Invariant($"{name} has a {what} of {value}, which is not a finite number greater than zero"));
        return false;
    }

    /// <summary>The solid around the points of a hull; null when registration would refuse them.</summary>
    internal static HullData? TryBuild(ReadOnlySpan<Vector3> points) => CheckPoints([], "", points) && float.IsFinite(Farthest(points)) ? HullData.Around(points) : null;

    private static bool CheckPoints(List<string> problems, string name, ReadOnlySpan<Vector3> points)
    {
        int before = problems.Count;
        if (points.Length is < HullData.MinPoints or > HullData.MaxPoints)
            problems.Add(Invariant($"{name} has {points.Length} points, not {HullData.MinPoints} to {HullData.MaxPoints}"));
        for (int point = 0; point < points.Length; point++)
            if (!PhysicsValidation.IsFinite(points[point]))
                problems.Add(Invariant($"{name} has a point {point} that is not finite"));
        return problems.Count == before;
    }

    /// <summary>How far the farthest of <paramref name="points"/> is from the origin, or infinity when the square of that distance is beyond a float.</summary>
    private static float Farthest(ReadOnlySpan<Vector3> points)
    {
        float farthest = 0;
        foreach (Vector3 point in points) farthest = MathF.Max(farthest, point.Length());
        return farthest;
    }

    private static void CheckRotation(List<string> problems, string name, Quaternion rotation)
    {
        if (!PhysicsValidation.IsUnitQuaternion(rotation)) problems.Add(Invariant($"{name} has a rotation that is not a unit quaternion"));
    }

    private static PrimitiveData Convert(in Primitive primitive, HullData? hull)
    {
        if (primitive.Kind == PrimitiveKind.Hull)
        {
            return new PrimitiveData
            {
                Kind = PrimitiveKind.Hull, Centre = hull!.Centre, AxisX = Vector3.UnitX, AxisY = Vector3.UnitY, AxisZ = Vector3.UnitZ, HalfExtents = hull.HalfExtents,
                BoundRadius = hull.BoundRadius, Hull = hull,
            };
        }

        Quaternion rotation = primitive.Kind == PrimitiveKind.Sphere ? Quaternion.Identity : primitive.Rotation;
        return new PrimitiveData
        {
            Kind = primitive.Kind,
            Centre = primitive.Centre,
            AxisX = Vector3.Transform(Vector3.UnitX, rotation),
            AxisY = Vector3.Transform(Vector3.UnitY, rotation),
            AxisZ = Vector3.Transform(Vector3.UnitZ, rotation),
            Radius = primitive.Kind == PrimitiveKind.Box ? 0 : primitive.Radius,
            HalfLength = primitive.Kind == PrimitiveKind.Capsule ? primitive.HalfLength : 0,
            HalfExtents = primitive.Kind == PrimitiveKind.Box ? primitive.HalfExtents : Vector3.Zero,
            BoundRadius = primitive.Kind switch
            {
                PrimitiveKind.Sphere => primitive.Radius,
                PrimitiveKind.Capsule => primitive.HalfLength + primitive.Radius,
                _ => primitive.HalfExtents.Length(),
            },
            Hull = hull,
        };
    }
}
