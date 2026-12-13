using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public class JobGranularityTest
{
    [TestClass]
    public sealed class For
    {
        [TestMethod]
        public void For_EachHeavierHint_HasNoLargerBlocksOrRanges()
        {
            var hints = Enum.GetValues<JobWeightHint>();
            for (var index = 1; index < hints.Length; index++)
            {
                var lighter = JobGranularity.For(hints[index - 1]);
                var heavier = JobGranularity.For(hints[index]);
                Assert.IsLessThanOrEqualTo(lighter.BlockSize, heavier.BlockSize, $"{hints[index]} blocks.");
                Assert.IsLessThanOrEqualTo(lighter.MinimumRangeLength, heavier.MinimumRangeLength, $"{hints[index]} ranges.");
                Assert.IsGreaterThan(0, heavier.BlockSize);
                Assert.IsGreaterThan(0, heavier.MinimumRangeLength);
            }
        }

        [TestMethod]
        public void For_UndefinedHint_ThrowsArgumentOutOfRange() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JobGranularity.For((JobWeightHint)42));
    }

    [TestClass]
    public sealed class ForQueryWords
    {
        [TestMethod]
        [DataRow(JobWeightHint.Tiny)]
        [DataRow(JobWeightHint.Small)]
        [DataRow(JobWeightHint.Medium)]
        [DataRow(JobWeightHint.Large)]
        [DataRow(JobWeightHint.Huge)]
        public void ForQueryWords_AnyHint_DividesTheMinimumRangeIntoWordsAndKeepsAtLeastOne(JobWeightHint weight) =>
            Assert.AreEqual(Math.Max(1, JobGranularity.For(weight).MinimumRangeLength / 64), JobGranularity.ForQueryWords(weight).MinimumRangeLength);

        [TestMethod]
        [DataRow(JobWeightHint.Tiny)]
        [DataRow(JobWeightHint.Small)]
        [DataRow(JobWeightHint.Medium)]
        [DataRow(JobWeightHint.Large)]
        [DataRow(JobWeightHint.Huge)]
        public void ForQueryWords_AnyHint_PollsNoMoreOftenThanEvery32Words(JobWeightHint weight)
        {
            var words = JobGranularity.ForQueryWords(weight);

            Assert.AreEqual(Math.Max(JobGranularity.MinimumQueryBlockWords, JobGranularity.For(weight).BlockSize / 64), words.BlockSize);
            Assert.IsGreaterThanOrEqualTo(32, words.BlockSize);
        }
    }
}
