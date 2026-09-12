using StarEcs.StarSchedulerVariants.DirectThread;

namespace StarEcs.Tests.StarSchedulerVariants;

[TestClass]
public sealed class DirectThreadAffinityTests
{
    private const uint Megabyte = 1_024 * 1_024;

    [TestMethod]
    public void LargerAsymmetricAmdL3DomainIsSelected()
    {
        L3CacheTarget[] caches =
        [
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0x0000FFFF),
            new(CacheSizeInBytes: 96 * Megabyte, Group: 0, ProcessorMask: 0xFFFF0000),
        ];

        var selected = DirectThreadAffinityDetector.SelectPreferred(caches, isAmdProcessor: true);

        Assert.IsTrue(selected.HasValue);
        Assert.AreEqual(96 * Megabyte, selected.Value.CacheSizeInBytes);
        Assert.AreEqual((nuint)0xFFFF0000, selected.Value.ProcessorMask);
        Assert.AreEqual(16, selected.Value.LogicalProcessorCount);
    }

    [TestMethod]
    public void EqualL3DomainsFallBackToAllProcessors()
    {
        L3CacheTarget[] caches =
        [
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0x0000FFFF),
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0xFFFF0000),
        ];

        var selected = DirectThreadAffinityDetector.SelectPreferred(caches, isAmdProcessor: true);

        Assert.IsFalse(selected.HasValue);
    }

    [TestMethod]
    public void NonAmdProcessorFallsBackToAllProcessors()
    {
        L3CacheTarget[] caches =
        [
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0x0000FFFF),
            new(CacheSizeInBytes: 96 * Megabyte, Group: 0, ProcessorMask: 0xFFFF0000),
        ];

        var selected = DirectThreadAffinityDetector.SelectPreferred(caches, isAmdProcessor: false);

        Assert.IsFalse(selected.HasValue);
    }

    [TestMethod]
    public void DirectSchedulerCapsWorkersOnlyWhenA3dCacheDomainIsDetected()
    {
        var requestedWorkerCount = Environment.ProcessorCount;
        using var scheduler = new DirectThreadScheduler(requestedWorkerCount);

        if (scheduler.Is3dCacheRestricted)
        {
            Assert.AreEqual(scheduler.AffinityLogicalProcessorCount, scheduler.WorkerCount);
            Assert.IsLessThanOrEqualTo(requestedWorkerCount, scheduler.WorkerCount);
        }
        else
        {
            Assert.AreEqual(requestedWorkerCount, scheduler.WorkerCount);
        }
    }

    [TestMethod]
    public void MainThreadAffinityIsAppliedAndRestored()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var affinityBefore = DirectThreadAffinity.GetCurrentThreadAffinity();
        var scheduler = new DirectThreadScheduler(Environment.ProcessorCount);

        try
        {
            if (scheduler.Is3dCacheRestricted)
            {
                var affinityDuring = DirectThreadAffinity.GetCurrentThreadAffinity();
                Assert.AreEqual(scheduler.AffinityProcessorMask, affinityDuring.Mask);
                Assert.AreEqual(scheduler.AffinityProcessorGroup, affinityDuring.Group);
            }
        }
        finally
        {
            scheduler.Dispose();
        }

        var affinityAfter = DirectThreadAffinity.GetCurrentThreadAffinity();
        Assert.AreEqual(affinityBefore.Mask, affinityAfter.Mask);
        Assert.AreEqual(affinityBefore.Group, affinityAfter.Group);
    }
}
