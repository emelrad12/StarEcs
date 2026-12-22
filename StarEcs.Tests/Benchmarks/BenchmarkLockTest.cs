using StarEcs.Benchmarks;

namespace StarEcs.Tests.Benchmarks;

[TestClass]
public sealed class BenchmarkLockTest : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"BenchmarkLockTest-{Guid.NewGuid():N}");
    private readonly string _path;

    public BenchmarkLockTest() => _path = Path.Combine(_directory, "benchmark.lock");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [TestMethod]
    public void Acquire_Free_CreatesTheFileAndItsDirectory()
    {
        using var held = BenchmarkLock.Acquire(_path);

        Assert.IsTrue(File.Exists(_path));
    }

    [TestMethod]
    public void Acquire_Held_ThrowsNamingTheHolder()
    {
        using var held = BenchmarkLock.Acquire(_path);

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => BenchmarkLock.Acquire(_path));

        StringAssert.Contains(error.Message, $"process {Environment.ProcessId} ");
        StringAssert.Contains(error.Message, Environment.CurrentDirectory);
        StringAssert.Contains(error.Message, Environment.CommandLine);
    }

    [TestMethod]
    public void Acquire_RefusedOnce_LeavesTheHolderInPlace()
    {
        using var held = BenchmarkLock.Acquire(_path);
        Assert.ThrowsExactly<InvalidOperationException>(() => BenchmarkLock.Acquire(_path));

        Assert.ThrowsExactly<InvalidOperationException>(() => BenchmarkLock.Acquire(_path));
    }

    [TestMethod]
    public void Acquire_Released_Succeeds()
    {
        BenchmarkLock.Acquire(_path).Dispose();

        using var held = BenchmarkLock.Acquire(_path);
    }

    [TestMethod]
    public void Acquire_FileLeftByAnEarlierRun_ReplacesItsText()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_path, new string('x', 10_000));
        using var held = BenchmarkLock.Acquire(_path);

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => BenchmarkLock.Acquire(_path));

        Assert.DoesNotContain("xxx", error.Message);
    }
}
