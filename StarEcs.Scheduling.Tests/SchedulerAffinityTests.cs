using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.ComponentModel;
using System.Runtime.InteropServices;
using StarEcs.Scheduling;
using ProductionScheduler = StarEcs.Scheduling.SchedulerEngine;

namespace StarEcs.Tests.Scheduling;

[TestClass]
public sealed class SchedulerAffinityTests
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

        var selected = SchedulerAffinityDetector.SelectPreferred(caches, isAmdProcessor: true);

        Assert.IsTrue(selected.HasValue);
        Assert.AreEqual(96 * Megabyte, selected.Value.CacheSizeInBytes);
        Assert.AreEqual((nuint)0xFFFF0000, selected.Value.ProcessorMask);
        Assert.AreEqual(16, selected.Value.LogicalProcessorCount);
    }

    [TestMethod]
    public void EqualL3DomainsDoNotSelectADirectDomain()
    {
        L3CacheTarget[] caches =
        [
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0x0000FFFF),
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0xFFFF0000),
        ];

        Assert.IsFalse(SchedulerAffinityDetector.SelectPreferred(caches, isAmdProcessor: true).HasValue);
    }

    [TestMethod]
    public void NonAmdProcessorDoesNotSelectADirectDomain()
    {
        L3CacheTarget[] caches =
        [
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0x0000FFFF),
            new(CacheSizeInBytes: 96 * Megabyte, Group: 0, ProcessorMask: 0xFFFF0000),
        ];

        Assert.IsFalse(SchedulerAffinityDetector.SelectPreferred(caches, isAmdProcessor: false).HasValue);
    }

    [TestMethod]
    public void OnePhysicalCoreIsReservedForTheCreatingThread()
    {
        var cache = new L3CacheTarget(CacheSizeInBytes: 96 * Megabyte, Group: 0, ProcessorMask: 0xFF);
        ProcessorCoreTarget[] cores =
        [
            new(Group: 0, ProcessorMask: 0x03),
            new(Group: 0, ProcessorMask: 0x0C),
            new(Group: 0, ProcessorMask: 0x30),
            new(Group: 0, ProcessorMask: 0xC0),
        ];

        var plan = SchedulerAffinityDetector.CreatePlan(cache, cores);

        Assert.IsTrue(plan.HasValue);
        Assert.AreEqual((nuint)0x03, plan.Value.MainThreadTarget.ProcessorMask);
        Assert.AreEqual((nuint)0xFC, plan.Value.DirectWorkerTarget.ProcessorMask);
        Assert.AreEqual(2, plan.Value.MainThreadTarget.LogicalProcessorCount);
        Assert.AreEqual(6, plan.Value.DirectWorkerTarget.LogicalProcessorCount);
    }

    [TestMethod]
    public void Non3dCacheDomainBecomesTheConcurrentWorkerTarget()
    {
        L3CacheTarget[] caches =
        [
            new(CacheSizeInBytes: 32 * Megabyte, Group: 0, ProcessorMask: 0x0000FFFF),
            new(CacheSizeInBytes: 96 * Megabyte, Group: 0, ProcessorMask: 0xFFFF0000),
        ];

        var target = SchedulerAffinityDetector.SelectConcurrentTarget(caches, caches[1]);

        Assert.IsTrue(target.HasValue);
        Assert.AreEqual((ushort)0, target.Value.Group);
        Assert.AreEqual((nuint)0x0000FFFF, target.Value.ProcessorMask);
        Assert.AreEqual(16, target.Value.LogicalProcessorCount);
    }

    [TestMethod]
    public void EachWorkerGetsOneLogicalProcessorFromItsCcd()
    {
        var ccd = new ThreadAffinityTarget(Group: 0, ProcessorMask: 0b10110);

        Assert.AreEqual(
            (nuint)0b00010,
            SchedulerAffinityDetector.SelectLogicalProcessor(ccd, 0).ProcessorMask);
        Assert.AreEqual(
            (nuint)0b00100,
            SchedulerAffinityDetector.SelectLogicalProcessor(ccd, 1).ProcessorMask);
        Assert.AreEqual(
            (nuint)0b10000,
            SchedulerAffinityDetector.SelectLogicalProcessor(ccd, 2).ProcessorMask);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => SchedulerAffinityDetector.SelectLogicalProcessor(ccd, 3));
    }

    [TestMethod]
    public void DirectWorkersAreCappedOnlyWhenA3dCacheDomainIsDetected()
    {
        var requestedWorkerCount = Environment.ProcessorCount;
        var plan = SchedulerAffinityDetector.DetectPlan();
        using var scheduler = new ProductionScheduler(SchedulerThreadingMode.MultiThreaded);

        if (plan is { } restricted)
        {
            Assert.AreEqual(restricted.DirectWorkerTarget.LogicalProcessorCount, scheduler.DirectWorkerCount);
            Assert.IsLessThanOrEqualTo(requestedWorkerCount, scheduler.DirectWorkerCount);
            Assert.AreEqual((nuint)0, restricted.MainThreadTarget.ProcessorMask & restricted.DirectWorkerTarget.ProcessorMask);
        }
        else
        {
            Assert.AreEqual(requestedWorkerCount, scheduler.DirectWorkerCount);
        }
    }

    [TestMethod]
    public void CreatingThreadAffinityIsAppliedAndRestored()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var plan = SchedulerAffinityDetector.DetectPlan();
        var affinityBefore = CurrentThreadAffinity.Read();
        var scheduler = new ProductionScheduler(SchedulerThreadingMode.MultiThreaded);

        try
        {
            if (plan is { } restricted)
            {
                var affinityDuring = CurrentThreadAffinity.Read();
                Assert.AreEqual(restricted.MainThreadTarget.ProcessorMask, affinityDuring.Mask);
                Assert.AreEqual(restricted.MainThreadTarget.Group, affinityDuring.Group);
            }
        }
        finally
        {
            scheduler.Dispose();
        }

        var affinityAfter = CurrentThreadAffinity.Read();
        Assert.AreEqual(affinityBefore.Mask, affinityAfter.Mask);
        Assert.AreEqual(affinityBefore.Group, affinityAfter.Group);
    }
}

/// <summary>Reads the calling thread's processor affinity, which the scheduler only ever sets.</summary>
file static class CurrentThreadAffinity
{
    internal static SchedulerAffinity.WindowsGroupAffinity Read()
    {
        if (!GetThreadGroupAffinity(GetCurrentThread(), out var affinity))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the current thread's processor affinity.");
        }

        return affinity;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadGroupAffinity(nint thread, out SchedulerAffinity.WindowsGroupAffinity groupAffinity);
}
