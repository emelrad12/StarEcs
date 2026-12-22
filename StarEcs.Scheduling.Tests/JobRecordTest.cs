using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
public class JobRecordTest
{
    /// <summary>Every scheduled job rents a record, so making it bigger is a design decision, not a side effect of adding a field.</summary>
    [TestMethod]
    public void SizeOf_JobRecord_Is40Bytes() => Assert.AreEqual(40, Unsafe.SizeOf<JobRecord>());
}
