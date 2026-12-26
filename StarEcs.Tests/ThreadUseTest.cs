using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Gpu;
using StarEcs.Scheduling;
using StarEcs.TestSupport;

namespace StarEcs.Tests;

/// <summary>
/// Enforces that StarEcs runs work only on its own scheduler threads by reading the IL of StarEcs, StarEcs.Gpu and StarEcs.Scheduling: no .NET
/// thread-pool, <see cref="Parallel"/>, task-starting or timer API, and no thread construction except the scheduler's own workers.
/// </summary>
[TestClass]
public sealed class ThreadUseTest
{
    [TestMethod]
    [DataRow(typeof(UpdateRuntime), DisplayName = "StarEcs")]
    [DataRow(typeof(Scheduler), DisplayName = "StarEcs.Scheduling")]
    [DataRow(typeof(Accelerator), DisplayName = "StarEcs.Gpu")]
    public void Assembly_EveryMethodAndField_UsesNoDotNetPoolThreads(Type inAssembly)
    {
        string[] uses = ILUseScanner.FindUses(inAssembly.Assembly)
            .Where(use => ThreadUseRules.IsBanned(use) && !IsSchedulerWorkerThread(use))
            .Select(use => use.ToString())
            .ToArray();

        Assert.IsEmpty(uses, string.Join(Environment.NewLine, uses));
    }

    private static bool IsSchedulerWorkerThread(ILUse use) => use.InType == typeof(SchedulerWorker) && use.Owner == typeof(Thread);
}
