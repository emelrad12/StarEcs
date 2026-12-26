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
}

/// <summary>
/// One sphere, capsule or oriented box in a body's local frame. Build it with <see cref="Sphere"/>, <see cref="Capsule(Vector3, Quaternion, float, float)"/> or
/// <see cref="Box"/>, which leave the fields a kind does not use at zero. A capsule is a segment of <see cref="HalfLength"/> each way along its local Y axis,
/// with <see cref="Radius"/> around it.
/// </summary>
public readonly record struct Primitive(PrimitiveKind Kind, Vector3 Centre, Quaternion Rotation, float Radius, float HalfLength, Vector3 HalfExtents)
{
    /// <summary>A sphere of <paramref name="radius"/> around <paramref name="centre"/>.</summary>
    public static Primitive Sphere(Vector3 centre, float radius) => new(PrimitiveKind.Sphere, centre, Quaternion.Identity, radius, 0, Vector3.Zero);

    /// <summary>
    /// A capsule around <paramref name="centre"/> whose segment runs <paramref name="halfLength"/> each way along its local Y axis, turned by
    /// <paramref name="rotation"/>, with <paramref name="radius"/> around it.
    /// </summary>
    public static Primitive Capsule(Vector3 centre, Quaternion rotation, float halfLength, float radius) => new(PrimitiveKind.Capsule, centre, rotation, radius, halfLength, Vector3.Zero);

    /// <summary>A capsule around the segment from <paramref name="from"/> to <paramref name="to"/>, which must differ.</summary>
    public static Primitive Capsule(Vector3 from, Vector3 to, float radius)
    {
        Vector3 axis = to - from;
        float length = axis.Length();
        Quaternion rotation = length > 0 ? RotationBetween(Vector3.UnitY, axis / length) : Quaternion.Identity;
        return new(PrimitiveKind.Capsule, (from + to) * 0.5f, rotation, radius, length * 0.5f, Vector3.Zero);
    }

    /// <summary>A box around <paramref name="centre"/> reaching <paramref name="halfExtents"/> each way along its local axes, turned by <paramref name="rotation"/>.</summary>
    public static Primitive Box(Vector3 centre, Quaternion rotation, Vector3 halfExtents) => new(PrimitiveKind.Box, centre, rotation, 0, 0, halfExtents);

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

    /// <summary>The primitive's local axes in the body frame. A capsule's segment runs along <see cref="AxisY"/>.</summary>
    public Vector3 AxisX, AxisY, AxisZ;

    public float Radius;
    public float HalfLength;
    public Vector3 HalfExtents;

    /// <summary>The radius of the sphere around <see cref="Centre"/> that holds the primitive.</summary>
    public float BoundRadius;
}

/// <summary>A registered shape: where its primitives are in the registry's table, its surface values, and the sphere around the body origin that holds it.</summary>
internal readonly record struct ShapeData(int First, int Count, float Restitution, float Friction, float BoundRadius);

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

    internal ReadOnlySpan<PrimitiveData> PrimitivesOf(in ShapeData shape) => Primitives.AsSpan(shape.First, shape.Count);
}

/// <summary>
/// The shapes of one <see cref="PhysicsSpace"/>. A shape is registered once, never changes and is never removed; a body names it by id in its
/// <see cref="ShapeComponent"/>. Register shapes from one thread, while no step call is running.
/// </summary>
public sealed class ShapeRegistry
{
    private ShapeTable _table = ShapeTable.Empty;

    internal ShapeTable Table => Volatile.Read(ref _table);

    /// <summary>The number of registered shapes. Their ids are 1 to this number.</summary>
    internal int Count => Table.ShapeCount - 1;

    /// <summary>
    /// Registers <paramref name="definition"/> and returns its id, which is 1 for the first shape. Throws <see cref="ArgumentException"/> listing every problem
    /// when the definition has no primitives, a non-finite number, a size that is not greater than zero, a rotation that is not a unit quaternion, a
    /// restitution outside 0 to 1, or a negative friction.
    /// </summary>
    public int Register(ShapeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ReadOnlySpan<Primitive> primitives = definition.Primitives.Span;
        List<string> problems = Validate(definition, primitives);
        if (problems.Count > 0) throw new ArgumentException($"The shape definition is invalid: {string.Join("; ", problems)}.", nameof(definition));

        ShapeTable table = Table;
        var allPrimitives = new PrimitiveData[table.Primitives.Length + primitives.Length];
        table.Primitives.CopyTo(allPrimitives, 0);
        float boundRadius = 0;
        for (int index = 0; index < primitives.Length; index++)
        {
            PrimitiveData data = Convert(primitives[index]);
            allPrimitives[table.Primitives.Length + index] = data;
            boundRadius = MathF.Max(boundRadius, data.Centre.Length() + data.BoundRadius);
        }

        var shapes = new ShapeData[table.ShapeCount + 1];
        Array.Copy(table.Shapes, shapes, table.ShapeCount);
        shapes[table.ShapeCount] = new ShapeData(table.Primitives.Length, primitives.Length, definition.Restitution, definition.Friction, boundRadius);
        HullBoxes[] hulls = [.. table.Hulls, new HullBoxes(allPrimitives.AsSpan(table.Primitives.Length))];
        Volatile.Write(ref _table, new ShapeTable(shapes, allPrimitives, hulls, table.ShapeCount + 1));
        return table.ShapeCount;
    }

    private static List<string> Validate(ShapeDefinition definition, ReadOnlySpan<Primitive> primitives)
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

    private static void CheckRotation(List<string> problems, string name, Quaternion rotation)
    {
        if (!PhysicsValidation.IsUnitQuaternion(rotation)) problems.Add(Invariant($"{name} has a rotation that is not a unit quaternion"));
    }

    private static PrimitiveData Convert(in Primitive primitive)
    {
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
        };
    }
}
