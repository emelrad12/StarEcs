using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class UpdatesRulesTest
{
    [TestMethod]
    public void Rules_snapshot_the_requested_base_stages()
    {
        Type[] stages = [typeof(BaseStage)];
        var rules = new UpdatesRules(stages);
        stages[0] = typeof(OtherStage);

        CollectionAssert.AreEqual(new[] { typeof(BaseStage) }, rules.BaseStages.ToArray());
    }

    [TestMethod]
    public void Rules_reject_duplicate_base_stages()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new UpdatesRules(typeof(BaseStage), typeof(BaseStage)));
    }

    [TestMethod]
    public void UpdatesRules_SameBaseStageConstructedTwice_ReusesProfilerNameInsteadOfConsumingNewSlot()
    {
        var first = new UpdatesRules(typeof(BaseStage));
        var second = new UpdatesRules(typeof(BaseStage));

        Assert.AreEqual(first.ProfilerName, second.ProfilerName);
    }

    [IsStage]
    private sealed class BaseStage;

    [IsStage]
    private sealed class OtherStage;
}
