using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
public sealed class SchedulerEngineTest
{
    [TestMethod]
    [DataRow(1L, 1, 32, 1, DisplayName = "one index")]
    [DataRow(10L, 25, 32, 1, DisplayName = "fewer indices than one range's minimum")]
    [DataRow(50L, 25, 32, 2, DisplayName = "two ranges' worth")]
    [DataRow(10_000L, 1_000, 32, 10, DisplayName = "fewer ranges than workers")]
    [DataRow(1_000_000L, 25, 32, 32, DisplayName = "capped at the worker count")]
    [DataRow(64L, 1, 32, 32, DisplayName = "one index per range")]
    public void GetInitialRangeCount_LengthAndMinimum_ClampsBetweenOneAndTheWorkerCount(long length, int minimumRangeLength, int workerCount, int expected) =>
        Assert.AreEqual(expected, SchedulerEngine.GetInitialRangeCount(length, minimumRangeLength, workerCount));
}
