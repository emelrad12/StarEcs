using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace StarEcs.Generators;

/// <summary>
/// Checks each manager and its update methods. The update runtime checks the same rules again when it is created, together with those that need every listed
/// assembly.
/// </summary>
internal static class ManagerRules
{
    /// <summary>A type that has an update method is a manager, so a forgotten base class is reported as well. An abstract class without one is only what managers have in common.</summary>
    internal static void AnalyzeManager(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var isManager = IsManager(type);
        if ((!isManager || type.IsAbstract) && !type.GetMembers().OfType<IMethodSymbol>().Any(static method => method.GetAttributes().Any(StarEcsSymbols.IsUpdatesInAttribute))) return;

        var violation = type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || StarEcsSymbols.IsInGenericType(type) ? "it must be a concrete, non-generic class"
            : !isManager ? "it must derive from Manager"
            : !IsFromHost(type) && type.InstanceConstructors.Count(static constructor => constructor.Parameters.All(static parameter => parameter.RefKind == RefKind.None && IsManager(parameter.Type))) != 1
                ? "it needs one constructor that takes only managers"
            : null;
        if (violation is not null) context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidManager, GetLocation(type), type.ToDisplayString(), violation));
    }

    internal static void AnalyzeUpdateMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.GetAttributes().FirstOrDefault(StarEcsSymbols.IsUpdatesInAttribute) is not { } updatesIn) return;

        if (method.IsStatic || method.Arity != 0 || method.IsAsync || !method.ReturnsVoid || !TakesOne(method, "UpdateContext"))
            Report("it must be an instance, non-generic, non-async void method that takes one UpdateContext", GetLocation(method));

        // An attribute whose argument does not compile has no stage to read.
        if (updatesIn.ConstructorArguments.Length == 0 || updatesIn.ConstructorArguments[0].Kind == TypedConstantKind.Error) return;
        var stage = updatesIn.ConstructorArguments[0].Value as ITypeSymbol;
        if (stage is not null && (stage.TypeKind == TypeKind.Error || stage.GetAttributes().Any(StarEcsSymbols.IsStageAttribute))) return;
        Report(stage is null ? "it updates in a null stage" : $"it updates in '{stage.ToDisplayString()}', which is not a stage; mark it [IsStage], or relate it to a stage",
            updatesIn.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? GetLocation(method));

        void Report(string violation, Location location) => context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidUpdateMethod, location, method.ToDisplayString(), violation));
    }

    private static bool IsManager(ITypeSymbol type) => DerivesFrom(type, "Manager");

    /// <summary>Whether only the host makes the manager, so that its constructor is the host's own matter.</summary>
    private static bool IsFromHost(ITypeSymbol type) => DerivesFrom(type, "HostManager");

    private static bool DerivesFrom(ITypeSymbol type, string name)
    {
        for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
            if (StarEcsSymbols.IsStarEcsType(parent, name, 0)) return true;
        return false;
    }

    private static bool TakesOne(IMethodSymbol method, string type) =>
        method.Parameters.Length == 1 && method.Parameters[0].RefKind == RefKind.None && StarEcsSymbols.IsStarEcsType(method.Parameters[0].Type, type, 0);

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;
}
