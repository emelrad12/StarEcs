using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

/// <summary>
/// Whether this machine has each x86-64-v3 feature (platform baseline spec C1, P2). Production reads the hardware through
/// <see cref="PlatformBaselineInputs"/>; tests substitute their own answers.
/// </summary>
public interface IPlatformBaselineInputs
{
    bool Avx { get; }

    bool Avx2 { get; }

    bool Bmi1 { get; }

    bool Bmi2 { get; }

    bool Fma { get; }

    bool F16c { get; }

    bool Lzcnt { get; }

    bool Movbe { get; }

    bool Sse3 { get; }

    bool Ssse3 { get; }

    bool Sse41 { get; }

    bool Sse42 { get; }

    bool Popcnt { get; }

    bool Cmpxchg16b { get; }
}

/// <summary>
/// Reads the features from the hardware. These are the only <c>IsSupported</c> reads the project allows (platform baseline spec C2). .NET has no intrinsic
/// class for MOVBE, F16C or CMPXCHG16B, so those come from CPUID leaf 1.
/// </summary>
public sealed class PlatformBaselineInputs : IPlatformBaselineInputs
{
    // CPUID leaf 1 reports these in ECX.
    private const int Cmpxchg16bBit = 13;
    private const int MovbeBit = 22;
    private const int F16cBit = 29;

    private readonly int _leaf1Ecx = X86Base.CpuId(1, 0).Ecx;

    public bool Avx => System.Runtime.Intrinsics.X86.Avx.IsSupported;

    public bool Avx2 => System.Runtime.Intrinsics.X86.Avx2.IsSupported;

    public bool Bmi1 => System.Runtime.Intrinsics.X86.Bmi1.IsSupported;

    public bool Bmi2 => System.Runtime.Intrinsics.X86.Bmi2.IsSupported;

    public bool Fma => System.Runtime.Intrinsics.X86.Fma.IsSupported;

    public bool F16c => HasLeaf1Feature(F16cBit);

    public bool Lzcnt => System.Runtime.Intrinsics.X86.Lzcnt.IsSupported;

    public bool Movbe => HasLeaf1Feature(MovbeBit);

    public bool Sse3 => System.Runtime.Intrinsics.X86.Sse3.IsSupported;

    public bool Ssse3 => System.Runtime.Intrinsics.X86.Ssse3.IsSupported;

    public bool Sse41 => System.Runtime.Intrinsics.X86.Sse41.IsSupported;

    public bool Sse42 => System.Runtime.Intrinsics.X86.Sse42.IsSupported;

    public bool Popcnt => System.Runtime.Intrinsics.X86.Popcnt.IsSupported;

    public bool Cmpxchg16b => HasLeaf1Feature(Cmpxchg16bBit);

    private bool HasLeaf1Feature(int bit) => (_leaf1Ecx & (1 << bit)) != 0;
}

/// <summary>
/// The project requires an x86-64-v3 CPU and never falls back (platform baseline spec C1–C3). The scheduler, and through it StarEcs, refuses to start on a
/// machine without it, and the game's executables check before anything else.
/// </summary>
public static class PlatformBaseline
{
    private static readonly Lazy<IReadOnlyList<string>> Missing = new(() => GetMissingFeatures(new PlatformBaselineInputs()));

    /// <summary>The x86-64-v3 features this machine lacks, in the order the baseline lists them; empty on a supported machine.</summary>
    public static IReadOnlyList<string> MissingFeatures => Missing.Value;

    /// <summary>Throws <see cref="PlatformNotSupportedException"/> naming every missing feature when this machine lacks any of the baseline.</summary>
    public static void EnsureSupported() => Throw(MissingFeatures, "StarEcs");

    /// <summary>The refusal message for <paramref name="product"/>, such as "StarEcs" or "WeirdGame2", naming <paramref name="missingFeatures"/> (P3).</summary>
    public static string GetMessage(string product, IReadOnlyList<string> missingFeatures) =>
        $"This machine's CPU lacks {string.Join(", ", missingFeatures)}. {product} requires an x86-64-v3 CPU (AVX2, BMI1, BMI2, FMA, F16C, LZCNT, MOVBE): " +
        "Intel Haswell (2013) or AMD Excavator or Zen and later.";

    /// <summary>The features the inputs report missing, in the baseline's order: the x86-64-v3 additions first, then the features below them (C1).</summary>
    internal static IReadOnlyList<string> GetMissingFeatures(IPlatformBaselineInputs inputs)
    {
        (bool Present, string Name)[] features =
        [
            (inputs.Avx, "AVX"), (inputs.Avx2, "AVX2"), (inputs.Bmi1, "BMI1"), (inputs.Bmi2, "BMI2"), (inputs.Fma, "FMA"), (inputs.F16c, "F16C"),
            (inputs.Lzcnt, "LZCNT"), (inputs.Movbe, "MOVBE"), (inputs.Sse3, "SSE3"), (inputs.Ssse3, "SSSE3"), (inputs.Sse41, "SSE4.1"),
            (inputs.Sse42, "SSE4.2"), (inputs.Popcnt, "POPCNT"), (inputs.Cmpxchg16b, "CMPXCHG16B"),
        ];
        return [.. features.Where(feature => !feature.Present).Select(feature => feature.Name)];
    }

    internal static void EnsureSupported(IPlatformBaselineInputs inputs, string product) => Throw(GetMissingFeatures(inputs), product);

    private static void Throw(IReadOnlyList<string> missingFeatures, string product)
    {
        if (missingFeatures.Count != 0)
        {
            throw new PlatformNotSupportedException(GetMessage(product, missingFeatures));
        }
    }
}
