using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>
/// Proves component and tag membership for one compilation snapshot. Tags follow the same paths through <c>[WithTag]</c>.
/// An archetype has a component when:
/// <list type="bullet">
/// <item>the component is marked <c>[Component]</c> and its own <c>[PartOf]</c> names the archetype;</item>
/// <item>the archetype's own <c>[WithComponent]</c> declarations, or its <c>[WithGroup]</c> declarations expanded, include it;</item>
/// <item>a group whose <c>[PartOf]</c> names the archetype includes it, where such groups are found in the compiling assembly and in every referenced
/// assembly that uses StarEcs;</item>
/// <item>a component that the archetype has in one of these ways names it in <c>[Needs]</c>, directly, through a group or through another such component;</item>
/// <item>its own <c>[PartOf]</c>, or that of a group that includes it, names a component that the archetype has in one of these ways.</item>
/// </list>
/// When an expansion meets a group cycle, the proof reports the cycle instead of a result that a partial expansion could get wrong.
/// </summary>
internal sealed class MembershipIndex(Compilation compilation)
{
    // Referenced assemblies are summarized once, not once per snapshot. Roslyn reuses a metadata assembly symbol across snapshots while its reference
    // is unchanged, so an edit does not rescan it, and a changed reference brings a new symbol and a new summary. A summary holds only names.
    private static readonly ConditionalWeakTable<IAssemblySymbol, AssemblyExtensions> ReferencedExtensions = new();

    private readonly object _sync = new();
    private readonly Dictionary<INamedTypeSymbol, Expansion> _expansions = new(SymbolEqualityComparer.Default);
    private Dictionary<string, List<INamedTypeSymbol>>? _extensionsByTarget;

