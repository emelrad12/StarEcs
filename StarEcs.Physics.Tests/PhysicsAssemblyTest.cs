using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Physics.Tests;

/// <summary>What the StarEcs.Physics assembly depends on. Its zero-warning build is enforced by the project itself.</summary>
[TestClass]
public class PhysicsAssemblyTest
{
    [TestMethod]
    public void GetReferencedAssemblies_PhysicsAssembly_NamesOnlyStarEcsAndTheRuntime()
    {
        string[] others = typeof(PhysicsSpace).Assembly.GetReferencedAssemblies()
            .Select(name => name.Name!)
            .Where(name => name is not ("StarEcs" or "StarEcs.Gpu" or "StarEcs.Scheduling" or "System.Runtime" or "netstandard") && !name.StartsWith("System.", StringComparison.Ordinal))
            .ToArray();

        Assert.IsEmpty(others, string.Join(", ", others));
    }

    /// <summary>All parallel work goes through StarEcs queries and the scheduler.</summary>
    [TestMethod]
    public void FindUses_PhysicsAssembly_UsesNoDotNetPoolThreads()
    {
        string[] uses = ILUseScanner.FindUses(typeof(PhysicsSpace).Assembly).Where(ThreadUseRules.IsBanned).Select(use => use.ToString()).ToArray();

        Assert.IsEmpty(uses, string.Join(Environment.NewLine, uses));
    }
}
