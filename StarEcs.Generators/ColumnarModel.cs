using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>
/// Everything the generator emits for one columnar component (columnar components spec D3, C3–C6, R3, R6), as value-equal data so an unchanged component is
/// not regenerated (I3). Type names are fully qualified with <c>global::</c>.
/// </summary>
/// <param name="HintName">The generated file's name, from the component's full metadata name.</param>
/// <param name="Namespace">The component's namespace, empty for the global namespace.</param>
/// <param name="TypeDeclarations">The partial declaration of each containing type and then the component, outermost first.</param>
/// <param name="Component">The component's fully qualified name.</param>
/// <param name="Columns">Its columns in declaration order, each with its column index: its rank in the ordinal order of the field names (R2).</param>
internal sealed record ColumnarModel(string HintName, string Namespace, EquatableArray<string> TypeDeclarations, string Component, EquatableArray<ColumnModel> Columns)
{
    private const string HintNameSuffix = ".Columns.g.cs";

    // Fully qualified, keeping nullable annotations so a string? field's views are string? too.
    private static readonly SymbolDisplayFormat FieldTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// On each member of the per-entity views: a view's constructor checks every column, which puts it over the JIT's size limit for inlining by default.
    /// </summary>
    private const string Inline = "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";

    /// <summary>The names the generated members take (R5).</summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal) { "Ref", "ReadOnlyRef", "Columns", "ReadOnlyColumns", "Of", "Load", "Store" };

    /// <summary>
    /// The model of a columnar component the generator can extend: a non-generic struct declared partial with every containing type. Its columns are its public,
    /// mutable instance fields; any other field breaks a schema rule the runtime reports (C1), and the analyzer reports a missing <c>partial</c> (SECS017).
    /// </summary>
    internal static ColumnarModel? Create(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Struct || type.IsRefLikeType || StarEcsSymbols.IsInGenericType(type) || !StarEcsSymbols.IsColumnar(type) ||
            StarEcsSymbols.FindNonPartial(type) is not null)
        {
            return null;
        }

        // A field or nested type with a name the generated members take would not compile beside them; the runtime reports it instead (R5).
        if (type.GetMembers().OfType<IFieldSymbol>().Any(static field => ReservedNames.Contains(field.Name)) ||
            type.GetTypeMembers().Any(static nested => ReservedNames.Contains(nested.Name)))
        {
            return null;
        }

