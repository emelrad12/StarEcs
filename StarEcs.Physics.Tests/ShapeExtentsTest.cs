using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

[TestClass]
public class ShapeExtentsTest
{
    private readonly ShapeRegistry _shapes = new();

    [TestMethod]
    [DataRow(1)]
    [DataRow(7)]
    [DataRow(8)]
    [DataRow(9)]
    [DataRow(30)]
    public void Of_RandomPiecesAndTurn_ReachesAsFarAsTheFarthestPiece(int count)
    {
        var random = new Random(count);
        for (int round = 0; round < 50; round++)
        {
            ShapeData shape = Register(Enumerable.Range(0, count).Select(piece => Piece(random, (round + piece) % 4)));
            Quaternion turn = TestHulls.Turn(random);
            Vector3 expectedLow = new(float.PositiveInfinity), expectedHigh = new(float.NegativeInfinity);
            foreach (PrimitiveData piece in _shapes.Table.PrimitivesOf(shape))
            {
                WorldPrimitive placed = WorldPrimitive.Place(piece, Vector3.Zero, turn);
                Vector3 extents = placed.Extents(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
                (expectedLow, expectedHigh) = (Vector3.Min(expectedLow, placed.Centre - extents), Vector3.Max(expectedHigh, placed.Centre + extents));
            }

            (Vector3 low, Vector3 high) = shape.Extents!.Of(turn);

            TestPrimitives.AreNear(expectedLow, low, 1e-4f, $"round {round}: low");
            TestPrimitives.AreNear(expectedHigh, high, 1e-4f, $"round {round}: high");
        }
    }

    [TestMethod]
    public void Of_LongBoxTurnedAQuarter_ReachesAlongTheOtherAxis()
    {
        ShapeData shape = Register([Primitive.Box(new Vector3(5, 0, 0), Quaternion.Identity, new Vector3(10, 1, 2))]);

        (Vector3 low, Vector3 high) = shape.Extents!.Of(TestPrimitives.About(Vector3.UnitZ, 90));

        TestPrimitives.AreNear(new Vector3(-1, -5, -2), low, 1e-4f, "low");
        TestPrimitives.AreNear(new Vector3(1, 15, 2), high, 1e-4f, "high");
    }

    [TestMethod]
    public void Register_SphereAroundTheBodyOrigin_HasNoExtentsOfItsOwn()
    {
        Assert.IsNull(Register([Primitive.Sphere(Vector3.Zero, 3)]).Extents, "around the origin");
        Assert.IsNotNull(Register([Primitive.Sphere(Vector3.UnitX, 3)]).Extents, "beside the origin");
    }

    private ShapeData Register(IEnumerable<Primitive> pieces)
    {
        int id = _shapes.Register(new ShapeDefinition(pieces.ToArray(), 0, 0));
        return _shapes.Table.Shapes[id];
    }

    private static Primitive Piece(Random random, int kind)
    {
        Vector3 centre = TestHulls.Direction(random) * (20 * (float)random.NextDouble());
        Vector3 size = new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble()) * 4 + new Vector3(0.5f);
        Vector3 along = TestHulls.Direction(random) * size.X;
        return kind switch
        {
            0 => Primitive.Sphere(centre, size.X),
            1 => Primitive.Capsule(centre - along, centre + along, size.Y),
            2 => Primitive.Box(centre, TestHulls.Turn(random), size),
            _ => TestHulls.BoxHull(centre, size),
        };
    }
}
