namespace StarEcs.Physics.Tests.Solver;

[TestClass]
public sealed class GraphColoringTest
{
    private readonly GraphColoring _coloring = new();

    private void Assign(bool[] isStatic, params (int A, int B)[] constraints) =>
        _coloring.Assign(constraints.Select(constraint => new ConstraintBodies(constraint.A, constraint.B)).ToArray(), isStatic);

    private int ColorOf(int constraint)
    {
        for (var color = 0; color < GraphColoring.MaxColors; color++)
        {
            if (_coloring.GetColor(color).Contains(constraint))
            {
                return color;
            }
        }

        return _coloring.Overflow.Contains(constraint) ? -1 : throw new AssertFailedException($"Constraint {constraint} was not assigned.");
    }

    [TestMethod]
    public void Assign_ConstraintsSharingDynamicBody_GetDifferentColors()
    {
        Assign([false, false, false], (0, 1), (1, 2), (0, 2));

        CollectionAssert.AllItemsAreUnique(new[] { ColorOf(0), ColorOf(1), ColorOf(2) });
        Assert.IsTrue(_coloring.Overflow.IsEmpty);
    }

    [TestMethod]
    public void Assign_ConstraintsSharingOnlyStaticBody_MayShareColor()
    {
        Assign([true, false, false, false], (0, 1), (0, 2), (0, 3));

        Assert.AreEqual(0, ColorOf(0));
        Assert.AreEqual(0, ColorOf(1));
        Assert.AreEqual(0, ColorOf(2));
    }

    [TestMethod]
    public void Assign_MoreConflictsThanColors_OverflowsInsteadOfConflicting()
    {
        var spokes = GraphColoring.MaxColors + 3;
        var isStatic = new bool[spokes + 1];
        Assign(isStatic, Enumerable.Range(1, spokes).Select(body => (0, body)).ToArray());

        Assert.AreEqual(3, _coloring.Overflow.Length);
        for (var color = 0; color < GraphColoring.MaxColors; color++)
        {
            Assert.AreEqual(1, _coloring.GetColor(color).Length, "Two constraints in one color share the hub body.");
        }
    }

    [TestMethod]
    public void Assign_NoConstraints_ReturnsNoColors()
    {
        Assign([]);

        for (var color = 0; color < GraphColoring.MaxColors; color++)
        {
            Assert.IsTrue(_coloring.GetColor(color).IsEmpty);
        }

        Assert.IsTrue(_coloring.Overflow.IsEmpty);
    }
}
