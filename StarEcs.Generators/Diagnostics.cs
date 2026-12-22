using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

internal static class Diagnostics
{
    private const string Category = "StarEcs.Schema";

    internal static readonly DiagnosticDescriptor ComponentMembership = new("SECS005", "Component does not belong to entity archetype",
        "Component '{0}' cannot be accessed through archetype '{1}' because membership cannot be proven", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidQuery = new("SECS006", "Invalid query callback", "Query callback '{0}' is invalid: {1}", Category,
        DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidQueryTarget = new("SECS007", "Query target is not an archetype",
        "Query callback '{0}' targets '{1}', which is not a valid archetype: {2}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidQueryParameter = new("SECS008", "Invalid query parameter", "Parameter '{1}' on query callback '{0}' is invalid: {2}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DuplicateQueryComponent = new("SECS009", "Duplicate query component",
        "Query callback '{0}' binds component '{1}' more than once", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor RepeatedAttributeType = new("SECS011", "Repeated attribute type", "'{0}' names type '{1}' more than once in {2}", Category,
        DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor GroupCycle = new("SECS013", "Component group cycle",
        "Membership of '{0}' in archetype '{1}' cannot be proven because component groups form a cycle: {2}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidWithout = new("SECS014", "Invalid [Without]", "Query callback '{0}' has an invalid [Without]: {1}", Category,
        DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor TagMembership = new("SECS015", "Tag does not belong to entity archetype",
        "Tag '{0}' cannot be accessed through archetype '{1}' because membership cannot be proven", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidTagFilter = new("SECS016", "Invalid tag filter", "'{0}' has an invalid tag filter: {1}", Category,
        DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ColumnarNotPartial = new("SECS017", "Columnar component is not partial",
        "Columnar component '{0}' needs its generated views, so '{1}' must be declared partial", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ColumnarStructWay = new("SECS018", "Columnar component used as a struct",
        "Columnar component '{0}' stores one column per field, so it has no single struct to {1}; {2}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ColumnarViewForm = new("SECS019", "Columnar view in the wrong query form",
        "Parameter '{1}' on query callback '{0}' takes {2}, which a {3} cannot pass; take {4}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
