using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class UpdateContextTest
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

    private class BaseValue;
    private sealed class DerivedValue : BaseValue;
}
