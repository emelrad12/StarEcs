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
    /// <summary>A type that has an update method is a manager, so a forgotten <c>[IsManager]</c> is reported as well.</summary>
    internal static void AnalyzeManager(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var isMarked = IsMarked(type);
        if (!isMarked && !type.GetMembers().OfType<IMethodSymbol>().Any(static method => method.GetAttributes().Any(StarEcsSymbols.IsUpdatesInAttribute))) return;

        var violation = type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || StarEcsSymbols.IsInGenericType(type) ? "it must be a concrete, non-generic class"
            : !isMarked ? "it must be marked [IsManager]"
            : !IsFromHost(type) && type.InstanceConstructors.Count(static constructor => constructor.Parameters.All(IsManagerOrHooks)) != 1
                ? "it needs one constructor that takes only managers and Hooks"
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

    private static bool IsMarked(ITypeSymbol type) => type.GetAttributes().Any(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "IsManagerAttribute"));

    /// <summary>Whether the type is marked <c>[IsManager(FromHost = true)]</c>. Only the host makes such a manager, so its constructor is the host's own matter.</summary>
    private static bool IsFromHost(ITypeSymbol type) => type.GetAttributes().Any(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "IsManagerAttribute") &&
        attribute.NamedArguments.Any(static argument => argument.Key == "FromHost" && argument.Value.Value is true));

    private static bool IsManagerOrHooks(IParameterSymbol parameter) =>
        parameter.RefKind == RefKind.None && (IsMarked(parameter.Type) || StarEcsSymbols.IsStarEcsType(parameter.Type, "Hooks", 0));

    private static bool TakesOne(IMethodSymbol method, string type) =>
        method.Parameters.Length == 1 && method.Parameters[0].RefKind == RefKind.None && StarEcsSymbols.IsStarEcsType(method.Parameters[0].Type, type, 0);

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;
}
