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
            StringAssert.Contains(source, "public void VisitWord(int first, ulong bits)");
            StringAssert.Contains(source, "new global::System.Span<global::Game.Position>(_component0, first, 64)");
            StringAssert.Contains(source, "new global::System.ReadOnlySpan<global::Game.Velocity>(_component1, first, 64)");
            StringAssert.Contains(source, "new global::System.Span<uint>(_generations, first, 64)");
            Assert.DoesNotContain("[slot]", source);
        }

        [TestMethod]
        public void Generate_PerEntityQuery_WalksAPartialWordsSetBitsThroughRefsIntoItsSpans()
        {
            var result = GeneratorTestHost.Run(Source);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            StringAssert.Contains(source, "var __starEcsIndex = (nint)global::System.Runtime.Intrinsics.X86.Bmi1.X64.TrailingZeroCount(bits);");
            StringAssert.Contains(source, "ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef0, __starEcsIndex)");
            StringAssert.Contains(source, "in global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef1, __starEcsIndex)");
            StringAssert.Contains(source, "first + (int)(__starEcsIndex)");
            StringAssert.Contains(source, "global::System.Threading.Volatile.Read(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsGenerationRef, __starEcsIndex))");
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
            StringAssert.Contains(source, "ref var __starEcsRef0 = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsComponent0);");
            StringAssert.Contains(source, "ref var __starEcsRef1 = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsComponent1);");
            StringAssert.Contains(source, "ref var __starEcsGenerationRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsGenerations);");
            StringAssert.Contains(source, "for (nint __starEcsGroup = 0; __starEcsGroup < 64; __starEcsGroup += 8)");
            for (var offset = 0; offset < 8; offset++)
            {
                var index = offset == 0 ? "__starEcsGroup" : "__starEcsGroup + " + offset;
                StringAssert.Contains(source, "ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef0, " + index + ")");
                StringAssert.Contains(source, "in global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef1, " + index + ")");
                StringAssert.Contains(source, "first + (int)(" + index + ")");
                StringAssert.Contains(source, "global::System.Threading.Volatile.Read(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsGenerationRef, " + index + "))");
            }

            Assert.DoesNotContain("__starEcsGroup + 8", source);
            Assert.DoesNotContain("__starEcsIndex < 64", source);
        }
    }
}
