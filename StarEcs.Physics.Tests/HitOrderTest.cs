using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Which hit a ray or particle search keeps, whatever order the index visits its items in (physics spec D19).</summary>
[TestClass]
public class HitOrderTest
{
    private static SweepHit Hit(float time, float depth = 0) => new() { Time = time, Depth = depth };

    [TestClass]
    public class IsBetter
    {
        [TestMethod]
        public void IsBetter_Earlier_WinsWhateverItsEntry()
        {
            Assert.IsTrue(HitOrder.IsBetter(Hit(0.2f), 9, Hit(0.3f), 1));
            Assert.IsFalse(HitOrder.IsBetter(Hit(0.3f), 1, Hit(0.2f), 9));
        }

        [TestMethod]
        public void IsBetter_SameTimeDeeper_Wins()
        {
            Assert.IsTrue(HitOrder.IsBetter(Hit(0, 0.5f), 9, Hit(0, 0.1f), 1));
            Assert.IsFalse(HitOrder.IsBetter(Hit(0, 0.1f), 1, Hit(0, 0.5f), 9));
        }

        [TestMethod]
        public void IsBetter_SameTimeAndDepth_LowerEntryWins()
        {
            Assert.IsTrue(HitOrder.IsBetter(Hit(0.4f), 2, Hit(0.4f), 7));
            Assert.IsFalse(HitOrder.IsBetter(Hit(0.4f), 7, Hit(0.4f), 2));
        }

        [TestMethod]
        public void IsBetter_SameHit_IsNotBetterThanItself() => Assert.IsFalse(HitOrder.IsBetter(Hit(0.4f), 3, Hit(0.4f), 3));

        [TestMethod]
        public void IsBetter_AnyVisitingOrder_KeepsTheSameHit()
        {
            (SweepHit Hit, int Entry)[] candidates = [(Hit(0.5f), 4), (Hit(0.3f), 8), (Hit(0.3f), 2), (Hit(0.3f, 0), 5), (Hit(0.7f), 0)];
            var random = new Random(1);
            for (int trial = 0; trial < 50; trial++)
            {
                (SweepHit Hit, int Entry)[] order = [.. candidates.OrderBy(_ => random.Next())];
                (SweepHit Hit, int Entry) best = order[0];
                foreach ((SweepHit Hit, int Entry) candidate in order.Skip(1))
                {
                    if (HitOrder.IsBetter(candidate.Hit, candidate.Entry, best.Hit, best.Entry)) best = candidate;
                }

                Assert.AreEqual(2, best.Entry, $"trial {trial}");
            }
        }
    }
}
