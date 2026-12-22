using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
public sealed class JobNamesTest
{
    [TestMethod]
    public void Resolve_JobWithJobNameAttribute_ReturnsTheAttributeName() => Assert.AreEqual("Manager.Method", JobNames.Resolve(typeof(NamedJob)));

    [TestMethod]
    public void Resolve_GenericJobWithoutAttribute_ReturnsTheTypeNameWithoutArity() => Assert.AreEqual("GenericJob", JobNames.Resolve(typeof(GenericJob<int>)));

    [TestMethod]
    public void Resolve_AdapterJob_ReturnsTheAdaptedJobsName() => Assert.AreEqual("Manager.Method", JobNames.Resolve(typeof(AdapterJob<int, NamedJob>)));

    [TestMethod]
    public void JobNameId_RegisteredOnce_NamesTheJobInTheProfilerTable()
    {
        var first = JobTypes.Get(JobType<NamedJob>.Id).NameId;
        var second = JobTypes.Get(JobType<NamedJob>.Id).NameId;

        Assert.AreEqual(first, second);
        Assert.AreNotEqual(0, first);
    }

    [TestMethod]
    public void RegisterName_SameTextTwice_ReturnsTheSameId()
    {
        var first = SchedulerProfiler.RegisterName("Twice");
        var second = SchedulerProfiler.RegisterName("Twice");

        Assert.AreEqual(first, second);
    }

    [JobName("Manager.Method")]
    private readonly struct NamedJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) { }
    }

    private readonly struct GenericJob<T> : IRangeJob
    {
        public void ExecuteRange(int start, int end) { }
    }

    [JobNameFromTypeArgument(1)]
    private readonly struct AdapterJob<TOther, TJob> : IRangeJob where TJob : struct
    {
        public void ExecuteRange(int start, int end) { }
    }
}