        var fields = type.GetMembers().OfType<IFieldSymbol>()
            .Where(static field => !field.IsStatic && !field.IsConst && !field.IsReadOnly && field.AssociatedSymbol is null && field.DeclaredAccessibility == Accessibility.Public &&
                field.Type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer))
            .ToArray();
        var ranks = fields.Select(static field => field.Name).OrderBy(static name => name, StringComparer.Ordinal).Select(static (name, rank) => (name, rank))
            .ToDictionary(static entry => entry.name, static entry => entry.rank, StringComparer.Ordinal);

        var types = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            types.Insert(0, current);
        }

        return new(
            StarEcsSymbols.GetFullMetadataName(type) + HintNameSuffix,
            StarEcsSymbols.GetNamespaceName(type),
            new(types.Select(QueryModel.GetDeclaration).ToArray()),
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            new(fields.Select(field => new ColumnModel(field.Name, field.Type.ToDisplayString(FieldTypeFormat), ranks[field.Name])).ToArray()));
    }

    /// <summary>The models with hint names made unique ignoring case, as Roslyn compares them, by <c>_2</c>, <c>_3</c>, … (query generator A2).</summary>
    internal static ImmutableArray<ColumnarModel> WithUniqueHintNames(ImmutableArray<ColumnarModel> models)
    {
        var hintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = ImmutableArray.CreateBuilder<ColumnarModel>(models.Length);
        foreach (var model in models.Distinct().OrderBy(static model => model.HintName, StringComparer.Ordinal))
        {
            var stem = model.HintName.Substring(0, model.HintName.Length - HintNameSuffix.Length);
            var name = stem;
            for (var suffix = 2; !hintNames.Add(name); suffix++)
            {
                name = stem + "_" + suffix;
            }

            unique.Add(model with { HintName = name + HintNameSuffix });
        }

        return unique.ToImmutable();
    }

    internal string Emit()
    {
        var source = new StringBuilder("#nullable enable\n\n");
        var indent = 0;
        if (Namespace.Length != 0)
        {
            source.Append("namespace ").Append(Namespace).AppendLine();
            AppendLine(source, indent++, "{");
        }

        for (var index = 0; index < TypeDeclarations.Length; index++)
        {
            var declaration = TypeDeclarations[index];
            AppendLine(source, indent, index == TypeDeclarations.Length - 1
                ? declaration + " : global::StarEcs.IColumnarComponent<" + Component + ", " + Component + ".Ref>"
                : declaration);
            AppendLine(source, indent++, "{");
        }

        EmitRef(source, indent, "Ref", "ref ", writable: true);
        source.AppendLine();
        EmitRef(source, indent, "ReadOnlyRef", "ref readonly ", writable: false);
        source.AppendLine();
        EmitColumns(source, indent, "Columns", "global::StarEcs.Column<", "ref ", "Over");
        source.AppendLine();
        EmitColumns(source, indent, "ReadOnlyColumns", "global::StarEcs.ReadOnlyColumn<", "ref readonly ", "OverReadOnly");
        source.AppendLine();
        EmitOf(source, indent);
        source.AppendLine();
        AppendLine(source, indent, "static Ref global::StarEcs.IColumnarComponent<" + Component + ", Ref>.CreateRef(global::StarEcs.ColumnSlot slot) => new(slot);");
        source.AppendLine();
        AppendLine(source, indent, Inline);
        AppendLine(source, indent, "static " + Component + " global::StarEcs.IColumnarComponent<" + Component + ", Ref>.Load(global::StarEcs.ColumnSlot slot)");
        AppendLine(source, indent++, "{");
        AppendLine(source, indent, "var __starEcsValue = default(" + Component + ");");
        foreach (var column in Columns.OrderByDescending(static column => column.Index))
        {
            AppendLine(source, indent, "__starEcsValue." + EcsGenerator.EscapeIdentifier(column.Name) + " = slot.Read<" + column.Type + ">(" + column.Index + ");");
        }

        AppendLine(source, indent, "return __starEcsValue;");
        AppendLine(source, --indent, "}");
        source.AppendLine();
        AppendLine(source, indent, Inline);
        AppendLine(source, indent, "static void global::StarEcs.IColumnarComponent<" + Component + ", Ref>.Store(global::StarEcs.ColumnSlot slot, in " + Component +
            " value) => new Ref(slot).Store(in value);");

        while (indent > 0)
        {
            AppendLine(source, --indent, "}");
        }

        return source.ToString();
    }

    /// <summary>
    /// The per-entity view (C3): a reference field into each column (D5, R3), taken once from a <c>ColumnSlot</c>. A per-entity query's visitor creates it
    /// once per word and offsets it to each slot, so the columns are looked up once per 64 slots.
    /// </summary>
    private void EmitRef(StringBuilder source, int indent, string name, string reference, bool writable)
    {
        const string unsafeType = "global::System.Runtime.CompilerServices.Unsafe";
        AppendLine(source, indent, "/// <summary>One entity's " + EscapeXml(Component) + " in its columns, for per-entity queries and bare access (columnar components spec C3).</summary>");
        AppendLine(source, indent, "public readonly ref struct " + name);
        AppendLine(source, indent++, "{");
        foreach (var column in Columns)
        {
            AppendLine(source, indent, "public readonly " + reference + column.Type + " " + EcsGenerator.EscapeIdentifier(column.Name) + ";");
        }

        source.AppendLine();
        AppendLine(source, indent, Inline);
        AppendLine(source, indent, "public " + name + "(global::StarEcs.ColumnSlot __starEcsSlot)");
        AppendLine(source, indent++, "{");
        // Read the highest column index first so RyuJIT keeps one bounds check on ColumnSet's arrays instead of one per rising index.
        foreach (var column in Columns.OrderByDescending(static column => column.Index))
        {
            AppendLine(source, indent, EcsGenerator.EscapeIdentifier(column.Name) + " = ref __starEcsSlot.Get<" + column.Type + ">(" + column.Index + ");");
        }

        AppendLine(source, --indent, "}");

        // A component without fields breaks a schema rule the runtime reports (C1); its views still compile, with no constructor from references.
        EmitColumnReferenceConstructor(source, indent, name, reference);
        source.AppendLine();
        var target = writable ? "ref " : "ref " + unsafeType + ".AsRef(in ";
        var close = writable ? string.Empty : ")";
        AppendLine(source, indent, "/// <summary>The view <paramref name=\"__starEcsOffset\"/> slots further on, inside the slots its ColumnSlot checked. Part of the generator contract.</summary>");
        AppendLine(source, indent, "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        AppendLine(source, indent, Inline);
        AppendLine(source, indent, "public " + name + " __StarEcsOffset(nint __starEcsOffset) => " + (Columns.Length == 0 ? "this;" : "new(" +
            string.Join(", ", Columns.Select(column => "ref " + unsafeType + ".Add(" + target + EcsGenerator.EscapeIdentifier(column.Name) + close + ", __starEcsOffset)")) + ");"));
        source.AppendLine();
        AppendLine(source, indent, "/// <summary>The entity's fields gathered into a value.</summary>");
        AppendLine(source, indent, Inline);
        AppendLine(source, indent, "public " + Component + " Load()");
        AppendLine(source, indent++, "{");
        AppendLine(source, indent, "var __starEcsValue = default(" + Component + ");");
        foreach (var column in Columns)
        {
            var field = EcsGenerator.EscapeIdentifier(column.Name);
            AppendLine(source, indent, "__starEcsValue." + field + " = " + field + ";");
        }

        AppendLine(source, indent, "return __starEcsValue;");
        AppendLine(source, --indent, "}");
        if (writable)
        {
            source.AppendLine();
            AppendLine(source, indent, "/// <summary>Scatters a whole value into the entity's columns.</summary>");
            AppendLine(source, indent, Inline);
            AppendLine(source, indent, "public void Store(in " + Component + " __starEcsValue)");
            AppendLine(source, indent++, "{");
            foreach (var column in Columns)
            {
                var field = EcsGenerator.EscapeIdentifier(column.Name);
                AppendLine(source, indent, field + " = __starEcsValue." + field + ";");
            }

            AppendLine(source, --indent, "}");
        }
        else
        {
            source.AppendLine();
            AppendLine(source, indent, "public static implicit operator ReadOnlyRef(Ref view) => new(" +
                string.Join(", ", Columns.Select(static column => "in view." + EcsGenerator.EscapeIdentifier(column.Name))) + ");");
        }

        AppendLine(source, --indent, "}");
    }

    /// <summary>The constructor that <c>__StarEcsOffset</c> and the read-only conversion use: one reference per column, in declaration order.</summary>
    private void EmitColumnReferenceConstructor(StringBuilder source, int indent, string name, string reference)
    {
        if (Columns.Length == 0)
        {
            return;
        }

        source.AppendLine();
        AppendLine(source, indent, Inline);
        AppendLine(source, indent, "private " + name + "(" + string.Join(", ", Columns.Select(column => reference + column.Type + " __starEcsColumn" + column.Index)) + ")");
        AppendLine(source, indent++, "{");
        foreach (var column in Columns)
        {
            AppendLine(source, indent, EcsGenerator.EscapeIdentifier(column.Name) + " = ref __starEcsColumn" + column.Index + ";");
        }

        AppendLine(source, --indent, "}");
    }

    /// <summary>The vectorized view (C4): each column's start in the piece, and the piece's lanes once for all of them.</summary>
    private void EmitColumns(StringBuilder source, int indent, string name, string column, string reference, string accessor)
    {
        AppendLine(source, indent, "/// <summary>One vector piece of " + EscapeXml(Component) + "'s columns, for vectorized queries (columnar components spec C4).</summary>");
        AppendLine(source, indent, "public readonly ref struct " + name);
        AppendLine(source, indent++, "{");
        AppendLine(source, indent, "private readonly global::StarEcs.PieceLanes __starEcsLanes;");
        foreach (var field in Columns)
        {
            AppendLine(source, indent, "private readonly " + reference + field.Type + " __starEcsColumn" + field.Index + ";");
        }

        source.AppendLine();
        AppendLine(source, indent, "public " + name + "(global::StarEcs.ColumnPiece __starEcsPiece)");
        AppendLine(source, indent++, "{");
        AppendLine(source, indent, "__starEcsLanes = __starEcsPiece.Lanes;");
        // Read the highest column index first so RyuJIT keeps one bounds check on ColumnSet's arrays instead of one per rising index.
        foreach (var field in Columns.OrderByDescending(static field => field.Index))
        {
            AppendLine(source, indent, "__starEcsColumn" + field.Index + " = ref __starEcsPiece.Start<" + field.Type + ">(" + field.Index + ");");
        }

        AppendLine(source, --indent, "}");
        foreach (var field in Columns)
        {
            source.AppendLine();
            AppendLine(source, indent, "public " + column + field.Type + "> " + EcsGenerator.EscapeIdentifier(field.Name) + " => __starEcsLanes." + accessor + "(" +
                (reference == "ref " ? "ref " : "in ") + "__starEcsColumn" + field.Index + ");");
        }

        AppendLine(source, --indent, "}");
    }

    /// <summary>Bare access (C6): one overload per handle, each checked as <c>Get&lt;TComponent&gt;()</c> is on that handle.</summary>
    private void EmitOf(StringBuilder source, int indent)
    {
        const string world = "where TWorld : struct, global::StarEcs.IWorld";
        AppendLine(source, indent, "/// <summary>The entity's " + EscapeXml(Component) + ", unchecked like <c>Get</c> on the typed handle.</summary>");
        AppendLine(source, indent, "public static Ref Of<TWorld, TArchetype>(global::StarEcs.Entity<TWorld, TArchetype> entity) " + world +
            " where TArchetype : struct, global::StarEcs.IArchetype =>");
        AppendLine(source, indent + 1, "new(global::StarEcs.GeneratedColumns.Locate<TWorld, TArchetype, " + Component + ">(entity));");
        source.AppendLine();
        AppendLine(source, indent, "/// <summary>The entity's " + EscapeXml(Component) + "; throws when the archetype lacks it or the handle is none.</summary>");
        AppendLine(source, indent, "public static Ref Of<TWorld>(global::StarEcs.Entity<TWorld> entity) " + world + " =>");
        AppendLine(source, indent + 1, "new(global::StarEcs.GeneratedColumns.Locate<TWorld, " + Component + ">(entity));");
        source.AppendLine();
        AppendLine(source, indent, "/// <summary>The entity's " + EscapeXml(Component) + "; throws when the archetype lacks it or the handle is none.</summary>");
        AppendLine(source, indent, "public static Ref Of(global::StarEcs.Entity entity) => new(global::StarEcs.GeneratedColumns.Locate<" + Component + ">(entity));");
    }

    private static string EscapeXml(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static void AppendLine(StringBuilder source, int indent, string value) => source.Append(' ', indent * 4).AppendLine(value);
}

/// <summary>One column: its field's name and fully qualified type, and its index in the runtime's column order (R2).</summary>
internal sealed record ColumnModel(string Name, string Type, int Index);
