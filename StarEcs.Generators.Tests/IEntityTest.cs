using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

/// <summary>
/// The world-typed destroy entry points constrain their handle on <c>IEntity&lt;TWorld&gt;</c>, so the compiler rejects a handle of another world and the
/// plain <c>Entity</c>, which is narrowed first. Checked here because this project compiles snippets against StarEcs.
/// </summary>
public class IEntityTest
{
    [TestClass]
    public class WorldConstraint
    {
        [TestMethod]
        [DataRow("buffer.Destroy(other);", DisplayName = "buffer, another world's handle")]
        [DataRow("buffer.Destroy(otherTyped);", DisplayName = "buffer, another world's typed handle")]
        [DataRow("buffer.Destroy(plain);", DisplayName = "buffer, plain handle")]
        [DataRow("context.Destroy(other);", DisplayName = "context, another world's handle")]
        [DataRow("context.Destroy(otherTyped);", DisplayName = "context, another world's typed handle")]
        [DataRow("context.Destroy(plain);", DisplayName = "context, plain handle")]
        public void Destroy_HandleNotBoundToTheWorld_DoesNotCompile(string statement)
        {
            string source = Snippet(statement);
            int line = source[..source.IndexOf(statement, StringComparison.Ordinal)].Count(static character => character == '\n');

            var result = GeneratorTestHost.Run(source);

            var errors = result.Compilation.GetDiagnostics(TestContext.CancellationToken).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.Contains(error => error.Location.GetLineSpan().StartLinePosition.Line == line, errors,
                "The statement must not compile. Errors: " + string.Join(Environment.NewLine, errors.Select(static error => error.ToString())));
        }

        [TestMethod]
        [DataRow("buffer.Destroy(own);", DisplayName = "buffer, world handle")]
        [DataRow("buffer.Destroy(ownTyped);", DisplayName = "buffer, typed handle")]
        [DataRow("buffer.Destroy(plain.As<MainWorld>());", DisplayName = "buffer, narrowed plain handle")]
        [DataRow("context.Destroy(own);", DisplayName = "context, world handle")]
        [DataRow("context.Destroy(ownTyped);", DisplayName = "context, typed handle")]
        [DataRow("context.Destroy(plain.As<MainWorld>());", DisplayName = "context, narrowed plain handle")]
        public void Destroy_HandleBoundToTheWorld_Compiles(string statement)
        {
            var result = GeneratorTestHost.Run(Snippet(statement));

            GeneratorAssert.NoCompilationErrors(result);
        }

        private static string Snippet(string statement) => $$"""
            using StarEcs;
            namespace Game;
            public struct Ship : IArchetype;
            public readonly struct MainWorld : IWorld;
            public readonly struct OtherWorld : IWorld;
            public static class Code
            {
                public static void Run(MutationBuffer<MainWorld> buffer, DestroyContext<MainWorld> context, Entity<MainWorld> own, Entity<MainWorld, Ship> ownTyped,
                    Entity<OtherWorld> other, Entity<OtherWorld, Ship> otherTyped, Entity plain)
                {
                    {{statement}}
                }
            }
            """;

        public TestContext TestContext { get; set; }
    }
}
