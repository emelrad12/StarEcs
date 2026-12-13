using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace StarEcs.Generators;

/// <summary>
/// Emits the query methods of every <c>[Query]</c> callback, one file per declaring type (I4). The pipeline carries only value-equal models (I3), so an
/// edit that leaves a type's queries unchanged does not regenerate its file. The generator reports nothing: <see cref="EcsAnalyzer"/> does (I1).
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EcsGenerator : IIncrementalGenerator
{
    private const string QueryAttributeName = "StarEcs.QueryAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.SyntaxProvider.ForAttributeWithMetadataName(QueryAttributeName, static (node, _) => node is MethodDeclarationSyntax,
                static (attributeContext, _) => QueryModel.Create((IMethodSymbol)attributeContext.TargetSymbol))
            .Where(static query => query is not null)
            .Select(static (query, _) => query!)
            .Collect()
            .SelectMany(static (queries, _) => QueryFileModel.Group(queries));

        context.RegisterSourceOutput(files, static (productionContext, file) => productionContext.AddSource(file.HintName, SourceText.From(EmitFile(file), Encoding.UTF8)));
    }

    internal static string EscapeIdentifier(string identifier) => SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None ||
        SyntaxFacts.GetContextualKeywordKind(identifier) != SyntaxKind.None
            ? "@" + identifier
            : identifier;

    private static string EmitFile(QueryFileModel file)
    {
        var source = new StringBuilder("#nullable enable\n\n");
        var indent = 0;
        if (file.Namespace.Length != 0)
        {
            source.Append("namespace ").Append(file.Namespace).AppendLine();
            AppendLine(source, indent, "{");
            indent++;
        }

        foreach (var declaration in file.TypeDeclarations)
        {
            AppendLine(source, indent, declaration);
            AppendLine(source, indent, "{");
            indent++;
        }

        for (var index = 0; index < file.Queries.Length; index++)
        {
            if (index != 0)
            {
                source.AppendLine();
            }

            var query = file.Queries[index];
            var stateName = "__StarEcs" + query.MethodName + "State";
            EmitQueryState(source, indent, query, stateName);
            source.AppendLine();
            EmitQueryMethods(source, indent, query, stateName);
        }

        for (var index = file.TypeDeclarations.Length - 1; index >= 0; index--)
        {
            indent--;
            AppendLine(source, indent, "}");
        }

        if (file.Namespace.Length != 0)
        {
            AppendLine(source, 0, "}");
        }

        return source.ToString();
    }

    private static void EmitQueryState(StringBuilder source, int indent, QueryModel query, string stateName)
    {
        var archetype = query.HasSingleArchetype ? query.Archetypes[0] : "__StarEcsArchetype";
        var uniforms = query.Parameters.Where(static parameter => parameter.Kind == QueryParameterKind.Uniform).ToArray();
        var components = query.Parameters.Where(static parameter => parameter.Kind is QueryParameterKind.Read or QueryParameterKind.Write).ToArray();

        var jobInterface = query.HasSingleArchetype ? "global::StarEcs.Scheduling.IRangeJob" : "global::StarEcs.IArchetypeRangeJob";
        AppendLine(source, indent, "private readonly struct " + stateName + "<TWorld> : " + jobInterface + " where TWorld : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        if (!query.IsStatic)
        {
            AppendLine(source, indent, "private readonly " + query.TargetType + " _target;");
        }

        for (var index = 0; index < uniforms.Length; index++)
        {
            AppendLine(source, indent, "private readonly " + uniforms[index].Type + " _uniform" + index + ";");
        }

        if (!query.IsStatic || uniforms.Length != 0)
        {
            source.AppendLine();
        }

        var constructorParameters = new List<string>();
        if (!query.IsStatic)
        {
            constructorParameters.Add(query.TargetType + " target");
        }

        for (var index = 0; index < uniforms.Length; index++)
        {
            constructorParameters.Add(uniforms[index].Type + " uniform" + index);
        }

        if (constructorParameters.Count != 0)
        {
            AppendLine(source, indent, "internal " + stateName + "(" + string.Join(", ", constructorParameters) + ")");
            AppendLine(source, indent, "{");
            if (!query.IsStatic)
            {
                AppendLine(source, indent + 1, "_target = target;");
            }

            for (var index = 0; index < uniforms.Length; index++)
            {
                AppendLine(source, indent + 1, "_uniform" + index + " = uniform" + index + ";");
            }

            AppendLine(source, indent, "}");
            source.AppendLine();
        }

        // Ranges count 64-slot words. The walk combines the alive and filter words and calls the visitor for each visited slot (entity tags spec C20, P15).
        AppendLine(source, indent, query.HasSingleArchetype
            ? "public void ExecuteRange(int start, int end)"
            : "public void ExecuteRange<__StarEcsArchetype>(int __starEcsArchetypeId, int start, int end) where __StarEcsArchetype : struct, global::StarEcs.IArchetype");
        AppendLine(source, indent, "{");
        indent++;
        var visitorArguments = new List<string>();
        if (!query.IsStatic)
        {
            visitorArguments.Add("_target");
        }

        if (HasEntity(query))
        {
            visitorArguments.Add("global::StarEcs.GeneratedQuery.GetGenerations<TWorld, " + archetype + ">()");
            if (!query.HasSingleArchetype)
            {
                visitorArguments.Add("__starEcsArchetypeId");
            }
        }

        visitorArguments.AddRange(components.Select(component => "global::StarEcs.GeneratedQuery.GetComponents<TWorld, " + archetype + ", " + component.Type + ">()"));
        visitorArguments.AddRange(uniforms.Select(static (_, index) => "_uniform" + index));
        AppendLine(source, indent, "var __starEcsVisitor = new " + VisitorName(query) + "<TWorld>(" + string.Join(", ", visitorArguments) + ");");
        AppendLine(source, indent, "global::StarEcs.GeneratedQuery.WalkWords(");
        AppendLine(source, indent + 1, "ref __starEcsVisitor,");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.GetAliveWords<TWorld, " + archetype + ">(),");
        AppendLine(source, indent + 1, TagWordsList(query.IfTags, archetype) + ",");
        AppendLine(source, indent + 1, TagWordsList(query.IfNotTags, archetype) + ",");
        AppendLine(source, indent + 1, "start,");
        AppendLine(source, indent + 1, "end);");
        indent--;
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
        source.AppendLine();
        EmitQueryVisitor(source, indent, query, components, uniforms);
    }

    private static bool HasEntity(QueryModel query) => query.Parameters.Any(static parameter => parameter.Kind == QueryParameterKind.Entity);

    private static string VisitorName(QueryModel query) => "__StarEcs" + query.MethodName + "Visitor";

    /// <summary>The filter tags' words for the walk, as a collection expression; an excluded tag the archetype lacks reads its all-zero words (P16).</summary>
    private static string TagWordsList(EquatableArray<string> tags, string archetype) =>
        "[" + string.Join(", ", tags.Select(tag => "global::StarEcs.GeneratedQuery.GetTagWords<TWorld, " + archetype + ", " + tag + ">()")) + "]";

    /// <summary>
    /// The per-slot work the walk calls: it holds the arrays and arguments one range needs and invokes the callback for a slot. The walk is generic over it,
    /// so the JIT specializes the walk per query and can inline the callback. The generation is read only here, for a visited slot.
    /// </summary>
    private static void EmitQueryVisitor(StringBuilder source, int indent, QueryModel query, QueryParameterModel[] components, QueryParameterModel[] uniforms)
    {
        var archetype = query.HasSingleArchetype ? query.Archetypes[0] : null;
        var fields = new List<(string Type, string Name)>();
        if (!query.IsStatic)
        {
            fields.Add((query.TargetType, "target"));
        }

        if (HasEntity(query))
        {
            fields.Add(("uint[]", "generations"));
            if (archetype is null)
            {
                fields.Add(("int", "archetypeId"));
            }
        }

        fields.AddRange(components.Select(static (component, index) => (component.Type + "[]", "component" + index)));
        fields.AddRange(uniforms.Select(static (uniform, index) => (uniform.Type, "uniform" + index)));

        var name = VisitorName(query);
        AppendLine(source, indent, "private readonly struct " + name + "<TWorld> : global::StarEcs.ISlotVisitor where TWorld : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        foreach (var (type, fieldName) in fields)
        {
            AppendLine(source, indent, "private readonly " + type + " _" + fieldName + ";");
        }

        if (fields.Count != 0)
        {
            source.AppendLine();
            AppendLine(source, indent, "internal " + name + "(" + string.Join(", ", fields.Select(static field => field.Type + " " + field.Name)) + ")");
            AppendLine(source, indent, "{");
            foreach (var (_, fieldName) in fields)
            {
                AppendLine(source, indent + 1, "_" + fieldName + " = " + fieldName + ";");
            }

            AppendLine(source, indent, "}");
            source.AppendLine();
        }

        AppendLine(source, indent, "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        AppendLine(source, indent, "public void Visit(int slot)");
        AppendLine(source, indent, "{");
        var generation = "global::System.Threading.Volatile.Read(ref _generations[slot])";
        EmitCallbackInvocation(source, indent + 1, query, archetype is null
            ? "global::StarEcs.GeneratedQuery.CreateEntity<TWorld>(_archetypeId, slot, " + generation + ")"
            : "global::StarEcs.GeneratedQuery.CreateEntity<TWorld, " + archetype + ">(slot, " + generation + ")");
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
    }

    private static void EmitCallbackInvocation(StringBuilder source, int indent, QueryModel query, string entity)
    {
        var arguments = new List<string>(query.Parameters.Length);
        var componentIndex = 0;
        var uniformIndex = 0;
        foreach (var parameter in query.Parameters)
        {
            switch (parameter.Kind)
            {
                case QueryParameterKind.Entity:
                    arguments.Add(entity);
                    break;
                case QueryParameterKind.Read:
                    arguments.Add("in _component" + componentIndex++ + "[slot]");
                    break;
                case QueryParameterKind.Write:
                    arguments.Add("ref _component" + componentIndex++ + "[slot]");
                    break;
                case QueryParameterKind.Uniform:
                    arguments.Add("_uniform" + uniformIndex++);
                    break;
            }
        }

        var target = query.IsStatic ? query.TargetType + "." : "_target.";
        var typeArguments = query.HasWorldParameter ? "<TWorld>" : string.Empty;
        if (arguments.Count == 0)
        {
            AppendLine(source, indent, target + EscapeIdentifier(query.MethodName) + typeArguments + "();");
            return;
        }

        AppendLine(source, indent, target + EscapeIdentifier(query.MethodName) + typeArguments + "(");
        for (var index = 0; index < arguments.Count; index++)
        {
            AppendLine(source, indent + 1, arguments[index] + (index == arguments.Count - 1 ? ");" : ","));
        }
    }

    private static void EmitQueryMethods(StringBuilder source, int indent, QueryModel query, string stateName)
    {
        var methodName = EscapeIdentifier(query.MethodName + "Query");
        var staticKeyword = query.IsStatic ? "static " : string.Empty;
        var uniforms = query.Parameters.Where(static parameter => parameter.Kind == QueryParameterKind.Uniform).ToArray();
        var uniformDeclarations = uniforms.Select(static parameter => parameter.Type + " " + EscapeIdentifier(parameter.Name)).ToArray();
        var uniformArguments = uniforms.Select(static parameter => EscapeIdentifier(parameter.Name)).ToArray();
        var occupiedNames = new HashSet<string>(uniforms.Select(static parameter => parameter.Name), StringComparer.Ordinal);
        var worldTypeName = GetGeneratedName("__StarEcsWorld", occupiedNames);
        var usedWordsName = GetGeneratedName("__starEcsUsedWords", occupiedNames);
        var stateVariableName = GetGeneratedName("__starEcsState", occupiedNames);
        var stateArguments = new List<string>();
        if (!query.IsStatic)
        {
            stateArguments.Add("this");
        }

        stateArguments.AddRange(uniformArguments);
        if (!query.HasSingleArchetype)
        {
            EmitQueryTypeLists(source, indent, query, stateName);
        }

        EmitQueryMethodDeclaration(source, indent, staticKeyword, methodName, worldTypeName, uniformDeclarations);
        AppendLine(source, indent + 1, "where " + worldTypeName + " : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        var state = stateName + "<" + worldTypeName + ">";
        if (query.HasSingleArchetype)
        {
            var archetype = query.Archetypes[0];
            AppendLine(source, indent, "global::StarEcs.GeneratedQuery.ValidateWorld<" + worldTypeName + ", " + archetype + ">();");
            AppendLine(source, indent, "if (global::StarEcs.GeneratedQuery.GetActiveCount<" + worldTypeName + ", " + archetype + ">() == 0)");
            AppendLine(source, indent, "{");
            AppendLine(source, indent + 1, "return default;");
            AppendLine(source, indent, "}");
            source.AppendLine();
            AppendLine(source, indent, "var " + usedWordsName + " = global::StarEcs.GeneratedQuery.GetUsedWords<" + worldTypeName + ", " + archetype + ">();");
            AppendLine(source, indent, "var " + stateVariableName + " = new " + state + "(" + string.Join(", ", stateArguments) + ");");
            AppendLine(source, indent, "return global::StarEcs.GeneratedQuery.Schedule<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + usedWordsName + ", " + query.Weight + ");");
        }
        else
        {
            var queryName = "\"" + query.DisplayName + "\"";
            var tagLists = query.HasTagFilters ? ", " + stateName + "IfTags, " + stateName + "IfNotTags" : string.Empty;
            var schedule = query.Archetypes.Length == 0
                ? "ScheduleMatching<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + queryName + ", " + stateName + "Components, " + stateName + "Without" +
                    tagLists + ", " + query.Weight + ");"
                : "ScheduleNamed<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + queryName + ", " + stateName + "Archetypes, " + query.Weight + ");";
            AppendLine(source, indent, "var " + stateVariableName + " = new " + state + "(" + string.Join(", ", stateArguments) + ");");
            AppendLine(source, indent, "return global::StarEcs.GeneratedQuery." + schedule);
        }

        indent--;
        AppendLine(source, indent, "}");
    }

    /// <summary>
    /// The types a cross-archetype query resolves its archetypes from at runtime, once per world type. An argument-free query also matches by its filter tags
    /// (C11).
    /// </summary>
    private static void EmitQueryTypeLists(StringBuilder source, int indent, QueryModel query, string stateName)
    {
        if (query.Archetypes.Length == 0)
        {
            var components = query.Parameters.Where(static parameter => parameter.Kind is QueryParameterKind.Read or QueryParameterKind.Write).Select(static parameter => parameter.Type);
            EmitTypeList(source, indent, stateName + "Components", components);
            EmitTypeList(source, indent, stateName + "Without", query.Without);
            if (query.HasTagFilters)
            {
                EmitTypeList(source, indent, stateName + "IfTags", query.IfTags);
                EmitTypeList(source, indent, stateName + "IfNotTags", query.IfNotTags);
            }
        }
        else
        {
            EmitTypeList(source, indent, stateName + "Archetypes", query.Archetypes);
        }

        source.AppendLine();
    }

    private static void EmitTypeList(StringBuilder source, int indent, string name, IEnumerable<string> types)
    {
        var entries = types.Select(static type => "typeof(" + type + ")");
        AppendLine(source, indent, "private static readonly global::System.Type[] " + name + " = new global::System.Type[] { " + string.Join(", ", entries) + " };");
    }

    private static string GetGeneratedName(string preferredName, ISet<string> occupiedNames)
    {
        while (!occupiedNames.Add(preferredName))
        {
            preferredName += "_";
        }

        return preferredName;
    }

    private static void EmitQueryMethodDeclaration(StringBuilder source, int indent, string staticKeyword, string methodName, string worldTypeName, IReadOnlyList<string> declarations)
    {
        if (declarations.Count == 0)
        {
            AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.Scheduling.JobHandle " + methodName + "<" + worldTypeName + ">()");
            return;
        }

        AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.Scheduling.JobHandle " + methodName + "<" + worldTypeName + ">(");
        for (var index = 0; index < declarations.Count; index++)
        {
            AppendLine(source, indent + 1, declarations[index] + (index == declarations.Count - 1 ? ")" : ","));
        }
    }

    private static void AppendLine(StringBuilder source, int indent, string value) => source.Append(' ', indent * 4).AppendLine(value);
}
