using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class UpdateContractTests
{
    [TestMethod]
    public void Context_distinguishes_missing_values_and_replaces_existing_values()
    {
        var context = new UpdateContext();

        Assert.IsFalse(context.TryGet<int>(out _));
        Assert.ThrowsExactly<KeyNotFoundException>(() => context.Get<int>());

        context.Set(1);
        context.Set(2);
        Assert.AreEqual(2, context.Get<int>());
    }

    [TestMethod]
    public void Context_rejects_null_values()
    {
        var context = new UpdateContext();
        Assert.ThrowsExactly<ArgumentNullException>(() => context.Set<string>(null!));
    }

    [TestMethod]
    public void Context_keys_values_by_exact_type()
    {
        var context = new UpdateContext();
        context.Set<BaseValue>(new DerivedValue());

        Assert.IsFalse(context.TryGet<DerivedValue>(out _));
        Assert.IsInstanceOfType<BaseValue>(context.Get<BaseValue>());
    }

    [TestMethod]
    public void Context_replacement_is_atomic_under_concurrent_writers()
    {
        var context = new UpdateContext();
        Parallel.For(0, 64, value => context.Set(value));

        Assert.IsTrue(context.Get<int>() is >= 0 and < 64);
    }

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
    public void Relation_attributes_are_repeatable_only_on_classes()
    {
        Type[] relationAttributes =
        [
            typeof(IsStageThatUpdatesBeforeAttribute<>),
            typeof(IsStageThatUpdatesInAttribute<>),
            typeof(IsStageThatUpdatesAfterAttribute<>),
        ];

        foreach (Type attributeType in relationAttributes)
        {
            var usage = attributeType.GetCustomAttribute<AttributeUsageAttribute>();
            Assert.IsNotNull(usage);
            Assert.AreEqual(AttributeTargets.Class, usage.ValidOn);
            Assert.IsTrue(usage.AllowMultiple);
        }

        var updatesInUsage = typeof(UpdatesInAttribute<>).GetCustomAttribute<AttributeUsageAttribute>();
        Assert.IsNotNull(updatesInUsage);
        Assert.AreEqual(AttributeTargets.Method, updatesInUsage.ValidOn);
        Assert.IsFalse(updatesInUsage.AllowMultiple);
    }

    private class BaseValue;
    private sealed class DerivedValue : BaseValue;

    [IsStage]
    private sealed class BaseStage;

    [IsStage]
    private sealed class OtherStage;
}
