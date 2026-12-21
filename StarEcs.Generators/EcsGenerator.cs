using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace StarEcs.Generators;

/// <summary>
/// Emits the query methods of every <c>[Query]</c> callback, one file per declaring type (I4), and the views of every columnar component, one file each
/// (columnar components spec D3). The pipeline carries only value-equal models (I3), so an
/// edit that leaves a type's queries unchanged does not regenerate its file. The generator reports nothing: <see cref="EcsAnalyzer"/> does (I1).
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EcsGenerator : IIncrementalGenerator
{
    private const string QueryAttributeName = "StarEcs.QueryAttribute";

    private const string VectorizedQueryAttributeName = "StarEcs.VectorizedQueryAttribute";

    private const string ComponentAttributeName = "StarEcs.ComponentAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // A method with both attributes reads as invalid from either, so it produces no model (runtime weight hints spec C6).
        var files = Queries(context, QueryAttributeName).Combine(Queries(context, VectorizedQueryAttributeName))
            .SelectMany(static (queries, _) => QueryFileModel.Group(queries.Left.AddRange(queries.Right)));

        context.RegisterSourceOutput(files, static (productionContext, file) => productionContext.AddSource(file.HintName, SourceText.From(EmitFile(file), Encoding.UTF8)));

        // Each columnar component gets its views and Of methods (columnar components spec D3, C3–C6).
        var columnar = context.SyntaxProvider.ForAttributeWithMetadataName(ComponentAttributeName, static (node, _) => node is StructDeclarationSyntax,
                static (attributeContext, _) => ColumnarModel.Create((INamedTypeSymbol)attributeContext.TargetSymbol))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!)
            .Collect()
            .SelectMany(static (models, _) => ColumnarModel.WithUniqueHintNames(models));
        context.RegisterSourceOutput(columnar, static (productionContext, model) => productionContext.AddSource(model.HintName, SourceText.From(model.Emit(), Encoding.UTF8)));
    }

    private static IncrementalValueProvider<ImmutableArray<QueryModel>> Queries(IncrementalGeneratorInitializationContext context, string attributeName) =>
        context.SyntaxProvider.ForAttributeWithMetadataName(attributeName, static (node, _) => node is MethodDeclarationSyntax,
                static (attributeContext, _) => QueryModel.Create((IMethodSymbol)attributeContext.TargetSymbol))
            .Where(static query => query is not null)
            .Select(static (query, _) => query!)
            .Collect();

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
        var components = query.Components;

        var jobInterface = query.HasSingleArchetype ? "global::StarEcs.Scheduling.IRangeJob" : "global::StarEcs.IArchetypeRangeJob";
        AppendLine(source, indent, "[global::StarEcs.Scheduling.JobName(\"" + JobName(query) + "\")]");
        AppendLine(source, indent, "private readonly struct " + stateName + "<TWorld> : " + jobInterface + " where TWorld : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        var fields = new List<(string Type, string Name)>();
        if (!query.IsStatic)
        {
            fields.Add((query.TargetType, "target"));
        }

        fields.AddRange(uniforms.Select(static (uniform, index) => (uniform.Type, "uniform" + index)));
        EmitFieldsAndConstructor(source, indent, stateName, fields);

        // Ranges count slots, or for a vectorized query pieces of VectorSize slots (runtime weight hints spec C7). The walk gets them as slots and combines the
        // alive and filter words in aligned 256-slot blocks. It calls the visitor for each visited slot, or for each piece with a match (batched queries spec C3, C4).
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

        if (query.ReadsGenerations)
        {
            visitorArguments.Add("global::StarEcs.GeneratedQuery.GetGenerations<TWorld, " + archetype + ">()");
            if (!query.HasSingleArchetype)
            {
                visitorArguments.Add("__starEcsArchetypeId");
            }
        }

        visitorArguments.AddRange(components.Select(component => (component.IsColumnar ? "global::StarEcs.GeneratedColumns.GetColumns<TWorld, " : "global::StarEcs.GeneratedQuery.GetComponents<TWorld, ") +
            archetype + ", " + component.Type + ">()"));
        visitorArguments.AddRange(uniforms.Select(static (_, index) => "_uniform" + index));
        AppendLine(source, indent, "var __starEcsVisitor = new " + VisitorName(query) + "<TWorld>(" + string.Join(", ", visitorArguments) + ");");
        AppendLine(source, indent, query.IsVectorized ? "global::StarEcs.GeneratedQuery.WalkBatches(" : "global::StarEcs.GeneratedQuery.WalkSlots(");
        AppendLine(source, indent + 1, "ref __starEcsVisitor,");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.GetAliveWords<TWorld, " + archetype + ">(),");
        AppendLine(source, indent + 1, TagWordsList(query.IfTags, archetype) + ",");
        AppendLine(source, indent + 1, TagWordsList(query.IfNotTags, archetype) + ",");
        var slotsPerIndex = query.SlotsPerIndex == 1 ? string.Empty : " * " + query.SlotsPerIndex;
        AppendLine(source, indent + 1, "start" + slotsPerIndex + ",");
        AppendLine(source, indent + 1, "end" + slotsPerIndex + ");");
        indent--;
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
        source.AppendLine();
        EmitQueryVisitor(source, indent, query, components, uniforms);
    }

    /// <summary>The profiler name of a query's job: the declaring type's short name and the method, <c>Manager.Method</c> (scheduler profiler spec D4, P15).</summary>
    private static string JobName(QueryModel query)
    {
        var typeName = query.TypeName.Substring(Math.Max(query.TypeName.LastIndexOf('.'), query.TypeName.LastIndexOf('+')) + 1);
        var arity = typeName.IndexOf('`');
        return (arity < 0 ? typeName : typeName.Substring(0, arity)) + "." + query.MethodName;
    }

    private static string VisitorName(QueryModel query) => "__StarEcs" + query.MethodName + "Visitor";

    /// <summary>A readonly <c>_name</c> field per entry, then a constructor taking each as <c>name</c>, each followed by a blank line; nothing without fields.</summary>
    private static void EmitFieldsAndConstructor(StringBuilder source, int indent, string typeName, List<(string Type, string Name)> fields)
    {
        foreach (var (type, name) in fields)
        {
            AppendLine(source, indent, "private readonly " + type + " _" + name + ";");
        }

        if (fields.Count == 0)
        {
            return;
        }

        source.AppendLine();
        AppendLine(source, indent, "internal " + typeName + "(" + string.Join(", ", fields.Select(static field => field.Type + " " + field.Name)) + ")");
        AppendLine(source, indent, "{");
        foreach (var (_, name) in fields)
        {
            AppendLine(source, indent + 1, "_" + name + " = " + name + ";");
        }

        AppendLine(source, indent, "}");
        source.AppendLine();
    }

    /// <summary>The filter tags' words for the walk, as a collection expression; an excluded tag the archetype lacks reads its all-zero words (P16).</summary>
    private static string TagWordsList(EquatableArray<string> tags, string archetype) =>
        "[" + string.Join(", ", tags.Select(tag => "global::StarEcs.GeneratedQuery.GetTagWords<TWorld, " + archetype + ", " + tag + ">()")) + "]";

    /// <summary>
    /// The work the walk calls: it holds the arrays and arguments one range needs and invokes the callback for each slot of a word, or for a vectorized query for a piece
    /// (batched queries spec C4). The walk is generic over it, so the JIT specializes the walk per query and can inline the callback. Generations are read
    /// only here, for a visited slot or a requested handle.
    /// </summary>
    private static void EmitQueryVisitor(StringBuilder source, int indent, QueryModel query, QueryParameterModel[] components, QueryParameterModel[] uniforms)
    {
        var archetype = query.HasSingleArchetype ? query.Archetypes[0] : null;
        var fields = new List<(string Type, string Name)>();
        if (!query.IsStatic)
        {
            fields.Add((query.TargetType, "target"));
        }

        if (query.ReadsGenerations)
        {
            fields.Add(("uint[]", "generations"));
            if (archetype is null)
            {
                fields.Add(("int", "archetypeId"));
            }
        }

        fields.AddRange(components.Select(static (component, index) => (component.IsColumnar ? "global::StarEcs.ColumnSet" : component.Type + "[]", "component" + index)));
        fields.AddRange(uniforms.Select(static (uniform, index) => (uniform.Type, "uniform" + index)));

        var name = VisitorName(query);
        var visitorInterface = query.IsVectorized ? "global::StarEcs.IBatchVisitor" : "global::StarEcs.ISlotVisitor";
        AppendLine(source, indent, "private readonly struct " + name + "<TWorld> : " + visitorInterface + " where TWorld : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        EmitFieldsAndConstructor(source, indent, name, fields);

        // The size is a constant of the visitor type, so the walk and the inlined callback are compiled for it (batched queries spec C4).
        if (query.IsVectorized)
        {
            AppendLine(source, indent, "public static int VectorSize => " + query.VectorSize + ";");
            source.AppendLine();
        }

        AppendLine(source, indent, "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        if (query.IsVectorized)
        {
            AppendLine(source, indent, "public void Visit(global::StarEcs.QueryBatch batch)");
            AppendLine(source, indent, "{");
            EmitCallbackInvocation(source, indent + 1, query, entity: string.Empty, component: null, offset: null);
            AppendLine(source, indent, "}");
        }
        else
        {
            EmitVisitWord(source, indent, query, components, archetype);
        }

        indent--;
        AppendLine(source, indent, "}");
    }

    /// <summary>
    /// A per-entity visitor's word. Its arrays are viewed as 64-element spans from the word's first slot, and each span's start is taken as a ref, so every
    /// slot is reached by an offset below 64 from a checked start and needs no bounds check of its own. A full word is unrolled eight slots at a time; any
    /// other is walked by its set bits, whose indexes are below 64. A generation is read only when the callback takes the entity handle.
    /// </summary>
    private static void EmitVisitWord(StringBuilder source, int indent, QueryModel query, QueryParameterModel[] components, string? archetype)
    {
        AppendLine(source, indent, "public void VisitWord(int first, ulong bits)");
        AppendLine(source, indent, "{");
        indent++;
        EmitSlotRefs(source, indent, query, components, 64);
        AppendLine(source, indent, "if (bits == ulong.MaxValue)");
        AppendLine(source, indent, "{");
        EmitFullWord(source, indent + 1, query, archetype);
        AppendLine(source, indent + 1, "return;");
        AppendLine(source, indent, "}");
        source.AppendLine();
        AppendLine(source, indent, "while (bits != 0)");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "var __starEcsIndex = (nint)global::System.Runtime.Intrinsics.X86.Bmi1.X64.TrailingZeroCount(bits);");
        EmitSlotCallback(source, indent + 1, query, archetype, "__starEcsIndex");
        AppendLine(source, indent + 1, "bits = global::System.Runtime.Intrinsics.X86.Bmi1.X64.ResetLowestSetBit(bits);");
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
    }

    /// <summary>
    /// Spans of <paramref name="length"/> elements over the visitor's arrays from <c>first</c>, whose creation checks them against the arrays, and a ref to
    /// each span's start for the callbacks to reach slots by offsets below <paramref name="length"/>.
    /// </summary>
    private static void EmitSlotRefs(StringBuilder source, int indent, QueryModel query, QueryParameterModel[] components, int length)
    {
        // A columnar component's view takes its columns once for the word, checked to hold its slots, and each callback offsets it (columnar components spec C5).
        for (var index = 0; index < components.Length; index++)
        {
            if (components[index].IsColumnar)
            {
                var view = components[index].Kind == QueryParameterKind.RefView ? ".Ref" : ".ReadOnlyRef";
                AppendLine(source, indent, "var __starEcsView" + index + " = new " + components[index].Type + view + "(global::StarEcs.GeneratedColumns.CreateSlot(_component" + index +
                    ", first, " + length + "));");
                continue;
            }

            var span = components[index].Kind == QueryParameterKind.Write ? "global::System.Span<" : "global::System.ReadOnlySpan<";
            AppendLine(source, indent, "var __starEcsComponent" + index + " = new " + span + components[index].Type + ">(_component" + index + ", first, " + length + ");");
        }

        if (query.ReadsGenerations)
        {
            AppendLine(source, indent, "var __starEcsGenerations = new global::System.Span<uint>(_generations, first, " + length + ");");
        }

        for (var index = 0; index < components.Length; index++)
        {
            if (components[index].IsColumnar)
            {
                continue;
            }

            AppendLine(source, indent, "ref var __starEcsRef" + index + " = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsComponent" + index + ");");
        }

        if (query.ReadsGenerations)
        {
            AppendLine(source, indent, "ref var __starEcsGenerationRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(__starEcsGenerations);");
        }
    }

    /// <summary>
    /// A full word, unrolled eight slots at a time by fixed offsets below 64. Written as span indexes, the JIT could not prove an offset index in range and
    /// checked every one.
    /// </summary>
    private static void EmitFullWord(StringBuilder source, int indent, QueryModel query, string? archetype)
    {
        AppendLine(source, indent, "for (nint __starEcsGroup = 0; __starEcsGroup < 64; __starEcsGroup += 8)");
        AppendLine(source, indent, "{");
        for (var offset = 0; offset < 8; offset++)
        {
            EmitSlotCallback(source, indent + 1, query, archetype, offset == 0 ? "__starEcsGroup" : "__starEcsGroup + " + offset);
        }

        AppendLine(source, indent, "}");
        source.AppendLine();
    }

    /// <summary>The callback for the slot <paramref name="offset"/> past <c>first</c>, an <c>nint</c> expression below the spans' length.</summary>
    private static void EmitSlotCallback(StringBuilder source, int indent, QueryModel query, string? archetype, string offset)
    {
        var slot = "first + (int)(" + offset + ")";
        var generation = "global::System.Threading.Volatile.Read(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsGenerationRef, " + offset + "))";
        var entity = archetype is null
            ? "global::StarEcs.GeneratedQuery.CreateEntity<TWorld>(_archetypeId, " + slot + ", " + generation + ")"
            : "global::StarEcs.GeneratedQuery.CreateEntity<TWorld, " + archetype + ">(" + slot + ", " + generation + ")";
        EmitCallbackInvocation(source, indent, query, entity, component => "global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsRef" + component + ", " + offset + ")", offset);
    }

    /// <summary>
    /// The callback call. A per-entity query passes references to the slot's components, each the expression <paramref name="component"/> gives for the
    /// component's index, its word's columnar views offset by <paramref name="offset"/>, and the handle; a vectorized one passes its batch, and spans and
    /// columnar views over the piece (batched queries spec C4, D14; columnar components spec C5).
    /// </summary>
    private static void EmitCallbackInvocation(StringBuilder source, int indent, QueryModel query, string entity, Func<int, string>? component, string? offset)
    {
        var archetype = query.HasSingleArchetype ? query.Archetypes[0] : null;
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
                    arguments.Add("in " + component!(componentIndex++));
                    break;
                case QueryParameterKind.Write:
                    arguments.Add("ref " + component!(componentIndex++));
                    break;
                case QueryParameterKind.Uniform:
                    arguments.Add("_uniform" + uniformIndex++);
                    break;
                case QueryParameterKind.ReadSpan:
                    arguments.Add("new global::System.ReadOnlySpan<" + parameter.Type + ">(_component" + componentIndex++ + ", batch.FirstSlot, batch.Length)");
                    break;
                case QueryParameterKind.WriteSpan:
                    arguments.Add("new global::System.Span<" + parameter.Type + ">(_component" + componentIndex++ + ", batch.FirstSlot, batch.Length)");
                    break;
                case QueryParameterKind.RefView:
                case QueryParameterKind.ReadOnlyRefView:
                    arguments.Add("__starEcsView" + componentIndex++ + ".__StarEcsOffset(" + offset + ")");
                    break;
                case QueryParameterKind.ColumnsView:
                    arguments.Add("new " + parameter.Type + ".Columns(global::StarEcs.GeneratedColumns.CreatePiece(_component" + componentIndex++ + ", batch))");
                    break;
                case QueryParameterKind.ReadOnlyColumnsView:
                    arguments.Add("new " + parameter.Type + ".ReadOnlyColumns(global::StarEcs.GeneratedColumns.CreatePiece(_component" + componentIndex++ + ", batch))");
                    break;
                case QueryParameterKind.Batch:
                    arguments.Add("batch");
                    break;
                case QueryParameterKind.WorldBatch:
                    arguments.Add("global::StarEcs.GeneratedQuery.CreateBatch<TWorld>(batch, _generations, _archetypeId)");
                    break;
                case QueryParameterKind.TypedBatch:
                    arguments.Add("global::StarEcs.GeneratedQuery.CreateBatch<TWorld, " + archetype + ">(batch, _generations)");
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
        var indexCountName = GetGeneratedName("__starEcsIndexCount", occupiedNames);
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
            AppendLine(source, indent, "var " + indexCountName + " = global::StarEcs.GeneratedQuery.GetIndexCount<" + worldTypeName + ", " + archetype + ">(" + query.SlotsPerIndex + ");");
            AppendLine(source, indent, "var " + stateVariableName + " = new " + state + "(" + string.Join(", ", stateArguments) + ");");
            AppendLine(source, indent, "return global::StarEcs.GeneratedQuery.Schedule<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + indexCountName + ", " +
                query.Weight + ");");
        }
        else
        {
            var queryName = "\"" + query.DisplayName + "\"";
            var tagLists = query.HasTagFilters ? ", " + stateName + "IfTags, " + stateName + "IfNotTags" : string.Empty;
            var sizes = ", " + query.SlotsPerIndex + ", " + query.Weight + ");";
            var schedule = query.Archetypes.Length == 0
                ? "ScheduleMatching<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + queryName + ", " + stateName + "Components, " + stateName + "Without" +
                    tagLists + sizes
                : "ScheduleNamed<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + queryName + ", " + stateName + "Archetypes" + sizes;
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
            var components = query.Components.Select(static parameter => parameter.Type);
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
