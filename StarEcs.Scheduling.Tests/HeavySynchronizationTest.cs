using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Scheduling.Tests;

/// <summary>
/// Enforces the ban on heavy synchronization (lock-free job completion spec C12) by reading the IL of every method in the scheduling assembly with
/// <see cref="ILUseScanner"/>: no method may
/// call into, construct or load a member of a banned type, and no field or local may have one. A <c>lock</c> statement compiles to <see cref="Monitor"/> or
/// <see cref="Lock"/> calls, so it is caught too.
/// </summary>
[TestClass]
public sealed class HeavySynchronizationTest
{
    private static readonly Type[] BannedTypes =
    [
        typeof(Monitor),
        typeof(Lock),
        typeof(Lock.Scope),
        typeof(Mutex),
        typeof(Semaphore),
        typeof(SemaphoreSlim),
        typeof(ReaderWriterLock),
        typeof(ReaderWriterLockSlim),
        typeof(SpinLock),
    ];

    [TestMethod]
    public void SchedulingAssembly_EveryMethodAndField_UsesNoHeavySynchronization()
    {
        var uses = ILUseScanner.FindUses(typeof(Scheduler).Assembly).Where(static use => BannedTypes.Contains(use.Owner)).Select(static use => use.ToString()).ToArray();

        Assert.IsEmpty(uses, string.Join(Environment.NewLine, uses));
    }
}
