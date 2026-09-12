using StarEcs.StarSchedulerInternals;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
public sealed class WorkerIdleBackoffTests
{
    [TestMethod]
    public void WorkerSpinsForOneMillisecondBeforeSleepingForTen()
    {
        var backoff = new WorkerIdleBackoff(timestampFrequency: 1_000_000);

        backoff.Begin(timestamp: 10_000);

        Assert.IsFalse(backoff.ShouldSleep(timestamp: 10_999));
        Assert.IsTrue(backoff.ShouldSleep(timestamp: 11_000));
        Assert.AreEqual(10, WorkerIdleBackoff.SleepMilliseconds);
    }

    [TestMethod]
    public void ResetStartsANewBusyWaitWindow()
    {
        var backoff = new WorkerIdleBackoff(timestampFrequency: 1_000_000);
        backoff.Begin(timestamp: 10_000);
        Assert.IsTrue(backoff.ShouldSleep(timestamp: 11_000));

        backoff.Begin(timestamp: 20_000);

        Assert.IsFalse(backoff.ShouldSleep(timestamp: 20_999));
    }
}
