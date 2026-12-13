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
    public sealed class ForQueryBatches
    {
        [TestMethod]
        [DataRow(JobWeightHint.Tiny, 256)]
        [DataRow(JobWeightHint.Small, 64)]
        [DataRow(JobWeightHint.Medium, 8)]
        [DataRow(JobWeightHint.Large, 256)]
        [DataRow(JobWeightHint.Huge, 1)]
        [DataRow(JobWeightHint.Tiny, 1)]
        public void ForQueryBatches_AnyHintAndBatchSize_DividesTheMinimumRangeIntoBatchesAndKeepsAtLeastOne(JobWeightHint weight, int batchSize) =>
            Assert.AreEqual(Math.Max(1, JobGranularity.For(weight).MinimumRangeLength / batchSize), JobGranularity.ForQueryBatches(weight, batchSize).MinimumRangeLength);

        [TestMethod]
        [DataRow(JobWeightHint.Tiny, 256)]
        [DataRow(JobWeightHint.Medium, 64)]
        [DataRow(JobWeightHint.Huge, 8)]
        [DataRow(JobWeightHint.Huge, 1)]
        public void ForQueryBatches_AnyHintAndBatchSize_PollsNoMoreOftenThanEvery2048Entities(JobWeightHint weight, int batchSize)
        {
            var batches = JobGranularity.ForQueryBatches(weight, batchSize);

            Assert.AreEqual(Math.Max(JobGranularity.MinimumQueryBlockEntities, JobGranularity.For(weight).BlockSize) / batchSize, batches.BlockSize);
            Assert.IsGreaterThanOrEqualTo(2_048, batches.BlockSize * batchSize);
        }

        [TestMethod]
        public void ForQueryBatches_HugeAtBatchSizeOne_LetsEveryEntityBeItsOwnRange() => Assert.AreEqual(1, JobGranularity.ForQueryBatches(JobWeightHint.Huge, 1).MinimumRangeLength);

        [TestMethod]
        [DataRow(0)]
        [DataRow(3)]
        [DataRow(512)]
        [DataRow(-8)]
        public void ForQueryBatches_BatchSizeNotAPowerOfTwoUpTo256_ThrowsArgumentOutOfRange(int batchSize) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JobGranularity.ForQueryBatches(JobWeightHint.Medium, batchSize));
    }
}
