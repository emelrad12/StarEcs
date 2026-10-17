using System.Reflection;

namespace StarEcs;

/// <summary>Settings that affect StarEcs globally, passed to <see cref="Ecs.Initialize(EcsSettings)"/>.</summary>
public sealed class EcsSettings
{
    /// <summary>The game and mod assemblies the host's mod loader lists. StarEcs never looks at assemblies outside this list.</summary>
    public required IReadOnlyList<Assembly> Assemblies { get; init; }

    /// <summary>The listed assemblies, rejecting a missing list, a null entry and an assembly listed twice.</summary>
    internal Assembly[] ReadAssemblies()
    {
        if (Assemblies is null) throw new ArgumentException("EcsSettings.Assemblies must list the game and mod assemblies.");
        var seen = new HashSet<Assembly>();
        foreach (Assembly? assembly in Assemblies)
        {
            if (assembly is null) throw new ArgumentException("EcsSettings.Assemblies contains a null assembly.");
            if (!seen.Add(assembly)) throw new ArgumentException($"EcsSettings.Assemblies lists {assembly.FullName} more than once.");
        }

        return [.. Assemblies];
    }
}
