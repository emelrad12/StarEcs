using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class OneShotDisposalTest
{
    [TestMethod]
    public void One_shot_disposal_stays_consumed_when_the_disposal_body_throws()
    {
        var disposal = new OneShotDisposal();
        var expected = new TestFailureException();

        var actual = Assert.ThrowsExactly<TestFailureException>(() => disposal.Dispose(this, () => throw expected));
        Assert.AreSame(expected, actual);
        Assert.ThrowsExactly<ObjectDisposedException>(() => disposal.Dispose(this, static () => { }));
    }

    private sealed class TestFailureException : Exception;
}