    /// <summary>
    /// The diagnostic for a component or tag that the archetype does not provably have, or null when it has it: a group cycle's own diagnostic, otherwise the
    /// one <paramref name="createUnproven"/> makes. A <c>[Tag]</c> type is never a component and any other type never a tag, and a <c>[PartOf]</c> type is a
    /// component only when marked <c>[Component]</c>.
    /// </summary>
    internal Diagnostic? GetViolation(INamedTypeSymbol archetype, INamedTypeSymbol member, bool isTag, Location location, Func<Diagnostic> createUnproven)
    {
        if (StarEcsSymbols.IsTag(member) != isTag) return createUnproven();

        // [PartOf] only declares membership; it makes a component only beside [Component].
        if ((isTag || StarEcsSymbols.IsComponent(member)) && member.GetAttributes().Where(StarEcsSymbols.IsPartOfAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
            .Any(target => SymbolEqualityComparer.Default.Equals(target, archetype)))
            return null;

        Expansion expansion;
        lock (_sync) expansion = Expand(archetype);

        if (expansion.Cycle is { } cycle) return Diagnostic.Create(Diagnostics.GroupCycle, location, member.ToDisplayString(), archetype.ToDisplayString(), cycle);
        return (isTag ? expansion.Tags : expansion.Components).Contains(member) ? null : createUnproven();
    }

    /// <summary>
    /// The components and tags that declarations and groups bring to the archetype, or to the group itself, each once. Members that only their own
    /// <c>[PartOf]</c> brings are left out, and so are types in the wrong role. A group cycle leaves the expansion unknown, so nothing is returned.
    /// </summary>
    internal ImmutableArray<INamedTypeSymbol> GetContributedMembers(INamedTypeSymbol archetype)
    {
        lock (_sync)
        {
            var expansion = Expand(archetype);
            return expansion.Cycle is not null
                ? ImmutableArray<INamedTypeSymbol>.Empty
                : expansion.Contributions.Select(static contribution => contribution.Member).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToImmutableArray();
        }
    }

    /// <summary>A description of every path by which the member reaches the archetype: a declaration, a chain of groups or a <c>[PartOf]</c>.</summary>
    internal ImmutableArray<string> GetPaths(INamedTypeSymbol archetype, INamedTypeSymbol member)
    {
        var own = member.GetAttributes().Where(StarEcsSymbols.IsPartOfAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
            .Where(target => SymbolEqualityComparer.Default.Equals(target, archetype)).Select(static _ => "its [PartOf]");
        lock (_sync)
        {
            return Expand(archetype).Contributions.Where(contribution => SymbolEqualityComparer.Default.Equals(contribution.Member, member))
                .Select(static contribution => contribution.Path ?? "its own declaration").Concat(own).ToImmutableArray();
        }
    }

    private Expansion Expand(INamedTypeSymbol archetype)
    {
        if (_expansions.TryGetValue(archetype, out var cached)) return cached;

        var expansion = new Expansion();
        var path = new List<INamedTypeSymbol>();
        AddDeclaration(archetype, expansion, path, description: null);
        var extensions = GetExtensions(archetype);
        foreach (var group in extensions.Where(StarEcsSymbols.IsComponentGroup)) AddGroup(group, expansion, path, $"group {group.ToDisplayString()}'s [PartOf]");
        AddNeeds(expansion, extensions.Where(StarEcsSymbols.IsComponent));

        _expansions.Add(archetype, expansion);
        return expansion;
    }

    /// <summary>
    /// Adds what the owner declares. <paramref name="path"/> holds the groups being expanded, and <paramref name="description"/> says how the owner was reached,
    /// or is null for the archetype itself.
    /// </summary>
    private static void AddDeclaration(INamedTypeSymbol owner, Expansion expansion, List<INamedTypeSymbol> path, string? description)
    {
        foreach (var attribute in owner.GetAttributes())
        {
            if (StarEcsSymbols.IsStarEcsAttribute(attribute, "WithComponentAttribute"))
                foreach (var component in StarEcsSymbols.GetTypeArguments(attribute).OfType<INamedTypeSymbol>()) expansion.AddComponent(component, description);
            else if (StarEcsSymbols.IsStarEcsAttribute(attribute, "WithTagAttribute"))
                foreach (var tag in StarEcsSymbols.GetTypeArguments(attribute).OfType<INamedTypeSymbol>()) expansion.AddTag(tag, description);
            else if (StarEcsSymbols.IsStarEcsAttribute(attribute, "WithGroupAttribute"))
            {
                foreach (var group in StarEcsSymbols.GetTypeArguments(attribute).OfType<INamedTypeSymbol>())
                    AddGroup(group, expansion, path, (description is null ? "group " : description + " via group ") + group.ToDisplayString());
            }
        }
    }

    private static void AddGroup(INamedTypeSymbol group, Expansion expansion, List<INamedTypeSymbol> path, string description)
    {
        var start = path.FindIndex(candidate => SymbolEqualityComparer.Default.Equals(candidate, group));
        if (start >= 0)
        {
            expansion.Cycle ??= string.Join(" -> ", path.Skip(start).Append(group).Select(static member => member.ToDisplayString()));
            return;
        }

        path.Add(group);
        AddDeclaration(group, expansion, path, description);
        path.RemoveAt(path.Count - 1);
    }

    /// <summary>
    /// Adds what the components need and what is part of them, and the same for what that adds. It only fills gaps, so it is no path by which a member reaches the
    /// archetype. <paramref name="extensions"/> are the components that their own <c>[PartOf]</c> brings, which the expansion itself does not hold.
    /// </summary>
    private void AddNeeds(Expansion expansion, IEnumerable<INamedTypeSymbol> extensions)
    {
        var waiting = new Stack<INamedTypeSymbol>(expansion.Components.Concat(extensions));
        while (waiting.Count > 0)
        {
            var owner = waiting.Pop();
            foreach (var needed in owner.GetAttributes().Where(StarEcsSymbols.IsNeedsAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
                .OfType<INamedTypeSymbol>().Concat(GetExtensions(owner)))
            {
                var members = new Expansion();
                if (StarEcsSymbols.IsComponentGroup(needed)) AddGroup(needed, members, [], "its [Needs]");
                else if (StarEcsSymbols.IsTag(needed)) members.AddTag(needed, null);
                else members.AddComponent(needed, null);

                expansion.Cycle ??= members.Cycle;
                expansion.Tags.UnionWith(members.Tags);
                foreach (var component in members.Components.Where(expansion.Components.Add)) waiting.Push(component);
            }
        }
    }

    /// <summary>The groups, components and tags whose <c>[PartOf]</c> names the archetype or component.</summary>
    private List<INamedTypeSymbol> GetExtensions(INamedTypeSymbol target) =>
        GetExtensionsByTarget().TryGetValue(StarEcsSymbols.GetFullMetadataName(target), out var extensions) ? extensions : [];

    /// <summary>
    /// The groups, components and tags whose <c>[PartOf]</c> names each archetype or component, keyed by its full metadata name. The compiling assembly is
    /// read on first use in this snapshot; every referenced assembly that uses StarEcs comes from its cached summary, resolved through that assembly.
    /// </summary>
    private Dictionary<string, List<INamedTypeSymbol>> GetExtensionsByTarget()
    {
        if (_extensionsByTarget is not null) return _extensionsByTarget;

        var extensionsByTarget = new Dictionary<string, List<INamedTypeSymbol>>(StringComparer.Ordinal);
        AddExtensions(extensionsByTarget, compilation.Assembly, ReadExtensions(compilation.Assembly));
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols.Where(UsesStarEcs))
            AddExtensions(extensionsByTarget, assembly, ReferencedExtensions.GetValue(assembly, ReadExtensions));
        return _extensionsByTarget = extensionsByTarget;
    }

    private static void AddExtensions(Dictionary<string, List<INamedTypeSymbol>> extensionsByTarget, IAssemblySymbol assembly, AssemblyExtensions extensions)
    {
        foreach (var (target, extensionName) in extensions.Entries)
        {
            // The name was read from this assembly, so it always resolves; an extension that did not would only make proofs fail, never pass.
            if (assembly.GetTypeByMetadataName(extensionName) is not { } extension) continue;
            if (!extensionsByTarget.TryGetValue(target, out var targetExtensions)) extensionsByTarget.Add(target, targetExtensions = []);
            targetExtensions.Add(extension);
        }
    }

    /// <summary>Each of the assembly's groups, components and tags with each archetype or component that its <c>[PartOf]</c> names, as full metadata names.</summary>
    private static AssemblyExtensions ReadExtensions(IAssemblySymbol assembly)
    {
        var entries = ImmutableArray.CreateBuilder<(string Target, string Extension)>();
        foreach (var type in GetTypes(assembly.GlobalNamespace))
        {
            // [PartOf] only declares membership, so without a role it adds nothing.
            if (!StarEcsSymbols.IsComponentGroup(type) && !StarEcsSymbols.IsComponent(type) && !StarEcsSymbols.IsTag(type)) continue;
            var extension = StarEcsSymbols.GetFullMetadataName(type);
            foreach (var target in type.GetAttributes().Where(StarEcsSymbols.IsPartOfAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute))
                .OfType<INamedTypeSymbol>())
                entries.Add((StarEcsSymbols.GetFullMetadataName(target), extension));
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
                foreach (var type in GetTypes(nested)) yield return type;
            else if (member is INamedTypeSymbol type)
            {
                yield return type;
                foreach (var inner in GetTypes(type)) yield return inner;
            }
        }
    }

    private sealed class AssemblyExtensions(ImmutableArray<(string Target, string Extension)> entries)
    {
        internal ImmutableArray<(string Target, string Extension)> Entries { get; } = entries;
    }

    private sealed class Expansion
    {
        internal HashSet<INamedTypeSymbol> Components { get; } = new(SymbolEqualityComparer.Default);

        internal HashSet<INamedTypeSymbol> Tags { get; } = new(SymbolEqualityComparer.Default);

        /// <summary>
        /// Every path to every member, so a member reached twice is here twice. The path is null for the owner's own declaration. A type named in the wrong role
        /// contributes nothing.
        /// </summary>
        internal List<(INamedTypeSymbol Member, string? Path)> Contributions { get; } = [];

        internal string? Cycle { get; set; }

        internal void AddComponent(INamedTypeSymbol component, string? path)
        {
            Components.Add(component);
            if (StarEcsSymbols.IsComponent(component)) Contributions.Add((component, path));
        }

        internal void AddTag(INamedTypeSymbol tag, string? path)
        {
            Tags.Add(tag);
            if (StarEcsSymbols.IsTag(tag)) Contributions.Add((tag, path));
        }
    }
}
