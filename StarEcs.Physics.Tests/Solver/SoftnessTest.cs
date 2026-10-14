namespace StarEcs.Physics.Tests.Solver;

[TestClass]
public sealed class SoftnessTest
{
    [TestMethod]
    public void Create_PositiveHertz_ProducesBoundedCoefficients()
    {
        Softness softness = Softness.Create(30, 10, 1 / 240f);

        Assert.IsGreaterThan(0f, softness.BiasRate);
        Assert.IsGreaterThan(0f, softness.MassScale);
        Assert.IsLessThan(1f, softness.MassScale);
        Assert.IsGreaterThan(0f, softness.ImpulseScale);
        Assert.IsLessThan(1f, softness.ImpulseScale);
        Assert.AreEqual(1f, softness.MassScale + softness.ImpulseScale, 1e-5f);
    }

    [TestMethod]
    public void Create_ZeroHertz_IsRigid() => Assert.AreEqual(new Softness(0, 1, 0), Softness.Create(0, 10, 1 / 240f));
}
