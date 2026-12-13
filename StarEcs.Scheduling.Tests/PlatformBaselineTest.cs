using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace StarEcs.Scheduling.Tests;

/// <summary>The x86-64-v3 check (platform baseline spec C1–C3, P1–P3), driven through its inputs seam, and the real machine, which must meet it.</summary>
[TestClass]
public class PlatformBaselineTest
{
    /// <summary>Every feature in baseline order, with the name the check reports for it.</summary>
    private static readonly (Expression<Func<IPlatformBaselineInputs, bool>> Feature, string Name)[] Features =
    [
        (inputs => inputs.Avx, "AVX"),
        (inputs => inputs.Avx2, "AVX2"),
        (inputs => inputs.Bmi1, "BMI1"),
        (inputs => inputs.Bmi2, "BMI2"),
        (inputs => inputs.Fma, "FMA"),
        (inputs => inputs.F16c, "F16C"),
        (inputs => inputs.Lzcnt, "LZCNT"),
        (inputs => inputs.Movbe, "MOVBE"),
        (inputs => inputs.Sse3, "SSE3"),
        (inputs => inputs.Ssse3, "SSSE3"),
        (inputs => inputs.Sse41, "SSE4.1"),
        (inputs => inputs.Sse42, "SSE4.2"),
        (inputs => inputs.Popcnt, "POPCNT"),
        (inputs => inputs.Cmpxchg16b, "CMPXCHG16B"),
    ];

    [TestClass]
    public class GetMissingFeatures
    {
        [TestMethod]
        public void GetMissingFeatures_EveryFeaturePresent_ReturnsEmpty() => Assert.IsEmpty(PlatformBaseline.GetMissingFeatures(Inputs().Object));

        [TestMethod]
        [DataRow(new[] { "AVX2" }, DisplayName = "AVX2 alone")]
        [DataRow(new[] { "BMI1", "LZCNT" }, DisplayName = "BMI1 and LZCNT")]
        [DataRow(new[] { "F16C", "MOVBE", "CMPXCHG16B" }, DisplayName = "the CPUID-read features")]
        [DataRow(new[] { "AVX", "AVX2", "BMI1", "BMI2", "FMA", "F16C", "LZCNT", "MOVBE", "SSE3", "SSSE3", "SSE4.1", "SSE4.2", "POPCNT", "CMPXCHG16B" },
            DisplayName = "every feature")]
        public void GetMissingFeatures_FeaturesMissing_ReturnsThemInBaselineOrder(string[] missing)
        {
            var result = PlatformBaseline.GetMissingFeatures(Inputs(missing).Object);

            CollectionAssert.AreEqual(Features.Select(feature => feature.Name).Where(missing.Contains).ToArray(), result.ToArray());
        }
    }

    [TestClass]
    public class EnsureSupported
    {
        [TestMethod]
        public void EnsureSupported_FeaturesMissing_ThrowsPlatformNotSupportedNamingEach()
        {
            var exception = Assert.ThrowsExactly<PlatformNotSupportedException>(() => PlatformBaseline.EnsureSupported(Inputs("AVX2", "MOVBE").Object, "StarEcs"));

            StringAssert.Contains(exception.Message, "AVX2");
            StringAssert.Contains(exception.Message, "MOVBE");
            StringAssert.Contains(exception.Message, "StarEcs requires");
        }

        [TestMethod]
        public void EnsureSupported_EveryFeaturePresent_DoesNothing() => PlatformBaseline.EnsureSupported(Inputs().Object, "StarEcs");
    }

    [TestClass]
    public class GetMessage
    {
        [TestMethod]
        [DataRow("StarEcs")]
        [DataRow("WeirdGame2")]
        public void GetMessage_Product_NamesTheProductTheMissingFeaturesAndTheBaseline(string product)
        {
            var message = PlatformBaseline.GetMessage(product, ["AVX2", "BMI2"]);

            StringAssert.StartsWith(message, "This machine's CPU lacks AVX2, BMI2.");
            StringAssert.Contains(message, product + " requires an x86-64-v3 CPU");
            StringAssert.Contains(message, "Haswell");
        }
    }

    /// <summary>Test machines run the project, so they must meet the baseline too (C1).</summary>
    [TestClass]
    public class ThisMachine
    {
        [TestMethod]
        public void PlatformBaselineInputs_ThisMachine_ReportsEveryFeature()
        {
            var inputs = new PlatformBaselineInputs();

            foreach (var (feature, name) in Features)
            {
                Assert.IsTrue(feature.Compile()(inputs), $"This machine lacks {name}.");
            }
        }

        [TestMethod]
        public void MissingFeatures_ThisMachine_IsEmpty() => Assert.IsEmpty(PlatformBaseline.MissingFeatures);
    }

    /// <summary>Inputs reporting every feature present except those named.</summary>
    private static Mock<IPlatformBaselineInputs> Inputs(params string[] missing)
    {
        var inputs = new Mock<IPlatformBaselineInputs>();
        foreach (var (feature, name) in Features)
        {
            inputs.SetupGet(feature).Returns(!missing.Contains(name));
        }

        return inputs;
    }
}
