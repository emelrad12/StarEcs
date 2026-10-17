using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>The outcome of proving that an archetype has a component.</summary>
internal enum MembershipProof
{
    Proven,
    NotProven,
    GroupCycle,
}

public sealed partial class EcsGenerator
{
    /// <summary>
    /// Proves component membership for one compilation (D17). An archetype has a component when:
    /// <list type="bullet">
    /// <item>the component's own <c>[PartOf]</c> names the archetype;</item>
    /// <item>the archetype's own <c>[WithComponent]</c> declarations, or its <c>[WithGroup]</c> declarations expanded, include it;</item>
    /// <item>a group whose <c>[PartOf]</c> names the archetype includes it, where such groups are found in the compiling assembly and in every referenced
    /// assembly that uses StarEcs.</item>
    /// </list>
    /// When an expansion meets a group cycle, the proof reports the cycle instead of a result that a partial expansion could get wrong (D28).
    /// </summary>
    private sealed class MembershipIndex(Compilation compilation)
    {
        private readonly object _sync = new();
        private readonly Dictionary<INamedTypeSymbol, Expansion> _expansions = new(SymbolEqualityComparer.Default);
        private Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>>? _groupsByTarget;

        internal MembershipProof Prove(INamedTypeSymbol archetype, INamedTypeSymbol component, out string? cycle)
        {
            cycle = null;
            if (component.GetAttributes().Where(IsComponentAttribute).SelectMany(static attribute => GetTypeArguments(attribute))
                .Any(target => SymbolEqualityComparer.Default.Equals(target, archetype)))
            {
                return MembershipProof.Proven;
            }

            Expansion expansion;
            lock (_sync)
            {
                expansion = Expand(archetype);
            }

            cycle = expansion.Cycle;
            if (cycle is not null)
            {
                return MembershipProof.GroupCycle;
            }

            return expansion.Components.Contains(component) ? MembershipProof.Proven : MembershipProof.NotProven;
        }

        private Expansion Expand(INamedTypeSymbol archetype)
        {
            if (_expansions.TryGetValue(archetype, out var cached))
            {
                return cached;
            }

            var expansion = new Expansion();
            var path = new List<INamedTypeSymbol>();
            AddDeclaration(archetype, expansion, path);
            if (GetGroupsByTarget().TryGetValue(archetype, out var groups))
            {
                foreach (var group in groups)
                {
                    AddGroup(group, expansion, path);
                }
            }

            _expansions.Add(archetype, expansion);
            return expansion;
        }

        private static void AddDeclaration(INamedTypeSymbol owner, Expansion expansion, List<INamedTypeSymbol> path)
        {
            foreach (var attribute in owner.GetAttributes())
            {
                if (IsStarEcsAttribute(attribute, "WithComponentAttribute"))
                {
                    foreach (var component in GetTypeArguments(attribute).OfType<INamedTypeSymbol>())
                    {
                        expansion.Components.Add(component);
                    }
                }
                else if (IsStarEcsAttribute(attribute, "WithGroupAttribute"))
                {
                    foreach (var group in GetTypeArguments(attribute).OfType<INamedTypeSymbol>())
                    {
                        AddGroup(group, expansion, path);
                    }
                }
            }
        }

        private static void AddGroup(INamedTypeSymbol group, Expansion expansion, List<INamedTypeSymbol> path)
        {
            var start = path.FindIndex(candidate => SymbolEqualityComparer.Default.Equals(candidate, group));
            if (start >= 0)
            {
                expansion.Cycle ??= string.Join(" -> ", path.Skip(start).Append(group).Select(static member => member.ToDisplayString()));
                return;
            }

            path.Add(group);
            AddDeclaration(group, expansion, path);
            path.RemoveAt(path.Count - 1);
        }

        /// <summary>Groups whose <c>[PartOf]</c> names each archetype, from the compiling assembly and every referenced assembly that uses StarEcs.</summary>
        private Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> GetGroupsByTarget()
        {
            if (_groupsByTarget is not null)
            {
                return _groupsByTarget;
            }

            _groupsByTarget = new(SymbolEqualityComparer.Default);
            var assemblies = compilation.SourceModule.ReferencedAssemblySymbols
                .Where(static assembly => assembly.Modules.Any(static module => module.ReferencedAssemblySymbols.Any(static reference => reference.Name == "StarEcs")))
                .Prepend(compilation.Assembly);
            foreach (var assembly in assemblies)
            {
                foreach (var type in GetTypes(assembly.GlobalNamespace))
                {
                    if (!type.GetAttributes().Any(static attribute => IsStarEcsAttribute(attribute, "ComponentGroupAttribute")))
                    {
                        continue;
                    }

                    foreach (var target in type.GetAttributes().Where(IsComponentAttribute).SelectMany(static attribute => GetTypeArguments(attribute)).OfType<INamedTypeSymbol>())
                    {
                        if (!_groupsByTarget.TryGetValue(target, out var groups))
                        {
                            groups = [];
                            _groupsByTarget.Add(target, groups);
                        }

                        groups.Add(type);
                    }
                }
            }

            return _groupsByTarget;
        }

        private static IEnumerable<INamedTypeSymbol> GetTypes(INamespaceOrTypeSymbol container)
        {
            foreach (var member in container.GetMembers())
            {
                if (member is INamespaceSymbol nested)
                {
                    foreach (var type in GetTypes(nested))
                    {
                        yield return type;
                    }
                }
                else if (member is INamedTypeSymbol type)
                {
                    yield return type;
                    foreach (var inner in GetTypes(type))
                    {
                        yield return inner;
                    }
                }
            }
        }

        private sealed class Expansion
        {
            internal HashSet<INamedTypeSymbol> Components { get; } = new(SymbolEqualityComparer.Default);

            internal string? Cycle { get; set; }
        }
    }

    private static bool IsStarEcsAttribute(AttributeData attribute, string metadataName) =>
        attribute.AttributeClass is { } attributeClass && attributeClass.MetadataName == metadataName && attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs";
}
