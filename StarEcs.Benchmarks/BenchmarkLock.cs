using System.Text;

namespace StarEcs.Benchmarks;

/// <summary>
/// Lets one benchmark run at a time on this machine, because two at once slow each other down and spoil both results. A second run is refused at once with
/// the holder's details rather than queued, so the clash is seen. The lock is an open file: Windows closes it when the holder ends in any way, so none is
/// ever left behind. This file has no dependencies, so benchmark harnesses outside this repository can compile it in and take the same lock.
/// </summary>
internal static class BenchmarkLock
{
    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>
    /// The file every benchmark run of this user locks. It is in the profile folder because that is the same folder for every process, elevated or not,
    /// while a packaged app gets its own copy of the AppData folders.
    /// </summary>
    internal static string DefaultPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".starecs", "benchmark.lock");

    /// <summary>Takes the lock until the result is disposed. Throws <see cref="InvalidOperationException"/> naming the holder when another run has it.</summary>
    internal static IDisposable Acquire(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        }
        catch (IOException exception) when (exception.HResult == SharingViolation)
        {
            throw new InvalidOperationException($"Another benchmark is running on this machine, and running both would spoil both results. It is {ReadHolder(path)}", exception);
        }

        file.SetLength(0);
        file.Write(Encoding.UTF8.GetBytes($"process {Environment.ProcessId} started {DateTime.Now:yyyy-MM-dd HH:mm:ss} in {Environment.CurrentDirectory}: {Environment.CommandLine}"));
        file.Flush();
        return file;
    }

    private static string ReadHolder(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }
}
