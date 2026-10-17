using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class StageCatalogTests
{
    [TestMethod]
    public void Base_activation_recursively_includes_before_in_and_after_stages()
    {
        StageCatalog catalog = StageCatalog.Create([typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage), typeof(AfterBeforeStage)]);
        StagePlan plan = catalog.Compile(new UpdatesRules(typeof(BaseStage)));

        CollectionAssert.AreEquivalent(
            new[] { typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage), typeof(AfterBeforeStage) },
            plan.StageTypes);
    }

    [TestMethod]
    public void Join_waiting_for_an_unrequested_base_is_rejected()
    {
        StageCatalog catalog = StageCatalog.Create([typeof(BaseA), typeof(BaseB), typeof(Join)]);
        Assert.ThrowsExactly<InvalidOperationException>(() => catalog.Compile(new UpdatesRules(typeof(BaseA))));
    }

    [TestMethod]
    public void Relation_cycle_is_rejected_during_catalog_construction()
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            StageCatalog.Create([typeof(BaseStage), typeof(CycleA), typeof(CycleB)]));
        StringAssert.Contains(failure.Message, nameof(CycleA));
        StringAssert.Contains(failure.Message, nameof(CycleB));
    }

    [TestMethod]
    public void Create_RelationNamingTwoStages_WaitsForBoth()
    {
        StageCatalog catalog = StageCatalog.Create([typeof(BaseA), typeof(BaseB), typeof(ListJoin)]);

        Assert.ThrowsExactly<InvalidOperationException>(() => catalog.Compile(new UpdatesRules(typeof(BaseA))));
        CollectionAssert.Contains(catalog.Compile(new UpdatesRules(typeof(BaseA), typeof(BaseB))).StageTypes.ToArray(), typeof(ListJoin));
    }

    [TestMethod]
    [DataRow(typeof(EmptyRelationStage), DisplayName = "empty list")]
    [DataRow(typeof(NullRelationListStage), DisplayName = "null list")]
    [DataRow(typeof(NullRelationEntryStage), DisplayName = "null entry")]
    [DataRow(typeof(RepeatedRelationEntryStage), DisplayName = "repeated entry")]
    public void Create_InvalidRelationList_ThrowsNamingTheStage(Type stage)
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => StageCatalog.Create([typeof(BaseStage), stage]));
        StringAssert.Contains(failure.Message, stage.Name);
    }

    [TestMethod]
    public void Stage_with_instance_data_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => StageCatalog.Create([typeof(StatefulStage)]));
    }

    [TestMethod]
    public void Stage_with_inherited_instance_data_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => StageCatalog.Create([typeof(InheritedStateStage)]));
    }

    [IsStage] private sealed class BaseStage;
    [IsStageThatUpdatesBefore(typeof(BaseStage))] private sealed class BeforeStage;
    [IsStageThatUpdatesIn(typeof(BaseStage))] private sealed class InStage;
    [IsStageThatUpdatesAfter(typeof(BaseStage))] private sealed class AfterStage;
    [IsStageThatUpdatesAfter(typeof(BeforeStage))] private sealed class AfterBeforeStage;
    [IsStage] private sealed class BaseA;
    [IsStage] private sealed class BaseB;
    [IsStageThatUpdatesAfter(typeof(BaseA))]
    [IsStageThatUpdatesAfter(typeof(BaseB))]
    private sealed class Join;
    [IsStageThatUpdatesAfter(typeof(BaseA), typeof(BaseB))] private sealed class ListJoin;
    [IsStageThatUpdatesAfter] private sealed class EmptyRelationStage;
    [IsStageThatUpdatesAfter(null!)] private sealed class NullRelationListStage;
    [IsStageThatUpdatesAfter(typeof(BaseStage), null!)] private sealed class NullRelationEntryStage;
    [IsStageThatUpdatesAfter(typeof(BaseStage), typeof(BaseStage))] private sealed class RepeatedRelationEntryStage;
    [IsStageThatUpdatesAfter(typeof(CycleB))] private sealed class CycleA;
    [IsStageThatUpdatesAfter(typeof(CycleA))] private sealed class CycleB;
    [IsStage] private sealed class StatefulStage { public int Value = 1; }
    private class StatefulParent { public int Value = 1; }
    [IsStage] private sealed class InheritedStateStage : StatefulParent;
}
