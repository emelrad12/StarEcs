using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

[TestClass]
public sealed class GeneratorTests
{
    private const string ArchetypeDiagnostic = "SECS001";
    private const string ComponentDiagnostic = "SECS002";
    private const string TargetDiagnostic = "SECS003";
    private const string DuplicateMembershipDiagnostic = "SECS004";
    private const string ComponentMembershipDiagnostic = "SECS005";

    [TestMethod]
    public void Valid_schema_emits_compilable_metadata()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;

            namespace Game;

            [Archetype]
            public partial struct Ship;

            [ComponentOf<Ship>]
            public struct Position
            {
                public float X;
            }
            """);

        AssertNoCompilationErrors(result);
        AssertMetadata(result, "Game.Ship", expectedLocalId: 0, expectedComponentCount: 1);
        AssertSingleSchemaModule(result, expectedArchetypeCount: 1);
    }

    [TestMethod]
    public void Component_can_belong_to_several_archetypes()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;

            namespace Game;

            [Archetype] public partial struct Asteroid;
            [Archetype] public partial struct Ship;
            [Archetype] public partial struct Station;

            [ComponentOf<Asteroid>]
            [ComponentOf<Ship>]
            [ComponentOf<Station>]
            public struct Position;
            """);

        AssertNoCompilationErrors(result);
        AssertMetadata(result, "Game.Asteroid", expectedLocalId: 0, expectedComponentCount: 1);
        AssertMetadata(result, "Game.Ship", expectedLocalId: 1, expectedComponentCount: 1);
        AssertMetadata(result, "Game.Station", expectedLocalId: 2, expectedComponentCount: 1);
    }

    [TestMethod]
    public void Distinct_component_sets_are_emitted()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;

            namespace Game;

            [Archetype] public partial struct Ship;
            [Archetype] public partial struct Station;

            [ComponentOf<Ship>]
            [ComponentOf<Station>]
            public struct Position;

            [ComponentOf<Ship>]
            public struct Fuel;

            [ComponentOf<Station>]
            public struct Inventory;
            """);

        AssertNoCompilationErrors(result);
        AssertMembership(result, "Game.Ship", "Game.Fuel", "Game.Position");
        AssertMembership(result, "Game.Station", "Game.Inventory", "Game.Position");
    }

    [TestMethod]
    public void Component_containing_managed_references_is_accepted()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;

            namespace Game;

            [Archetype]
            public partial struct Ship;

            public struct LabelData
            {
                public string? Text;
            }

            [ComponentOf<Ship>]
            public struct Presentation
            {
                public string? Name;
                public int[]? Values;
                public LabelData Label;
            }
            """);

        AssertNoCompilationErrors(result);
        AssertMetadata(result, "Game.Ship", expectedLocalId: 0, expectedComponentCount: 1);
    }

    [TestMethod]
    [DataRow("[Archetype] public partial struct Generic<T>;", DisplayName = "generic")]
    [DataRow("[Archetype] public ref partial struct StackOnly;", DisplayName = "ref-like")]
    [DataRow("[Archetype] public struct NotPartial;", DisplayName = "not partial")]
    [DataRow("[Archetype] public partial class ReferenceType;", DisplayName = "not a struct")]
    public void Invalid_archetype_is_rejected(string declaration)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            {{declaration}}
            """);

        AssertHasDiagnostic(result, ArchetypeDiagnostic);
    }

    [TestMethod]
    [DataRow("[ComponentOf<Ship>] public struct Generic<T>;", DisplayName = "generic")]
    [DataRow("[ComponentOf<Ship>] public ref struct StackOnly;", DisplayName = "ref-like")]
    [DataRow("[ComponentOf<Ship>] public class ReferenceType;", DisplayName = "not a struct")]
    public void Invalid_component_is_rejected(string declaration)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Ship;
            {{declaration}}
            """);

        AssertHasDiagnostic(result, ComponentDiagnostic);
    }

    [TestMethod]
    public void Component_target_must_be_an_archetype()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;

            namespace Game;

            public struct NotAnArchetype;

            [ComponentOf<NotAnArchetype>]
            public struct Position;
            """);

        AssertHasDiagnostic(result, TargetDiagnostic);
    }

    [TestMethod]
    public void Duplicate_component_membership_is_rejected()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;

            namespace Game;

            [Archetype]
            public partial struct Ship;

            [ComponentOf<Ship>]
            [ComponentOf<Ship>]
            public struct Position;
            """);

        AssertHasDiagnostic(result, DuplicateMembershipDiagnostic);
    }

    [TestMethod]
    public void Archetype_ids_are_stable_when_declaration_order_changes()
    {
        const string firstOrder = """
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Zebra;
            [Archetype] public partial struct Alpha;
            """;
        const string secondOrder = """
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Alpha;
            [Archetype] public partial struct Zebra;
            """;

        var first = GeneratorTestHost.Run(firstOrder);
        var second = GeneratorTestHost.Run(secondOrder);

        AssertNoCompilationErrors(first);
        AssertNoCompilationErrors(second);
        AssertMetadata(first, "Game.Alpha", expectedLocalId: 0, expectedComponentCount: 0);
        AssertMetadata(first, "Game.Zebra", expectedLocalId: 1, expectedComponentCount: 0);
        AssertMetadata(second, "Game.Alpha", expectedLocalId: 0, expectedComponentCount: 0);
        AssertMetadata(second, "Game.Zebra", expectedLocalId: 1, expectedComponentCount: 0);
    }

    [TestMethod]
    public void Generated_schema_uses_no_runtime_type_lookup()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Ship;
            [ComponentOf<Ship>] public struct Position;
            """);

        Assert.IsFalse(string.IsNullOrWhiteSpace(result.GeneratedSource), "The generator emitted no schema source.");
        AssertDoesNotContain(result.GeneratedSource, "System.Reflection");
        AssertDoesNotContain(result.GeneratedSource, "System.Type");
        AssertDoesNotContain(result.GeneratedSource, "typeof(");
        AssertDoesNotContain(result.GeneratedSource, ".GetType(");
    }

    [TestMethod]
    public void Get_of_declared_component_compiles()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct EntityWithComponent;
            [ComponentOf<EntityWithComponent>] public struct Position;
            public static class Access
            {
                public static ref Position Get(ref Entity<EntityWithComponent> entity) => ref entity.Get<Position>();
            }
            """);

        AssertNoCompilationErrors(result);
    }

    [TestMethod]
    public void Get_of_non_member_reports_component_membership_diagnostic()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct EntityWithComponent;
            public struct MissingComponent;
            public static class Access
            {
                public static ref MissingComponent Get(ref Entity<EntityWithComponent> entity) => ref entity.Get<MissingComponent>();
            }
            """);

        AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
    }

    [TestMethod]
    public void Get_with_unresolved_component_type_reports_component_membership_diagnostic()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct EntityWithComponent;
            public static class Access
            {
                public static ref TComponent Get<TComponent>(ref Entity<EntityWithComponent> entity) where TComponent : struct => ref entity.Get<TComponent>();
            }
            """);

        AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
    }

    [TestMethod]
    [DataRow("Position", false)]
    [DataRow("MissingComponent", true)]
    [DataRow("TComponent", true)]
    public void Get_method_group_validates_component_membership(string component, bool invalid)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Ship;
            [ComponentOf<Ship>] public struct Position;
            public struct MissingComponent;
            public delegate ref T Getter<T>();
            public static class Access
            {
                public static Getter<{{component}}> Bind<TComponent>(Entity<Ship> entity) where TComponent : struct => entity.Get<{{component}}>;
            }
            """);

        AssertNoCompilationErrors(result);
        if (invalid)
        {
            AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
        }
        else
        {
            Assert.IsEmpty(result.RunResult.Diagnostics);
        }
    }

    [TestMethod]
    [DataRow("Position", false)]
    [DataRow("MissingComponent", true)]
    public void Conditional_Get_validates_component_membership(string component, bool invalid)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Ship;
            [ComponentOf<Ship>] public struct Position;
            public struct MissingComponent;
            public static class Access
            {
                public static {{component}}? Read(Entity<Ship>? entity) => entity?.Get<{{component}}>();
            }
            """);

        AssertNoCompilationErrors(result);
        if (invalid)
        {
            AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
        }
        else
        {
            Assert.IsEmpty(result.RunResult.Diagnostics);
        }
    }

    [TestMethod]
    public void Global_namespace_schema_compiles()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            [Archetype] public partial struct Ship;
            [ComponentOf<Ship>] public struct Position;
            """);

        AssertNoCompilationErrors(result);
        AssertMetadata(result, "Ship", expectedLocalId: 0, expectedComponentCount: 1);
    }

    [TestMethod]
    [DataRow("private")]
    [DataRow("protected")]
    [DataRow("private protected")]
    public void Inaccessible_archetype_is_rejected_before_module_emission(string accessibility)
    {
        var result = GeneratorTestHost.Run($$"""
            using StarEcs;
            namespace Game;
            public partial class Container
            {
                [Archetype] {{accessibility}} partial struct Ship;
            }
            """);

        AssertHasDiagnostic(result, ArchetypeDiagnostic);
        AssertNoCompilationErrors(result);
    }

    [TestMethod]
    public void Component_in_private_containing_type_is_rejected_before_module_emission()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Archetype] public partial struct Ship;
            public class Outer
            {
                private class Container
                {
                    [ComponentOf<Ship>] public struct Position;
                }
            }
            """);

        AssertHasDiagnostic(result, ComponentDiagnostic);
        AssertNoCompilationErrors(result);
    }

    private static void AssertMetadata(GeneratorTestResult result, string metadataName, int expectedLocalId, int expectedComponentCount)
    {
        var archetype = result.Compilation.GetTypeByMetadataName(metadataName);
        Assert.IsNotNull(archetype, $"Could not find {metadataName}.");

        var localId = archetype.GetMembers("__StarEcsLocalId").OfType<IFieldSymbol>().SingleOrDefault();
        var componentCount = archetype.GetMembers("__StarEcsComponentCount").OfType<IFieldSymbol>().SingleOrDefault();

        Assert.IsNotNull(localId, $"{metadataName} has no generated local ID.");
        Assert.IsNotNull(componentCount, $"{metadataName} has no generated component count.");
        Assert.AreEqual(expectedLocalId, localId.ConstantValue);
        Assert.AreEqual(expectedComponentCount, componentCount.ConstantValue);

        var expectedSchema = result.Compilation.GetTypeByMetadataName("StarEcs.IArchetypeSchema`1");
        Assert.IsNotNull(expectedSchema, "The schema contract is missing from the test compilation.");
        Assert.IsTrue(archetype.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, expectedSchema)),
            $"{metadataName} does not implement IArchetypeSchema<TArchetype>.");
    }

    private static void AssertMembership(GeneratorTestResult result, string archetypeName, params string[] expectedComponentNames)
    {
        var archetype = result.Compilation.GetTypeByMetadataName(archetypeName);
        Assert.IsNotNull(archetype, $"Could not find {archetypeName}.");
        var membershipContract = result.Compilation.GetTypeByMetadataName("StarEcs.IArchetypeComponent`1");
        Assert.IsNotNull(membershipContract, "The component-membership contract is missing.");

        var actualComponentNames = archetype.AllInterfaces
            .Where(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, membershipContract))
            .Select(static candidate => candidate.TypeArguments[0].ToDisplayString())
            .Order(StringComparer.Ordinal)
            .ToArray();

        CollectionAssert.AreEqual(expectedComponentNames, actualComponentNames);
    }

    private static void AssertSingleSchemaModule(GeneratorTestResult result, int expectedArchetypeCount)
    {
        var moduleBase = result.Compilation.GetTypeByMetadataName("StarEcs.SchemaModule");
        Assert.IsNotNull(moduleBase, "The schema-module contract is missing from the test compilation.");
        var modules = GetAllTypes(result.Compilation.GlobalNamespace)
            .Where(type => SymbolEqualityComparer.Default.Equals(type.BaseType, moduleBase))
            .ToArray();
        Assert.HasCount(1, modules, "Expected one generated schema-module type.");

        var module = modules[0];
        var instance = module.GetMembers("Instance").OfType<IFieldSymbol>().SingleOrDefault();
        Assert.IsNotNull(instance, "The generated schema module has no singleton Instance field.");
        Assert.IsTrue(instance.IsStatic && instance.IsReadOnly, "The schema-module Instance field must be static and readonly.");
        Assert.IsTrue(SymbolEqualityComparer.Default.Equals(instance.Type, module), "The schema-module Instance field has the wrong type.");

        var count = module.GetMembers("ArchetypeCount").OfType<IPropertySymbol>().SingleOrDefault();
        Assert.IsNotNull(count, "The generated schema module has no ArchetypeCount override.");

        var declaration = count.DeclaringSyntaxReferences.Single().GetSyntax() as PropertyDeclarationSyntax;
        Assert.IsNotNull(declaration, "ArchetypeCount was not generated as a property declaration.");
        var expression = GetReturnedExpression(declaration);
        Assert.IsNotNull(expression, "ArchetypeCount must return a compile-time constant.");
        var constant = result.Compilation.GetSemanticModel(declaration.SyntaxTree).GetConstantValue(expression);
        Assert.IsTrue(constant.HasValue, "ArchetypeCount is not a compile-time constant expression.");
        Assert.AreEqual(expectedArchetypeCount, constant.Value);
    }

    private static ExpressionSyntax? GetReturnedExpression(PropertyDeclarationSyntax property)
    {
        if (property.ExpressionBody is { } expressionBody)
        {
            return expressionBody.Expression;
        }

        var getter = property.AccessorList?.Accessors.SingleOrDefault(static accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
        return getter?.ExpressionBody?.Expression ?? getter?.Body?.Statements.OfType<ReturnStatementSyntax>().SingleOrDefault()?.Expression;
    }

    private static IEnumerable<INamedTypeSymbol> GetAllTypes(INamespaceSymbol root)
    {
        foreach (var type in root.GetTypeMembers())
        {
            yield return type;
        }

        foreach (var child in root.GetNamespaceMembers())
        {
            foreach (var type in GetAllTypes(child))
            {
                yield return type;
            }
        }
    }

    private static void AssertHasDiagnostic(GeneratorTestResult result, string diagnosticId)
    {
        var diagnostics = result.Diagnostics.ToArray();
        var match = diagnostics.FirstOrDefault(diagnostic => diagnostic.Id == diagnosticId);
        Assert.IsNotNull(match, $"Expected {diagnosticId}. Diagnostics were: {string.Join(", ", diagnostics.Select(static diagnostic => diagnostic.Id))}");
        Assert.IsTrue(match.Location.IsInSource, $"{diagnosticId} must point to the invalid source declaration.");
    }

    private static void AssertNoCompilationErrors(GeneratorTestResult result)
    {
        var errors = result.Compilation.GetDiagnostics().Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors.Select(static error => error.ToString())));
    }

    private static void AssertDoesNotContain(string value, string forbidden)
    {
        Assert.IsFalse(value.Contains(forbidden, StringComparison.Ordinal), $"Generated source unexpectedly contained '{forbidden}'.");
    }
}
