using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>The outcome of proving that an archetype has a component.</summary>
internal enum MembershipProof
{
    Proven,
    NotProven,
    GroupCycle,
}

/// <summary>
/// Proves component and tag membership for one compilation snapshot (D17, entity tags spec P3). Tags follow the same paths through <c>[WithTag]</c>.
/// An archetype has a component when:
/// <list type="bullet">
/// <item>the component is marked <c>[Component]</c> and its own <c>[PartOf]</c> names the archetype;</item>
/// <item>the archetype's own <c>[WithComponent]</c> declarations, or its <c>[WithGroup]</c> declarations expanded, include it;</item>
/// <item>a group whose <c>[PartOf]</c> names the archetype includes it, where such groups are found in the compiling assembly and in every referenced
/// assembly that uses StarEcs.</item>
/// </list>
/// When an expansion meets a group cycle, the proof reports the cycle instead of a result that a partial expansion could get wrong (D28).
/// </summary>
internal sealed class MembershipIndex(Compilation compilation)
{
    // Referenced assemblies are summarized once, not once per snapshot (I7). Roslyn reuses a metadata assembly symbol across snapshots while its reference
    // is unchanged, so an edit does not rescan it, and a changed reference brings a new symbol and a new summary. A summary holds only names.
    private static readonly ConditionalWeakTable<IAssemblySymbol, AssemblyGroups> ReferencedGroups = new();

    private readonly object _sync = new();
    private readonly Dictionary<INamedTypeSymbol, Expansion> _expansions = new(SymbolEqualityComparer.Default);
    private Dictionary<string, List<INamedTypeSymbol>>? _groupsByTarget;

    /// <summary>Proves that the archetype has the component. A <c>[Tag]</c> type is never a component, and a <c>[PartOf]</c> type is one only when marked <c>[Component]</c>.</summary>
    internal MembershipProof Prove(INamedTypeSymbol archetype, INamedTypeSymbol component, out string? cycle) => ProveMember(archetype, component, isTag: false, out cycle);

    /// <summary>Proves that the archetype declares the tag, through the same paths as components (entity tags spec P3). A type not marked <c>[Tag]</c> is never a tag.</summary>
    internal MembershipProof ProveTag(INamedTypeSymbol archetype, INamedTypeSymbol tag, out string? cycle) => ProveMember(archetype, tag, isTag: true, out cycle);

    private MembershipProof ProveMember(INamedTypeSymbol archetype, INamedTypeSymbol member, bool isTag, out string? cycle)
    {
        cycle = null;
        if (StarEcsSymbols.IsTag(member) != isTag)
        {
            return MembershipProof.NotProven;
        }

        // [PartOf] only declares membership; it makes a component only beside [Component] (columnar components spec D15, C9).
        if ((isTag || StarEcsSymbols.IsComponent(member)) && member.GetAttributes().Where(StarEcsSymbols.IsPartOfAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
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

        return (isTag ? expansion.Tags : expansion.Components).Contains(member) ? MembershipProof.Proven : MembershipProof.NotProven;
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
        if (GetGroupsByTarget().TryGetValue(StarEcsSymbols.GetFullMetadataName(archetype), out var groups))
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
            if (StarEcsSymbols.IsStarEcsAttribute(attribute, "WithComponentAttribute"))
            {
                foreach (var component in StarEcsSymbols.GetTypeArguments(attribute).OfType<INamedTypeSymbol>())
                {
                    expansion.Components.Add(component);
                }
            }
            else if (StarEcsSymbols.IsStarEcsAttribute(attribute, "WithTagAttribute"))
            {
                foreach (var tag in StarEcsSymbols.GetTypeArguments(attribute).OfType<INamedTypeSymbol>())
                {
                    expansion.Tags.Add(tag);
                }
            }
            else if (StarEcsSymbols.IsStarEcsAttribute(attribute, "WithGroupAttribute"))
            {
                foreach (var group in StarEcsSymbols.GetTypeArguments(attribute).OfType<INamedTypeSymbol>())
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

    /// <summary>
    /// Groups whose <c>[PartOf]</c> names each archetype, keyed by the archetype's full metadata name. The compiling assembly is read on first use in this
    /// snapshot; every referenced assembly that uses StarEcs comes from its cached summary, resolved through that assembly.
    /// </summary>
    private Dictionary<string, List<INamedTypeSymbol>> GetGroupsByTarget()
    {
        if (_groupsByTarget is not null)
        {
            return _groupsByTarget;
        }

        var groupsByTarget = new Dictionary<string, List<INamedTypeSymbol>>(StringComparer.Ordinal);
        AddGroups(groupsByTarget, compilation.Assembly, ReadGroups(compilation.Assembly));
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols.Where(UsesStarEcs))
        {
            AddGroups(groupsByTarget, assembly, ReferencedGroups.GetValue(assembly, ReadGroups));
        }

        return _groupsByTarget = groupsByTarget;
    }

    private static void AddGroups(Dictionary<string, List<INamedTypeSymbol>> groupsByTarget, IAssemblySymbol assembly, AssemblyGroups groups)
    {
        foreach (var (target, groupName) in groups.Entries)
        {
            // The name was read from this assembly, so it always resolves; a group that did not would only make proofs fail, never pass.
            if (assembly.GetTypeByMetadataName(groupName) is not { } group)
            {
                continue;
            }

            if (!groupsByTarget.TryGetValue(target, out var targetGroups))
            {
                targetGroups = [];
                groupsByTarget.Add(target, targetGroups);
            }

            targetGroups.Add(group);
        }
    }

    /// <summary>Each of the assembly's component groups with each archetype its <c>[PartOf]</c> names, as full metadata names.</summary>
    private static AssemblyGroups ReadGroups(IAssemblySymbol assembly)
    {
        var entries = ImmutableArray.CreateBuilder<(string Target, string Group)>();
        foreach (var type in GetTypes(assembly.GlobalNamespace))
        {
            if (!type.GetAttributes().Any(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "ComponentGroupAttribute")))
            {
                continue;
            }

            var group = StarEcsSymbols.GetFullMetadataName(type);
            foreach (var target in type.GetAttributes().Where(StarEcsSymbols.IsPartOfAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
                .OfType<INamedTypeSymbol>())
            {
                entries.Add((StarEcsSymbols.GetFullMetadataName(target), group));
            }
        }

        return new(entries.ToImmutable());
    }

    private static bool UsesStarEcs(IAssemblySymbol assembly) =>
        assembly.Modules.Any(static module => module.ReferencedAssemblySymbols.Any(static reference => reference.Name == "StarEcs"));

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

    private sealed class AssemblyGroups(ImmutableArray<(string Target, string Group)> entries)
    {
        internal ImmutableArray<(string Target, string Group)> Entries { get; } = entries;
    }

    private sealed class Expansion
    {
        internal HashSet<INamedTypeSymbol> Components { get; } = new(SymbolEqualityComparer.Default);

        internal HashSet<INamedTypeSymbol> Tags { get; } = new(SymbolEqualityComparer.Default);

        internal string? Cycle { get; set; }
    }
}
