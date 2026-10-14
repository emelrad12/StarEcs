namespace StarEcs.Physics.Tests.Components;

[TestClass]
public sealed class CollisionFilterTest
{
    private const ulong Ships = 1;
    private const ulong Fighters = 2;
    private const ulong Missiles = 4;

    [TestMethod]
    public void CanInteract_DefaultFilters_ReturnsTrue() => Assert.IsTrue(CollisionFilter.CanInteract(default, default));

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CanInteract_EitherSideIgnoresTheOtherCategory_ReturnsFalse(bool swapped)
    {
        CollisionFilter fighter = new() { Categories = Fighters, IgnoreMask = Ships };
        CollisionFilter ship = new() { Categories = Ships };

        Assert.IsFalse(swapped ? CollisionFilter.CanInteract(ship, fighter) : CollisionFilter.CanInteract(fighter, ship));
    }

    [TestMethod]
    public void CanInteract_IgnoreMaskDisjointFromOtherCategories_ReturnsTrue()
    {
        CollisionFilter fighter = new() { Categories = Fighters, IgnoreMask = Ships };
        CollisionFilter missile = new() { Categories = Missiles, IgnoreMask = Missiles };

        Assert.IsTrue(CollisionFilter.CanInteract(fighter, missile));
    }

    [TestMethod]
    public void CanInteract_UncategorizedFilterAgainstIgnoreEverything_ReturnsTrue()
    {
        CollisionFilter uncategorized = default;
        CollisionFilter ignoresEverything = new() { Categories = Ships, IgnoreMask = ulong.MaxValue };

        Assert.IsTrue(CollisionFilter.CanInteract(uncategorized, ignoresEverything));
    }
}
