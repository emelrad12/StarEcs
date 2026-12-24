using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// A per-entity query's visitor receives one 64-slot word at a time. It views each component array as a 64-element span from the word's first slot, so
    /// every slot it reaches is in range: it takes each span's start as a ref and adds offsets below 64 to it. A full word is unrolled eight slots at a time;
    /// any other word is walked by its set bits, whose indexes are below 64.
    /// </summary>
    [TestClass]
    public class WordVisitor
    {
        private const string Source = """
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [Component] public struct Velocity;
            [WithComponent(typeof(Position), typeof(Velocity))] public struct Ship : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(Ship))]
                private static void Move<TWorld>(Entity<TWorld, Ship> entity, ref Position position, in Velocity velocity, float deltaTime) where TWorld : struct, IWorld { }
            }
            """;

        [TestMethod]
        public void Generate_PerEntityQuery_VisitsWordsThroughSpansOf64()
        {
            var result = GeneratorTestHost.Run(Source);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            Assert.Contains("public void VisitWord(int first, ulong bits)", source);
            Assert.Contains("new global::System.Span<global::Game.Position>(_component0, first, 64)", source);
            Assert.Contains("new global::System.ReadOnlySpan<global::Game.Velocity>(_component1, first, 64)", source);
            Assert.Contains("new global::System.Span<uint>(_generations, first, 64)", source);
            Assert.DoesNotContain("[slot]", source);
        }

        [TestMethod]
        public void Generate_PerEntityQuery_WalksAPartialWordsSetBitsThroughRefsIntoItsSpans()
        {
            var result = GeneratorTestHost.Run(Source);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            Assert.Contains("var __starEcsIndex = (nint)global::System.Runtime.Intrinsics.X86.Bmi1.X64.TrailingZeroCount(bits);", source);
            Assert.Contains("ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef0, __starEcsIndex)", source);
            Assert.Contains("in global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef1, __starEcsIndex)", source);
            Assert.Contains("first + (int)(__starEcsIndex)", source);
            Assert.Contains("global::System.Threading.Volatile.Read(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsGenerationRef, __starEcsIndex))", source);
            Assert.DoesNotContain("[__starEcsIndex]", source);
            Assert.DoesNotContain("& 63", source);
        }

        [TestMethod]
        public void Generate_PerEntityQuery_UnrollsAFullWordEightSlotsAtATimeThroughRefsIntoItsSpans()
        {
            var result = GeneratorTestHost.Run(Source);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            Assert.Contains("ref var __starEcsRef0 = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsComponent0);", source);
            Assert.Contains("ref var __starEcsRef1 = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsComponent1);", source);
            Assert.Contains("ref var __starEcsGenerationRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsGenerations);", source);
            Assert.Contains("for (nint __starEcsGroup = 0; __starEcsGroup < 64; __starEcsGroup += 8)", source);
            for (var offset = 0; offset < 8; offset++)
            {
                var index = offset == 0 ? "__starEcsGroup" : "__starEcsGroup + " + offset;
                Assert.Contains("ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef0, " + index + ")", source);
                Assert.Contains("in global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef1, " + index + ")", source);
                Assert.Contains("first + (int)(" + index + ")", source);
                Assert.Contains("global::System.Threading.Volatile.Read(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsGenerationRef, " + index + "))", source);
            }

            Assert.DoesNotContain("__starEcsGroup + 8", source);
            Assert.DoesNotContain("__starEcsIndex < 64", source);
        }
    }
}
