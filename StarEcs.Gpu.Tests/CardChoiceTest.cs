using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Gpu.Tests;

[TestClass]
public class CardChoiceTest
{
    private const ulong Gigabyte = 1ul << 30;

    private static readonly CardFacts Integrated = new(Usable: true, Separate: false, 32 * Gigabyte);
    private static readonly CardFacts Small = new(Usable: true, Separate: true, 8 * Gigabyte);
    private static readonly CardFacts Big = new(Usable: true, Separate: true, 24 * Gigabyte);
    private static readonly CardFacts Old = new(Usable: false, Separate: true, 48 * Gigabyte);

    [TestMethod]
    public void Best_SeparateCardAndOneInTheProcessorWithMoreMemory_TakesTheSeparateOne()
    {
        Assert.AreEqual(1, CardChoice.Best([Integrated, Small]));
        Assert.AreEqual(0, CardChoice.Best([Small, Integrated]));
    }

    [TestMethod]
    public void Best_SeveralSeparateCards_TakesTheOneWithTheMostMemory()
    {
        Assert.AreEqual(1, CardChoice.Best([Small, Big, Small]));
        Assert.AreEqual(0, CardChoice.Best([Big, Big]), "the first of equal ones");
    }

    [TestMethod]
    public void Best_CardThatCannotTraceRays_IsPassedOver()
    {
        Assert.AreEqual(1, CardChoice.Best([Old, Integrated]));
        Assert.AreEqual(-1, CardChoice.Best([Old]));
        Assert.AreEqual(-1, CardChoice.Best([]));
    }
}
