using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

[TestClass]
public class BoundsTest
{
    [TestMethod]
    public void OfSphere_CentreAndRadius_ReachesTheRadiusToEverySide()
    {
        Assert.AreEqual(new Bounds(new Double3(-1, 0, 1), new Double3(3, 4, 5)), Bounds.OfSphere(new Double3(1, 2, 3), 2));
    }

    [TestMethod]
    public void OfPath_EndsApartInBothDirections_HoldsTheSphereAtBothEnds()
    {
        var from = new Double3(10, -5, 0);
        var to = new Double3(-10, 5, 0);
        var expected = new Bounds(new Double3(-11, -6, -1), new Double3(11, 6, 1));

        Assert.AreEqual(expected, Bounds.OfPath(from, to, 1));
        Assert.AreEqual(expected, Bounds.OfPath(to, from, 1));
    }
}
