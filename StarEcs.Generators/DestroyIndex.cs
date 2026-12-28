using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace StarEcs.Generators;

/// <summary>
/// The methods of one compilation snapshot that can destroy entities before they return: those that call a StarEcs method that does, and those that call them in
/// turn. An interface or base method counts when an implementation does. Methods of referenced assemblies are not looked into. The calls are found by name
/// first, so only the few that matter are bound.
/// </summary>
internal sealed class DestroyIndex
{
    private readonly Lazy<HashSet<ISymbol>> _methods;

    internal DestroyIndex(Compilation compilation) => _methods = new(() => FindMethods(compilation));

    internal bool Destroys(IMethodSymbol method) => IsDestroy(method) || _methods.Value.Contains(method.OriginalDefinition);

    /// <summary>
    /// Whether this is one of the StarEcs methods that destroy entities before they return. A buffered destroy and one that a destructor queues happen later.
    /// </summary>
    private static bool IsDestroy(IMethodSymbol method) => method switch
    {
        { Name: "Destroy" or "Replay" } when StarEcsSymbols.IsStarEcsType(method.ContainingType, "Ecs", 0) => true,
        { Name: "Replay" } => StarEcsSymbols.IsStarEcsType(method.ContainingType, "MutationBuffer", 1),
        { Name: "RunTick" } => StarEcsSymbols.IsStarEcsType(method.ContainingType, "UpdateRuntime", 0),
        _ => false,
    };

    private static HashSet<ISymbol> FindMethods(Compilation compilation)
    {
        var calls = compilation.SyntaxTrees.SelectMany(static tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            .ToLookup(static call => GetName(call.Expression));
        var methods = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var names = new Queue<string>(["Destroy", "Replay", "RunTick"]);
        while (names.Count != 0)
        {
            // A name is looked at again whenever another method with that name turns out to destroy.
            foreach (var call in calls[names.Dequeue()])
            {
                var model = compilation.GetSemanticModel(call.SyntaxTree);
                if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol called || !IsDestroy(called) && !methods.Contains(called.OriginalDefinition) ||
                    FindContainingMethod(call, model) is not { } method)
                    continue;
                foreach (var found in LivenessPromises.FindBaseMethods(method).Prepend(method))
                    if (methods.Add(found)) names.Enqueue(found.Name);
            }
        }

        return methods;
    }

    private static string GetName(ExpressionSyntax called) => called switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => "",
    };

    /// <summary>The method or local function that the call is written in, also inside a lambda, which is taken to run where it is written.</summary>
    private static IMethodSymbol? FindContainingMethod(SyntaxNode call, SemanticModel model) =>
        call.Ancestors().FirstOrDefault(static node => node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax) is { } declaration
            ? model.GetDeclaredSymbol(declaration) as IMethodSymbol
            : null;
}
