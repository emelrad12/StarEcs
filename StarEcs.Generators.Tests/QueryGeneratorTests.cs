using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

[TestClass]
public sealed class QueryGeneratorTests
{
    private const string QueryDeclarationDiagnostic = "SECS006";
    private const string QueryTargetDiagnostic = "SECS007";
    private const string QueryParameterDiagnostic = "SECS008";
    private const string DuplicateQueryComponentDiagnostic = "SECS009";
    private const string RepeatedAttributeTypeDiagnostic = "SECS011";
    private const string GroupCycleDiagnostic = "SECS013";
    private const string WithoutDiagnostic = "SECS014";

    [TestMethod]
    public void Global_namespace_query_compiles()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game { public partial struct Ship : IArchetype; }
            public static partial class Queries
            {
                [Query(typeof(Game.Ship))] private static void Visit() { }
                public static void Invoke() => VisitQuery().Complete();
            }
            """);

        AssertNoCompilationErrors(result);
    }

    [TestMethod]
    [DataRow("[Query(typeof(EntityWithComponents))] private static int Process<TWorld>() => 0;", DisplayName = "non-void")]
    [DataRow("[Query(typeof(EntityWithComponents))] private static async void Process<TWorld>() { await System.Threading.Tasks.Task.Yield(); }", DisplayName = "async")]
    [DataRow("[Query(typeof(EntityWithComponents))] private static System.Collections.Generic.IEnumerable<int> Process<TWorld>() { yield return 1; }", DisplayName = "iterator")]
    public void Query_callback_must_be_synchronous_void(string callback)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            public partial class QuerySystem
            {
                {{callback}}
            }
            """);

        AssertHasDiagnostic(result, QueryDeclarationDiagnostic);
    }

    [TestMethod]
    [DataRow("public class QuerySystem { [Query(typeof(EntityWithComponents))] private static void Process<TWorld>() { } }", DisplayName = "non-partial type")]
    [DataRow("public class Outer { public partial class QuerySystem { [Query(typeof(EntityWithComponents))] private static void Process<TWorld>() { } } }", DisplayName = "non-partial outer type")]
    [DataRow("public partial class QuerySystem<T> { [Query(typeof(EntityWithComponents))] private static void Process<TWorld>() { } }", DisplayName = "generic type")]
    public void Query_containing_types_must_be_partial_and_non_generic(string declaration)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            {{declaration}}
            """);

        AssertHasDiagnostic(result, QueryDeclarationDiagnostic);
    }

    [TestMethod]
    public void Query_target_must_be_an_archetype()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public struct NotAnArchetype;
            public partial class QuerySystem
            {
                [Query(typeof(NotAnArchetype))]
                private static void Process<TWorld>() { }
            }
            """);

        AssertHasDiagnostic(result, QueryTargetDiagnostic);
    }

    [TestMethod]
    [DataRow("[Query(null)]", DisplayName = "null list")]
    [DataRow("[Query((System.Type)null)]", DisplayName = "null entry")]
    public void Query_NullArchetype_ReportsTargetDiagnostic(string attribute)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial class QuerySystem
            {
                {{attribute}}
                private static void Process<TWorld>() { }
            }
            """);

        AssertHasDiagnostic(result, QueryTargetDiagnostic);
    }

    [TestMethod]
    public void Query_RepeatedArchetype_ReportsRepeatedAttributeType()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public struct Ship : IArchetype;
            public partial class QuerySystem
            {
                [Query(typeof(Ship), typeof(Ship))]
                private static void Process<TWorld>() { }
            }
            """);

        AssertHasDiagnostic(result, RepeatedAttributeTypeDiagnostic);
    }

    [TestMethod]
    [DataRow("[Query]", "ScheduleMatching", DisplayName = "argument-free")]
    [DataRow("[Query, Without(typeof(Static))]", "ScheduleMatching", DisplayName = "argument-free with [Without]")]
    [DataRow("[Query(typeof(Ship), typeof(Wall))]", "ScheduleNamed", DisplayName = "several archetypes")]
    public void Query_CrossArchetype_GeneratesAQueryWithAnAnyEntity(string attribute, string schedule)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [Component] public struct Static;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            [WithComponent(typeof(Position), typeof(Static))] public struct Wall : IArchetype;
            public static partial class QuerySystem
            {
                {{attribute}}
                private static void Move<TWorld>(AnyEntity<TWorld> entity, ref Position position, int step) { }
            }
            """);

        AssertNoCompilationErrors(result);
        AssertQueryOverloads(result, "Game.QuerySystem", "MoveQuery", isStatic: true, "int");
        StringAssert.Contains(result.GeneratedSource, schedule);
    }

    [TestMethod]
    [DataRow("[Query]", "private static void Move<TWorld>(int step) { }", QueryDeclarationDiagnostic, DisplayName = "argument-free without components")]
    [DataRow("[Query(typeof(Ship), typeof(Station))]", "private static void Move<TWorld>(ref Position position) { }", QueryParameterDiagnostic,
        DisplayName = "named archetype lacking a component")]
    [DataRow("[Query]", "private static void Move<TWorld>(Entity<TWorld, Ship> entity, ref Position position) { }", QueryParameterDiagnostic,
        DisplayName = "typed entity without exactly one archetype")]
    [DataRow("[Query(typeof(Ship))]", "private static void Move<TWorld>(AnyEntity<TWorld> entity, ref Position position) { }", QueryParameterDiagnostic,
        DisplayName = "AnyEntity for exactly one archetype")]
    [DataRow("[Query(typeof(Ship)), Without(typeof(Fuel))]", "private static void Move<TWorld>(ref Position position) { }", WithoutDiagnostic,
        DisplayName = "[Without] on a named query")]
    [DataRow("[Query, Without(typeof(Fuel)), Without(typeof(Fuel))]", "private static void Move<TWorld>(ref Position position) { }", RepeatedAttributeTypeDiagnostic,
        DisplayName = "repeated [Without] type")]
    [DataRow("[Query, Without(typeof(Position))]", "private static void Move<TWorld>(ref Position position) { }", WithoutDiagnostic, DisplayName = "[Without] a queried component")]
    [DataRow("[Query, Without(typeof(string))]", "private static void Move<TWorld>(ref Position position) { }", WithoutDiagnostic, DisplayName = "[Without] a class")]
    [DataRow("[Query, Without]", "private static void Move<TWorld>(ref Position position) { }", WithoutDiagnostic, DisplayName = "empty [Without]")]
    public void Query_InvalidCrossArchetypeDeclaration_ReportsIt(string attribute, string callback, string diagnostic)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [Component] public struct Fuel;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            [WithComponent(typeof(Fuel))] public struct Station : IArchetype;
            public static partial class QuerySystem
            {
                {{attribute}}
                {{callback}}
            }
            """);

        AssertHasDiagnostic(result, diagnostic);
    }

    [TestMethod]
    [DataRow("in", DisplayName = "reader")]
    [DataRow("ref", DisplayName = "writer")]
    public void Query_component_must_belong_to_the_archetype(string modifier)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            public struct MissingComponent;
            public partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private static void Process<TWorld>({{modifier}} MissingComponent component) { }
            }
            """);

        AssertHasDiagnostic(result, QueryParameterDiagnostic);
    }

    [TestMethod]
    public void Query_ComponentFromAGroup_GeneratesTheQuery()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [ComponentGroup, WithComponent(typeof(Position))] public struct Body;
            [WithGroup(typeof(Body))] public struct Ship : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(Ship))]
                private static void Move<TWorld>(ref Position position) { }
            }
            """);

        AssertNoCompilationErrors(result);
        AssertQueryOverloads(result, "Game.QuerySystem", "MoveQuery", isStatic: true);
    }

    [TestMethod]
    public void Query_ArchetypeWhoseGroupsFormACycle_ReportsGroupCycle()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [ComponentGroup, WithGroup(typeof(B)), WithComponent(typeof(Position))] public struct A;
            [ComponentGroup, WithGroup(typeof(A))] public struct B;
            [WithGroup(typeof(A))] public struct Ship : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(Ship))]
                private static void Move<TWorld>(ref Position position) { }
            }
            """);

        AssertHasDiagnostic(result, GroupCycleDiagnostic);
    }

    [TestMethod]
    public void Entity_parameter_must_name_the_query_archetype()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public partial struct FirstArchetype : IArchetype;
            public partial struct SecondArchetype : IArchetype;
            public partial class QuerySystem
            {
                [Query(typeof(FirstArchetype))]
                private static void Process<TWorld>(Entity<TWorld, SecondArchetype> entity) { }
            }
            """);

        AssertHasDiagnostic(result, QueryParameterDiagnostic);
    }

    [TestMethod]
    [DataRow("in ValueComponent first, in ValueComponent second", DisplayName = "reader and reader")]
    [DataRow("in ValueComponent first, ref ValueComponent second", DisplayName = "reader and writer")]
    [DataRow("ref ValueComponent first, ref ValueComponent second", DisplayName = "writer and writer")]
    public void Query_component_can_only_be_bound_once(string parameters)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            [PartOf(typeof(EntityWithComponents))] public struct ValueComponent;
            public partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private static void Process<TWorld>({{parameters}}) { }
            }
            """);

        AssertHasDiagnostic(result, DuplicateQueryComponentDiagnostic);
    }

    [TestMethod]
    public void Static_and_instance_callbacks_generate_direct_query_methods()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public readonly struct OtherWorld;
            public partial struct EntityWithComponents : IArchetype;
            [PartOf(typeof(EntityWithComponents))] public struct ValueComponent;
            public partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private static void Move<TWorld>(ref ValueComponent value, int amount) { }

                [Query(typeof(EntityWithComponents))]
                private void Observe<TWorld>(in ValueComponent value, int amount) { }

                public static void CompileCallForms(QuerySystem instance)
                {
                    _ = MoveQuery(1);
                    _ = MoveQuery<OtherWorld>(1);
                    _ = instance.ObserveQuery(1);
                    _ = instance.ObserveQuery<OtherWorld>(1);
                }
            }
            """);

        AssertNoCompilationErrors(result);
        AssertQueryOverloads(result, "Game.QuerySystem", "MoveQuery", isStatic: true, "int");
        AssertQueryOverloads(result, "Game.QuerySystem", "ObserveQuery", isStatic: false, "int");
    }

    [TestMethod]
    public void By_value_component_parameter_remains_a_uniform_argument()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            [PartOf(typeof(EntityWithComponents))] public struct ValueComponent;
            public partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private static void Move<TWorld>(ref ValueComponent value, ValueComponent uniform) { }
            }
            """);

        AssertNoCompilationErrors(result);
        AssertQueryOverloads(result, "Game.QuerySystem", "MoveQuery", isStatic: true, "Game.ValueComponent");
    }

    [TestMethod]
    [DataRow("usedLength")]
    [DataRow("state")]
    [DataRow("TWorld")]
    [DataRow("__StarEcsWorld")]
    [DataRow("__starEcsUsedLength")]
    [DataRow("__starEcsState")]
    public void Uniform_name_cannot_collide_with_generated_identifiers(string uniformName)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public readonly struct OtherWorld;
            public partial struct EntityWithComponents : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private static void Move(int {{uniformName}}) { }

                public static void CompileCallForms()
                {
                    _ = MoveQuery(1);
                    _ = MoveQuery<OtherWorld>(1);
                }
            }
            """);

        AssertNoCompilationErrors(result);
    }

    [TestMethod]
    [DataRow("private static void ExecuteRange<TWorld>(int amount) { }")]
    [DataRow("private static void ExecuteRange(int start, int end) { }")]
    public void Static_callback_is_qualified_when_its_name_matches_generated_state_member(string callback)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                {{callback}}
            }
            """);

        AssertNoCompilationErrors(result);
        StringAssert.Contains(result.GeneratedSource, "global::Game.QuerySystem.ExecuteRange");
    }

    [TestMethod]
    public void Instance_callback_requires_a_reference_type_target()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            public partial struct QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private void Move<TWorld>() { }
            }
            """);

        AssertHasDiagnostic(result, QueryDeclarationDiagnostic);
    }

    [TestMethod]
    public void Generated_query_surface_has_no_public_scheduling_wrapper()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            public partial struct EntityWithComponents : IArchetype;
            [PartOf(typeof(EntityWithComponents))] public struct ValueComponent;
            public partial class QuerySystem
            {
                [Query(typeof(EntityWithComponents))]
                private static void Move<TWorld>(ref ValueComponent value) { }
            }
            """);

        AssertNoCompilationErrors(result);
        AssertQueryOverloads(result, "Game.QuerySystem", "MoveQuery", isStatic: true);
        var type = result.Compilation.GetTypeByMetadataName("Game.QuerySystem");
        Assert.IsNotNull(type);
        Assert.IsEmpty(type.GetMembers().OfType<IMethodSymbol>().Where(static method => method.DeclaredAccessibility == Accessibility.Public && method.Name is "Schedule" or "Run"));
        Assert.IsEmpty(type.GetTypeMembers().Where(static nested => nested.DeclaredAccessibility == Accessibility.Public));
    }

    private static void AssertQueryOverloads(GeneratorTestResult result, string typeName, string methodName, bool isStatic, params string[] parameterTypes)
    {
        var type = result.Compilation.GetTypeByMetadataName(typeName);
        Assert.IsNotNull(type, $"Could not find {typeName}.");
        var methods = type.GetMembers(methodName).OfType<IMethodSymbol>().Where(static method => method.DeclaredAccessibility == Accessibility.Public).ToArray();
        Assert.HasCount(2, methods, $"Expected default-world and typed-world {methodName} overloads.");

        var defaultWorld = methods.SingleOrDefault(static method => method.Arity == 0);
        var typedWorld = methods.SingleOrDefault(static method => method.Arity == 1);
        Assert.IsNotNull(defaultWorld, $"{methodName} has no default-world overload.");
        Assert.IsNotNull(typedWorld, $"{methodName} has no typed-world overload.");
        Assert.AreEqual(isStatic, defaultWorld.IsStatic);
        Assert.AreEqual(isStatic, typedWorld.IsStatic);
        AssertParameters(defaultWorld, parameterTypes);
        AssertParameters(typedWorld, parameterTypes);
    }

    private static void AssertParameters(IMethodSymbol method, IReadOnlyList<string> expectedTypes)
    {
        Assert.HasCount(expectedTypes.Count, method.Parameters);
        for (var index = 0; index < expectedTypes.Count; index++)
        {
            Assert.AreEqual(RefKind.None, method.Parameters[index].RefKind);
            Assert.AreEqual(expectedTypes[index], method.Parameters[index].Type.ToDisplayString());
        }
    }

    private static void AssertHasDiagnostic(GeneratorTestResult result, string diagnosticId)
    {
        var diagnostics = result.Diagnostics.ToArray();
        var match = diagnostics.FirstOrDefault(diagnostic => diagnostic.Id == diagnosticId);
        Assert.IsNotNull(match, $"Expected {diagnosticId}. Diagnostics were: {string.Join(", ", diagnostics.Select(static diagnostic => diagnostic.Id))}");
        Assert.IsTrue(match.Location.IsInSource, $"{diagnosticId} must point to the invalid query declaration.");
    }

    private static void AssertNoCompilationErrors(GeneratorTestResult result)
    {
        var errors = result.Compilation.GetDiagnostics().Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors.Select(static error => error.ToString())));
    }
}
