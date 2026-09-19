using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

internal static class Diagnostics
{
    private const string Category = "StarEcs.Schema";

    internal static readonly DiagnosticDescriptor InvalidArchetype = new("SECS001", "Invalid archetype declaration", "Archetype '{0}' is invalid: {1}", Category, DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidComponent = new("SECS002", "Invalid component declaration", "Component '{0}' is invalid: {1}", Category, DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidArchetypeTarget = new("SECS003", "Component target is not an archetype",
        "Component '{0}' targets '{1}', which is not a valid source archetype", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DuplicateMembership = new("SECS004", "Duplicate component membership",
        "Component '{0}' declares membership in archetype '{1}' more than once", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ComponentMembership = new("SECS005", "Component does not belong to entity archetype",
        "Component '{0}' cannot be accessed through archetype '{1}' because membership cannot be proven", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidQuery = new("SECS006", "Invalid query callback", "Query callback '{0}' is invalid: {1}", Category,
        DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidQueryTarget = new("SECS007", "Query target is not an archetype",
        "Query callback '{0}' targets '{1}', which is not a valid archetype", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidQueryParameter = new("SECS008", "Invalid query parameter", "Parameter '{1}' on query callback '{0}' is invalid: {2}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DuplicateQueryComponent = new("SECS009", "Duplicate query component",
        "Query callback '{0}' binds component '{1}' more than once", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
