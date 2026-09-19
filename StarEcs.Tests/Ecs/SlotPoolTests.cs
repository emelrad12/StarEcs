using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Jobs;

[TestClass]
public sealed class SlotPoolTests
{
    private struct GrowthValue
    {
        internal int Value;
    }

    private struct ReuseValue;

    [TestMethod]
    public void Returned_storage_slot_is_reused()
    {
        var first = SlotPool<ReuseValue>.Rent();
        SlotPool<ReuseValue>.Return(first);
        var second = SlotPool<ReuseValue>.Rent();
        try
        {
            Assert.AreEqual(first, second);
        }
        finally
        {
            SlotPool<ReuseValue>.Return(second);
        }
    }

    [TestMethod]
    public void Growth_preserves_live_record_references()
    {
        var rented = new List<int>();
        try
        {
            var first = SlotPool<GrowthValue>.Rent();
            rented.Add(first);
            ref var value = ref SlotPool<GrowthValue>.Get(first);
            value.Value = 123;
            for (var index = 0; index < 1_024; index++)
            {
                rented.Add(SlotPool<GrowthValue>.Rent());
            }

            Assert.AreEqual(123, value.Value);
            value.Value = 456;
            Assert.AreEqual(456, SlotPool<GrowthValue>.Get(first).Value);
        }
        finally
        {
            foreach (var index in rented)
            {
                SlotPool<GrowthValue>.Return(index);
            }
        }
    }
}
