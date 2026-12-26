using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Gpu.Tests;

/// <summary>The graphics card for every test that needs one. On a machine without one those tests are inconclusive.</summary>
[TestClass]
public static class TestCard
{
    private static Accelerator? _card;

    /// <summary>Whether this machine has a card that the accelerator can use.</summary>
    public static bool Exists => _card is not null;

    public static Accelerator Card
    {
        get
        {
            if (_card is null) Assert.Inconclusive("This machine has no graphics card that traces rays.");
            return _card;
        }
    }

    [AssemblyInitialize]
    public static void Open(TestContext _) => _card = Accelerator.Open();

    [AssemblyCleanup]
    public static void Close() => _card?.Close();

    /// <summary>A shader of this assembly, compiled.</summary>
    public static byte[] Spirv(string name)
    {
        using Stream stream = typeof(TestCard).Assembly.GetManifestResourceStream(name + ".spv") ?? throw new ArgumentException($"There is no shader {name}.", nameof(name));
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>An upload buffer with <paramref name="values"/> in it.</summary>
    public static GpuBuffer<T> Upload<T>(params ReadOnlySpan<T> values) where T : unmanaged
    {
        GpuBuffer<T> buffer = Card.CreateBuffer<T>(values.Length, GpuMemory.Upload);
        values.CopyTo(buffer.Span);
        return buffer;
    }
}
