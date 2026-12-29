using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace StarEcs.Generators;

/// <summary>
/// Checks each manager, its update methods and what its constructor gets from the <c>ManagerBag</c>. The update runtime checks the same rules again when it is
/// created, together with those that need every listed assembly.
/// </summary>
internal static class ManagerRules
{
    /// <summary>A type that carries a manager attribute or has an update method is a manager, so a forgotten <c>[IsManager]</c> is reported as well.</summary>
    internal static void AnalyzeManager(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var isMarked = IsMarked(type);
        if (!isMarked && !type.GetAttributes().Any(StarEcsSymbols.IsRequiresManagerAttribute) &&
            !type.GetMembers().OfType<IMethodSymbol>().Any(static method => method.GetAttributes().Any(StarEcsSymbols.IsUpdatesInAttribute)))
            return;

        var violation = type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || StarEcsSymbols.IsInGenericType(type) ? "it must be a concrete, non-generic class"
            : !isMarked ? "it must be marked [IsManager]"
            : !type.InstanceConstructors.Any(static constructor => TakesOne(constructor, "ManagerBag")) ? "it needs a constructor that takes one ManagerBag"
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

    /// <summary>
    /// The bag hands a manager only the managers it declares, but only while it constructs that manager. So this looks at the constructor and at the initializers
    /// that run with it, and leaves out lambdas and local functions, which may run later.
    /// </summary>
    internal static void AnalyzeGet(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        if (call.TargetMethod is not { Name: "Get", TypeArguments.Length: 1 } get || !StarEcsSymbols.IsStarEcsType(get.ContainingType, "ManagerBag", 0) ||
            get.TypeArguments[0] is not INamedTypeSymbol { TypeKind: not TypeKind.Error } requested || call.Instance is not IParameterReferenceOperation ||
            context.ContainingSymbol is not ({ IsStatic: false } and (IMethodSymbol { MethodKind: MethodKind.Constructor } or IFieldSymbol or IPropertySymbol)) ||
            context.ContainingSymbol.ContainingType is not { } manager || !IsMarked(manager))
            return;

        for (var parent = call.Parent; parent is not null; parent = parent.Parent)
            if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation) return;

        if (manager.GetAttributes().Where(StarEcsSymbols.IsRequiresManagerAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
            .Any(declared => SymbolEqualityComparer.Default.Equals(declared, requested)))
            return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UndeclaredManager, call.Syntax.GetLocation(), manager.ToDisplayString(), requested.ToDisplayString()));
    }

    private static bool IsMarked(INamedTypeSymbol type) => type.GetAttributes().Any(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "IsManagerAttribute"));

    private static bool TakesOne(IMethodSymbol method, string type) =>
        method.Parameters.Length == 1 && method.Parameters[0].RefKind == RefKind.None && StarEcsSymbols.IsStarEcsType(method.Parameters[0].Type, type, 0);

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;
}
