using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public class JobSplitTest
{
    [TestClass]
    public sealed class Runtime
    {
        [TestMethod]
        [DataRow(JobWeightHint.Tiny, 500L)]
        [DataRow(JobWeightHint.Small, 8_000L)]
        [DataRow(JobWeightHint.Medium, 60_000L)]
        [DataRow(JobWeightHint.Large, 600_000L)]
        [DataRow(JobWeightHint.Huge, 5_000_000L)]
        public void Runtime_EachWeight_IsTheExpectedRuntimeInTheTable(JobWeightHint weight, long nanoseconds) => Assert.AreEqual(nanoseconds, JobSplit.Runtime(weight));

        [TestMethod]
        public void Runtime_UndefinedWeight_ThrowsArgumentOutOfRange() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JobSplit.Runtime((JobWeightHint)42));
    }

    [TestClass]
    public sealed class GetRangeCount
    {
        [TestMethod]
        [DataRow(500L, 1_000L, 33, 1, DisplayName = "Tiny runs inline")]
        [DataRow(8_000L, 1_000L, 33, 5, DisplayName = "Small")]
        [DataRow(60_000L, 1_000L, 33, 14, DisplayName = "Medium")]
        [DataRow(600_000L, 1_000L, 33, 33, DisplayName = "Large is capped at the threads")]
        [DataRow(5_000_000L, 1_000L, 32, 32, DisplayName = "Huge from a worker is capped at the workers")]
        [DataRow(5_000_000L, 25L, 33, 25, DisplayName = "capped at the indices")]
        [DataRow(5_000_000L, 1_000L, 1, 1, DisplayName = "one thread")]
        [DataRow(675L, 1_000L, 33, 2, DisplayName = "two ranges from 2.25 h")]
        [DataRow(674L, 1_000L, 33, 1, DisplayName = "one range below 2.25 h")]
        public void GetRangeCount_RuntimeLengthAndThreads_IsTheRoundedSquareRootOfTheRuntimeInHandoffsClamped(long nanoseconds, long length, int threads, int expected) =>
            Assert.AreEqual(expected, JobSplit.GetRangeCount(length, nanoseconds, threads));

        [TestMethod]
        [DataRow(0L)]
        [DataRow(-1L)]
        public void GetRangeCount_RuntimeNotPositive_ThrowsArgumentOutOfRange(long nanoseconds) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JobSplit.GetRangeCount(10, nanoseconds, 4));
    }

    [TestClass]
    public sealed class GetStealPollInterval
    {
        [TestMethod]
        [DataRow(1_000L, 1_000_000L, 1, DisplayName = "one microsecond per index polls after every index")]
        [DataRow(1_000_000L, 1_000_000L, 1_000, DisplayName = "one nanosecond per index polls every thousand")]
        [DataRow(10L, 5_000_000L, 1, DisplayName = "never below one")]
        [DataRow(int.MaxValue, 1L, int.MaxValue, DisplayName = "capped at the largest int")]
        public void GetStealPollInterval_RuntimePerIndex_PollsAboutEveryMicrosecondOfWork(long length, long nanoseconds, int expected) =>
            Assert.AreEqual(expected, JobSplit.GetStealPollInterval(length, nanoseconds));
    }
}
