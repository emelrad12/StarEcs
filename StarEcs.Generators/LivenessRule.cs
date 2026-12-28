using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace StarEcs.Generators;

/// <summary>
/// Reports a handle whose components or tags are used, or that is handed to code that counts on a living entity, where nothing shows that its entity is alive.
/// It follows each method as the compiler follows null: a handle is alive when who handed it over promises so, or after a check, until something can destroy
/// entities. Like that analysis it takes a field for unchanged between two uses, and does not see what other threads do.
/// </summary>
internal sealed class LivenessRule
{
    /// <summary>Members of library collections that take an element without keeping it.</summary>
    private static readonly ImmutableHashSet<string> LookUps = ImmutableHashSet.Create("Contains", "ContainsKey", "ContainsValue", "IndexOf", "LastIndexOf", "Remove", "BinarySearch", "TryGetValue",
        "Equals", "CompareTo", "Compare");

    /// <summary>Library methods that hand on only the elements for which their one condition holds.</summary>
    private static readonly ImmutableHashSet<string> Filters = ImmutableHashSet.Create("Where", "TakeWhile", "First", "FirstOrDefault", "Last", "LastOrDefault", "Single", "SingleOrDefault",
        "Find", "FindLast", "FindAll");

    private readonly DestroyIndex _destroys;
    private readonly CancellationToken _cancellation;
    private readonly System.Action<Diagnostic> _report;
    private readonly HashSet<Location> _reported = [];

    // What each lambda gave back when its call was last looked at, and what each local function is entered with.
    private readonly Dictionary<IOperation, FunctionResult> _lambdas = [];
    private readonly Dictionary<IMethodSymbol, LivenessState> _localFunctions = new(SymbolEqualityComparer.Default);

    // The one value of each temporary that is written once. Another temporary holds what the paths before it chose.
    private readonly Dictionary<CaptureId, IOperation> _captured = [];

    // Variables that a local function or a stored lambda writes or adds to, while another function declares them. When that happens is not known, so neither is
    // what they hold.
    private readonly HashSet<ISymbol> _writtenElsewhere = new(SymbolEqualityComparer.Default);

    private LivenessRule(DestroyIndex destroys, System.Action<Diagnostic> report, CancellationToken cancellation) => (_destroys, _report, _cancellation) = (destroys, report, cancellation);

    internal static void Analyze(OperationBlockAnalysisContext context, DestroyIndex destroys)
    {
        // A constructor's initializer and body are two blocks of one graph.
        var analyzed = new HashSet<IOperation>();
        foreach (var block in context.OperationBlocks.Where(static block => block.Descendants().Any(static operation => LivenessTypes.MentionsHandle(operation.Type))))
        {
            var graph = context.GetControlFlowGraph(block);
            if (!analyzed.Add(graph.OriginalOperation)) continue;
            var rule = new LivenessRule(destroys, context.ReportDiagnostic, context.CancellationToken);
            rule.FindVariablesWrittenElsewhere(graph.OriginalOperation);
            var method = context.OwningSymbol as IMethodSymbol;
            rule.AnalyzeFunction(graph, method, rule.CreateEntry(new LivenessState(), method), isReporting: true);
        }
    }

    /// <summary>What a function is entered with: what is known where it runs, and what its parameters promise.</summary>
    private LivenessState CreateEntry(LivenessState outer, IMethodSymbol? method)
    {
        var entry = outer.Copy();
        foreach (var parameter in method?.Parameters ?? [])
        {
            if (parameter.RefKind == RefKind.Out || _writtenElsewhere.Contains(parameter)) continue;
            if (LivenessPromises.FindRequired(parameter) is { } promised) entry.Write(new(parameter), new(promised, LivenessCause.Parameter, parameter), null);
        }

        return entry;
    }

    private void FindVariablesWrittenElsewhere(IOperation body)
    {
        foreach (var function in body.Descendants())
        {
            var symbol = function switch { IAnonymousFunctionOperation lambda when IsStored(lambda) => lambda.Symbol, ILocalFunctionOperation local => local.Symbol, _ => null };
            if (symbol is null) continue;
            foreach (var written in function.Descendants().SelectMany(static operation => operation switch
            {
                IAssignmentOperation { Target: ITupleOperation tuple } => tuple.Descendants(),
                IAssignmentOperation assignment => [assignment.Target],
                IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument => [argument.Value],
                IInvocationOperation { Instance: { } instance } call when !LookUps.Contains(call.TargetMethod.Name) && LivenessTypes.IsFillable(instance.Type) => [instance],
                _ => Enumerable.Empty<IOperation>(),
            }))
                if (FindVariable(written) is { } variable && !IsDeclaredIn(variable, symbol)) _writtenElsewhere.Add(variable);
        }
    }

    /// <summary>The variable that holds the place, or null when it is reached through a call or an object that is no variable.</summary>
    private static ISymbol? FindVariable(IOperation? place) => place switch
    {
        ILocalReferenceOperation local => local.Local,
        IParameterReferenceOperation parameter => parameter.Parameter,
        IMemberReferenceOperation member => FindVariable(member.Instance),
        IArrayElementReferenceOperation element => FindVariable(element.ArrayReference),
        _ => null,
    };

    /// <summary>
    /// Whether the lambda is kept, so that nothing shows when it runs: it is put into a variable, a collection or a new object. One that is passed to another method
    /// is taken to run during that call.
    /// </summary>
    private static bool IsStored(IOperation lambda)
    {
        var value = lambda;
        while (value.Parent is IDelegateCreationOperation or IConversionOperation) value = value.Parent;
        return value.Parent is not IArgumentOperation { Parameter.OriginalDefinition.Type: INamedTypeSymbol { DelegateInvokeMethod: not null }, Parent: IInvocationOperation };
    }

    /// <summary>Whether the function, or one written inside it, declares the variable.</summary>
    private static bool IsDeclaredIn(ISymbol variable, ISymbol function)
    {
        for (ISymbol? container = variable.ContainingSymbol; container is IMethodSymbol; container = container.ContainingSymbol)
            if (SymbolEqualityComparer.Default.Equals(container, function)) return true;
        return false;
    }

    /// <param name="Returned">Every value it can return.</param>
    /// <param name="WhenTrue">What is known where it returns true, or null when it never does.</param>
    /// <param name="End">What is known when it is done, or null when it never is.</param>
    /// <param name="Destroys">Whether it can destroy entities.</param>
    private readonly record struct FunctionResult(LivenessFact Returned, LivenessState? WhenTrue, LivenessState? End, bool Destroys);

    /// <summary>
    /// Follows the function from its entry until nothing new is learned, then looks at each block once more with all that is known there, and reports. The local
    /// functions declared in it come last, because each is entered with what is known wherever it is called.
    /// </summary>
    private FunctionResult AnalyzeFunction(ControlFlowGraph graph, IMethodSymbol? method, LivenessState entry, bool isReporting)
    {
        _cancellation.ThrowIfCancellationRequested();
        FindCaptures(graph);
        var states = new LivenessState?[graph.Blocks.Length];
        states[0] = entry;
        var pending = new Queue<int>([0]);
        var destroys = false;
        while (pending.Count != 0)
        {
            var block = graph.Blocks[pending.Dequeue()];
            var state = states[block.Ordinal]!.Copy();
            destroys |= new Visitor(this, graph, state, isReporting: false).Visit(block);
            foreach (var handler in FindHandlers(graph, block)) Enter(handler, LivenessState.Join(states[block.Ordinal]!, state));
            Follow(block.FallThroughSuccessor, block, state, block.ConditionKind == ControlFlowConditionKind.None ? null : block.ConditionKind == ControlFlowConditionKind.WhenFalse);
            Follow(block.ConditionalSuccessor, block, state, block.ConditionKind == ControlFlowConditionKind.WhenTrue);
        }

        var result = new FunctionResult(new(Liveness.Nothing), null, states[states.Length - 1], destroys);
        var ends = new LivenessState?[graph.Blocks.Length];
        foreach (var block in graph.Blocks.Where(block => states[block.Ordinal] is not null))
        {
            var visitor = new Visitor(this, graph, ends[block.Ordinal] = states[block.Ordinal]!.Copy(), isReporting);
            visitor.Visit(block);
            result = visitor.VisitExit(block, method, result, ends);
        }

        AnalyzeLocalFunctions(graph, isReporting);
        return result;

        void Follow(ControlFlowBranch? branch, BasicBlock from, LivenessState state, bool? outcome)
        {
            // A branch without a destination throws, or ends a finally block.
            if (branch?.Destination is not { } destination) return;
            var next = state.Copy();
            var visitor = new Visitor(this, graph, next, isReporting: false);
            if (outcome is { } isTrue && from.BranchValue is { } condition) visitor.Learn(condition, isTrue);
            foreach (var block in branch.FinallyRegions.SelectMany(region => graph.Blocks.Skip(region.FirstBlockOrdinal).Take(region.LastBlockOrdinal - region.FirstBlockOrdinal + 1)))
            {
                var before = next.Copy();
                new Visitor(this, graph, next, isReporting: false).Visit(block);
                next = LivenessState.Join(before, next);
            }

            Enter(destination.Ordinal, next);
        }

        void Enter(int ordinal, LivenessState state)
        {
            var joined = states[ordinal] is { } known ? LivenessState.Join(known, state) : state;
            if (states[ordinal] is { } old && joined.KnowsTheSame(old)) return;
            states[ordinal] = joined;
            if (!pending.Contains(ordinal)) pending.Enqueue(ordinal);
        }
    }

    /// <summary>The first blocks of the catch, filter and finally regions that an exception in the block can lead to.</summary>
    private static IEnumerable<int> FindHandlers(ControlFlowGraph graph, BasicBlock block)
    {
        // The regions around a lambda's own are those of the function it is written in.
        for (var region = block.EnclosingRegion; region != graph.Root; region = region.EnclosingRegion!)
        {
            if (region.Kind != ControlFlowRegionKind.Try) continue;
            foreach (var handler in region.EnclosingRegion!.NestedRegions.Where(nested => nested.FirstBlockOrdinal != region.FirstBlockOrdinal)) yield return handler.FirstBlockOrdinal;
        }
    }

    private void AnalyzeLocalFunctions(ControlFlowGraph graph, bool isReporting)
    {
        if (graph.LocalFunctions.IsEmpty) return;
        // One local function may call another, which can only take away from what that one is entered with.
        var entries = new Dictionary<IMethodSymbol, LivenessState?>(SymbolEqualityComparer.Default);
        bool isSettled;
        do
        {
            isSettled = true;
            foreach (var function in graph.LocalFunctions)
            {
                var entry = _localFunctions.TryGetValue(function, out var called) ? called : null;
                if (entries.TryGetValue(function, out var seen) && (seen is null ? entry is null : entry!.KnowsTheSame(seen))) continue;
                entries[function] = entry;
                isSettled = false;
                AnalyzeFunction(graph.GetLocalFunctionControlFlowGraph(function, _cancellation), function, CreateEntry(entry ?? new LivenessState(), function), isReporting: false);
            }
        }
        while (!isSettled);

        if (!isReporting) return;
        foreach (var function in graph.LocalFunctions)
            AnalyzeFunction(graph.GetLocalFunctionControlFlowGraph(function, _cancellation), function, CreateEntry(entries[function] ?? new LivenessState(), function), isReporting: true);
    }

    private void FindCaptures(ControlFlowGraph graph)
    {
        foreach (var captures in graph.Blocks.SelectMany(static block => block.Operations).SelectMany(static operation => operation.DescendantsAndSelf()).OfType<IFlowCaptureOperation>()
            .GroupBy(static capture => capture.Id))
            if (captures.Count() == 1) _captured[captures.Key] = captures.First().Value;
    }

    /// <summary>Walks through the operations of one block, in the order they run, and changes the state as they do.</summary>
    private sealed class Visitor(LivenessRule rule, ControlFlowGraph graph, LivenessState state, bool isReporting)
    {
        private bool _destroys;

        /// <summary>Visits the block's operations and the value it ends with. True when one of them can destroy entities.</summary>
        internal bool Visit(BasicBlock block)
        {
            foreach (var operation in block.Operations) Visit(operation);
            if (block.BranchValue is { } value) Visit(value);
            return _destroys;
        }

        private void Visit(IOperation operation)
        {
            // A lambda is looked at where it is used, because that decides what it is given.
            if (operation is IFlowAnonymousFunctionOperation) return;
            foreach (var child in operation.ChildOperations) Visit(child);
            switch (operation)
            {
                case IFlowCaptureOperation capture:
                    if (!rule._captured.ContainsKey(capture.Id) || FindPlace(capture.Value) is null) state.Write(new(capture.Id), Evaluate(capture.Value), FindPlace(capture.Value));
                    break;
                case ISimpleAssignmentOperation assignment:
                    Assign(assignment.Target, assignment.Value);
                    break;
                case IDeconstructionAssignmentOperation deconstruction:
                    Deconstruct(deconstruction.Target, deconstruction.Value);
                    break;
                case IMethodReferenceOperation { Instance: { } instance, Method: var method } when IsAccess(method):
                    Require(instance, Liveness.Alive);
                    break;
                case IMethodReferenceOperation { Method: { MethodKind: MethodKind.LocalFunction } function }:
                    NoteCall(function);
                    break;
                case IDelegateCreationOperation { Target: IFlowAnonymousFunctionOperation lambda, Type: INamedTypeSymbol type } when IsStored(lambda):
                    // It counts on nothing but what its parameters promise.
                    AnalyzeLambda(lambda, type.DelegateInvokeMethod?.Parameters.Select(FindStatedFact) ?? [], new LivenessState());
                    break;
                case IInvocationOperation call:
                    if (call.Instance is { } receiver && IsAccess(call.TargetMethod)) Require(receiver, Liveness.Alive);
                    VisitCall(call, call.TargetMethod, call.Instance, call.Arguments);
                    break;
                case IObjectCreationOperation { Constructor: { } constructor } creation:
                    VisitCall(creation, constructor, null, creation.Arguments);
                    break;
                case IAwaitOperation or IReturnOperation { Kind: OperationKind.YieldReturn }:
                    Destroy();
                    break;
            }
        }

        /// <summary>Whether the method reaches the entity's components or tags. What only asks about the archetype or the handle itself works for any handle but none.</summary>
        private static bool IsAccess(IMethodSymbol method) => method.Name is "Get" or "Set" or "Read" or "HasTag" or "SetTag" or "ClearTag" && LivenessPromises.IsHandle(method.ContainingType);

        private void VisitCall(IOperation call, IMethodSymbol method, IOperation? instance, ImmutableArray<IArgumentOperation> arguments)
        {
            // The handles' own members and operators take any handle.
            if (LivenessPromises.IsHandle(method.ContainingType) || method.MethodKind is MethodKind.UserDefinedOperator or MethodKind.BuiltinOperator or MethodKind.Conversion)
            {
                foreach (var argument in arguments.Where(static argument => argument.Parameter?.RefKind == RefKind.Out)) WriteOut(call, argument);
                return;
            }

            var isDestroying = rule._destroys.Destroys(method);
            foreach (var argument in arguments)
            {
                if (argument.Parameter is not { RefKind: not RefKind.Out } parameter || argument.ArgumentKind == ArgumentKind.DefaultValue) continue;
                if (argument.Value.Type?.TypeKind == TypeKind.Delegate) isDestroying |= VisitDelegate(argument, parameter, instance, arguments);
                var required = GetRequired(method, parameter);
                if (required is { } needed)
                {
                    Require(argument.Value, needed);
                    // The method may have filled the collection with whatever its parameter allows.
                    if (LivenessTypes.IsFillable(parameter.Type)) Share(argument.Value, parameter.Type, new(needed, LivenessCause.Parameter, parameter));
                }

                if (parameter.RefKind == RefKind.Ref && FindPlace(argument.Value) is { } written)
                    Write(written, FindSource(parameter.OriginalDefinition.Type, null, arguments) ?? LivenessFact.Unknown(LivenessCause.Parameter, parameter), null);
                // A library method that is written for any element only passes them on, unless it takes the collection as a whole and keeps it.
                else if (required is null && parameter.OriginalDefinition.Type is var taken && (taken is ITypeParameterSymbol || !LivenessTypes.MentionsTypeParameter(taken)))
                    Share(argument.Value, parameter.Type, LivenessFact.Unknown(LivenessCause.Collection));
            }

            if (instance is not null) Keep(method, instance, arguments);
            if (method.MethodKind == MethodKind.LocalFunction) NoteCall(method);
            if (isDestroying) Destroy();
            foreach (var argument in arguments.Where(static argument => argument.Parameter?.RefKind == RefKind.Out)) WriteOut(call, argument);
        }

        /// <summary>What the argument has to be. A delegate's own parameters are written with type parameters, so the type it is used with tells which are handles.</summary>
        private static Liveness? GetRequired(IMethodSymbol method, IParameterSymbol parameter) =>
            method.MethodKind == MethodKind.DelegateInvoke ? GetDelegatePromise(parameter)?.Liveness : LivenessPromises.FindRequired(parameter);

        private static LivenessFact? GetDelegatePromise(IParameterSymbol parameter) =>
            FindStatedFact(parameter) ?? (LivenessPromises.IsHandle(parameter.Type) && parameter.RefKind != RefKind.Ref ? new(Liveness.Alive) : null);

        private static LivenessFact? FindStatedFact(IParameterSymbol parameter) =>
            LivenessPromises.FindStated(parameter.OriginalDefinition) is { } stated ? new(stated, LivenessCause.Parameter, parameter) : null;

        /// <summary>
        /// Follows a lambda that is passed to a call, with what the call gives it: a library method passes on elements of its other arguments. Any other delegate
        /// counts on living entities, so what the call gives it has to be alive. True when the lambda can destroy entities.
        /// </summary>
        private bool VisitDelegate(IArgumentOperation argument, IParameterSymbol parameter, IOperation? instance, ImmutableArray<IArgumentOperation> arguments)
        {
            if (parameter.OriginalDefinition.Type is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke }) return false;
            var given = invoke.Parameters.Select(taken => LivenessTypes.MentionsTypeParameter(taken.Type) ? FindSource(taken.Type, instance, arguments) : FindStatedFact(taken)).ToArray();
            if (FindLambda(argument.Value) is { } lambda) return !IsStored(lambda) && AnalyzeCalledLambda(lambda, given);

            var target = (argument.Value as IDelegateCreationOperation)?.Target as IMethodReferenceOperation;
            var taken = target?.Method.Parameters ?? ((INamedTypeSymbol)argument.Value.Type!).DelegateInvokeMethod?.Parameters ?? [];
            for (var index = 0; index < given.Length && index < taken.Length; index++)
            {
                var required = target is null ? GetDelegatePromise(taken[index])?.Liveness : LivenessPromises.FindRequired(taken[index]);
                if (given[index] is { } fact && required is { } needed && LivenessPromises.IsHandle(taken[index].Type)) Require(argument.Value, fact, needed);
            }

            return target is not null && rule._destroys.Destroys(target.Method);
        }

        /// <summary>Follows a lambda that the call may run any number of times. What it does to the variables around it is known afterwards.</summary>
        private bool AnalyzeCalledLambda(IFlowAnonymousFunctionOperation lambda, LivenessFact?[] given)
        {
            while (true)
            {
                var result = AnalyzeLambda(lambda, given, state, isReporting: false);
                if (result.End is null || LivenessState.Join(state, result.End) is var after && after.KnowsTheSame(state)) break;
                state.Replace(after);
            }

            return AnalyzeLambda(lambda, given, state, isReporting).Destroys;
        }

        private void AnalyzeLambda(IFlowAnonymousFunctionOperation lambda, IEnumerable<LivenessFact?> given, LivenessState outer) => AnalyzeLambda(lambda, given, outer, isReporting);

        private FunctionResult AnalyzeLambda(IFlowAnonymousFunctionOperation lambda, IEnumerable<LivenessFact?> given, LivenessState outer, bool isReporting)
        {
            var entry = rule.CreateEntry(outer, lambda.Symbol);
            foreach (var (parameter, fact) in lambda.Symbol.Parameters.Zip(given, static (parameter, fact) => (parameter, fact)))
                if (fact is { } known) entry.Write(new(parameter), known, null);
            return rule._lambdas[lambda] = rule.AnalyzeFunction(graph.GetAnonymousFunctionControlFlowGraph(lambda, rule._cancellation), lambda.Symbol, entry, isReporting);
        }

        private static IFlowAnonymousFunctionOperation? FindLambda(IOperation value) => value switch
        {
            IDelegateCreationOperation creation => creation.Target as IFlowAnonymousFunctionOperation,
            IConversionOperation conversion => FindLambda(conversion.Operand),
            IFlowAnonymousFunctionOperation lambda => lambda,
            _ => null,
        };

        /// <summary>
        /// Everything that a library call can take a value of the type from: what it is called on, and each argument whose type is written with the same type
        /// parameters. A delegate gives what it returns. Null when there is none.
        /// </summary>
        private LivenessFact? FindSource(ITypeSymbol type, IOperation? instance, ImmutableArray<IArgumentOperation> arguments, bool isReturned = false)
        {
            LivenessFact? source = null;
            foreach (var argument in arguments)
            {
                if (argument.Parameter is not { RefKind: not RefKind.Out } parameter || !LivenessTypes.SharesTypeParameter(parameter.OriginalDefinition.Type, type)) continue;
                if (argument.Value.Type?.TypeKind == TypeKind.Delegate)
                {
                    if (parameter.OriginalDefinition.Type is INamedTypeSymbol { DelegateInvokeMethod: { ReturnsVoid: false } invoke } && LivenessTypes.SharesTypeParameter(invoke.ReturnType, type) &&
                        LivenessTypes.HoldsHandles(((INamedTypeSymbol)argument.Value.Type).DelegateInvokeMethod?.ReturnType))
                        Add(isReturned ? Evaluate(argument.Value) : LivenessFact.Unknown(LivenessCause.Unproven));
                }
                else if (LivenessTypes.HoldsHandles(argument.Value.Type)) Add(Evaluate(argument.Value));
            }

            if (instance is not null && LivenessTypes.SharesContainingTypeParameter(type)) Add(Evaluate(instance));
            return source;

            void Add(LivenessFact fact) => source = source?.Or(fact) ?? fact;
        }

        /// <summary>A handle that a call puts into a collection has to be what the collection promises, or the collection holds that one too from then on.</summary>
        private void Keep(IMethodSymbol method, IOperation collection, ImmutableArray<IArgumentOperation> arguments)
        {
            if (LookUps.Contains(method.Name)) return;
            foreach (var argument in arguments.Where(static argument => argument.Parameter is { RefKind: not RefKind.Out } parameter && argument.Value.Type?.TypeKind != TypeKind.Delegate &&
                LivenessTypes.SharesContainingTypeParameter(parameter.OriginalDefinition.Type) && LivenessTypes.HoldsHandles(argument.Value.Type)))
                Put(collection, argument.Value);
        }

        private void Put(IOperation collection, IOperation value)
        {
            if (FindTargetPromise(collection) is { } promised) Require(value, promised);
            else if (FindPlace(collection) is { } place && state.Find(place) is { } known) state.Learn(place, known.Or(Evaluate(value)));
        }

        /// <summary>Whoever else has the collection from now on may put handles into it.</summary>
        private void Share(IOperation collection, ITypeSymbol? sharedAs, LivenessFact added)
        {
            if (LivenessTypes.IsFillable(sharedAs) && FindPlace(collection) is { } place && state.Find(place) is { } known) state.Learn(place, known.Or(added));
        }

        private void NoteCall(IMethodSymbol function)
        {
            var entry = rule._localFunctions.TryGetValue(function, out var known) ? LivenessState.Join(known, state) : state.Copy();
            rule._localFunctions[function] = entry;
        }

        private void Destroy()
        {
            _destroys = true;
            state.Destroy();
        }

        private void Assign(IOperation target, IOperation value)
        {
            if (target is IDiscardOperation) return;
            if (target is IArrayElementReferenceOperation or IPropertyReferenceOperation { Property.IsIndexer: true } or IImplicitIndexerReferenceOperation)
            {
                if (LivenessTypes.HoldsHandles(value.Type ?? target.Type) && FindContainer(target) is { } collection) Put(collection, value);
                return;
            }

            if (FindTargetPromise(target) is { } promised) Require(value, promised);
            else if (target is IMemberReferenceOperation) Share(value, value.Type, LivenessFact.Unknown(LivenessCause.Collection));
            if (FindPlace(target) is { } place) Write(place, Evaluate(value), FindPlace(value));
        }

        private void Deconstruct(IOperation target, IOperation value)
        {
            var targets = target is IDeclarationExpressionOperation declaration ? declaration.Expression : target;
            if (targets is not ITupleOperation tuple)
            {
                Assign(targets, value);
                return;
            }

            var values = value is IConversionOperation conversion ? conversion.Operand : value;
            for (var index = 0; index < tuple.Elements.Length; index++)
            {
                if (values is ITupleOperation given) Deconstruct(tuple.Elements[index], given.Elements[index]);
                else WriteElement(tuple.Elements[index], EvaluateElement(values, index, tuple.Elements.Length));
            }
        }

        private void WriteElement(IOperation target, LivenessFact fact)
        {
            foreach (var element in target.DescendantsAndSelf().Where(static element => element is not (ITupleOperation or IDeclarationExpressionOperation)))
                if (FindPlace(element) is { } place) Write(place, fact, null);
        }

        /// <summary>One value of a deconstructed one. A record's own properties state more than the record does.</summary>
        private LivenessFact EvaluateElement(IOperation value, int index, int count)
        {
            var parts = value.Type?.IsTupleType == true ? null : value.Type?.GetMembers("Deconstruct").OfType<IMethodSymbol>().FirstOrDefault(method => method.Parameters.Length == count);
            var property = parts is null ? null : value.Type!.GetMembers(parts.Parameters[index].Name).OfType<IPropertySymbol>().FirstOrDefault();
            return property is null ? Evaluate(value) : EvaluateMember(property, value);
        }

        private void Write(LivenessPlace place, LivenessFact fact, LivenessPlace? source)
        {
            if (place.Root is ISymbol variable && rule._writtenElsewhere.Contains(variable)) return;
            state.Write(place, fact, source);
        }

        /// <summary>
        /// What a call leaves in an out argument. A method that returns whether it succeeded promises something only for when it did, which the condition that asks
        /// for it shows.
        /// </summary>
        private void WriteOut(IOperation call, IArgumentOperation argument)
        {
            if (FindPlace(argument.Value) is not { } place) return;
            var isAsked = call is IInvocationOperation { TargetMethod.ReturnType.SpecialType: SpecialType.System_Boolean };
            Write(place, isAsked ? LivenessFact.Unknown(LivenessCause.NotFound, argument.Parameter!.ContainingSymbol) : EvaluateOut(call, argument), null);
        }

        private LivenessFact EvaluateOut(IOperation call, IArgumentOperation argument)
        {
            var parameter = argument.Parameter!;
            var (instance, arguments) = call is IInvocationOperation invocation ? (invocation.Instance, invocation.Arguments) : (null, ((IObjectCreationOperation)call).Arguments);
            if (instance is not null && LivenessPromises.IsHandle(instance.Type)) return Evaluate(instance);
            if (LivenessPromises.FindRequired(parameter) is { } promised) return new(promised, LivenessCause.Parameter, parameter);
            return LivenessTypes.MentionsTypeParameter(parameter.OriginalDefinition.Type) && FindSource(parameter.OriginalDefinition.Type, instance, arguments, isReturned: true) is { } source
                ? source
                : LivenessFact.Unknown(LivenessCause.Returned, parameter.ContainingSymbol);
        }

        /// <summary>Learns from a condition that turned out true or false.</summary>
        internal void Learn(IOperation condition, bool isTrue)
        {
            switch (condition)
            {
                case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                    Learn(not.Operand, !isTrue);
                    break;
                case IFlowCaptureReferenceOperation reference when rule._captured.TryGetValue(reference.Id, out var captured):
                    Learn(captured, isTrue);
                    break;
                case IPropertyReferenceOperation { Property.Name: "IsAlive" or "IsNone", Instance: { } handle } asked when LivenessPromises.IsHandle(asked.Property.ContainingType):
                    LearnAnswer(FindPlace(handle), Evaluate(handle), asked.Property.Name, isTrue);
                    break;
                case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } comparison when LivenessPromises.IsHandle(comparison.LeftOperand.Type):
                    LearnEquality(comparison, isTrue == (comparison.OperatorKind == BinaryOperatorKind.Equals));
                    break;
                case IIsPatternOperation match:
                    Match(match.Pattern, isTrue, FindPlace(match.Value), Evaluate(match.Value), match.Value);
                    break;
                case IInvocationOperation call when isTrue:
                    foreach (var argument in call.Arguments.Where(static argument => argument.Parameter?.RefKind == RefKind.Out))
                        if (FindPlace(argument.Value) is { } place) Write(place, EvaluateOut(call, argument), null);
                    break;
            }
        }

        private void LearnAnswer(LivenessPlace? place, LivenessFact known, string question, bool isTrue)
        {
            if (place is not { } handle || handle.Root is ISymbol variable && rule._writtenElsewhere.Contains(variable)) return;
            var answer = question == "IsAlive" ? Liveness.Alive : Liveness.None;
            state.Learn(handle, known with { Liveness = isTrue ? answer : known.Liveness & ~answer });
        }

        /// <summary>Two equal handles name the same entity, so each is what both can be. One that differs from none is not none.</summary>
        private void LearnEquality(IBinaryOperation comparison, bool isEqual)
        {
            var (left, right) = (Evaluate(comparison.LeftOperand), Evaluate(comparison.RightOperand));
            LearnFrom(comparison.LeftOperand, left, right);
            LearnFrom(comparison.RightOperand, right, left);

            void LearnFrom(IOperation handle, LivenessFact known, LivenessFact other)
            {
                if (isEqual) LearnMatch(FindPlace(handle), known with { Liveness = known.Liveness & other.Liveness });
                else if (other.Liveness == Liveness.None) LearnMatch(FindPlace(handle), known with { Liveness = known.Liveness & ~Liveness.None });
            }
        }

        private void LearnMatch(LivenessPlace? place, LivenessFact fact)
        {
            if (place is { } handle && !(handle.Root is ISymbol variable && rule._writtenElsewhere.Contains(variable))) state.Learn(handle, fact);
        }

        private void Match(IPatternOperation pattern, bool isMatch, LivenessPlace? place, LivenessFact value, IOperation? source)
        {
            switch (pattern)
            {
                case INegatedPatternOperation negated:
                    Match(negated.Pattern, !isMatch, place, value, source);
                    break;
                case IBinaryPatternOperation both when isMatch == (both.OperatorKind == BinaryOperatorKind.And):
                    Match(both.LeftPattern, isMatch, place, value, source);
                    Match(both.RightPattern, isMatch, place, place is { } narrowed && state.Find(narrowed) is { } known ? known : value, source);
                    break;
                case IDeclarationPatternOperation { DeclaredSymbol: { } declared } when isMatch:
                    Write(new(declared), value, place);
                    break;
                case IRecursivePatternOperation recursive when isMatch || recursive is { DeclaredSymbol: null, DeconstructionSubpatterns.IsEmpty: true, PropertySubpatterns.Length: 1 }:
                    MatchMembers(recursive, isMatch, place, value);
                    break;
            }
        }

        private void MatchMembers(IRecursivePatternOperation pattern, bool isMatch, LivenessPlace? place, LivenessFact value)
        {
            foreach (var part in pattern.PropertySubpatterns)
            {
                if ((part.Member as IMemberReferenceOperation)?.Member is not { } member) continue;
                if (member.Name is "IsAlive" or "IsNone" && LivenessPromises.IsHandle(member.ContainingType))
                {
                    if (part.Pattern is IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: bool expected } })
                    {
                        LearnAnswer(place, value, member.Name, expected == isMatch);
                        // The variable that the pattern declares gets what the whole pattern shows.
                        if (place is null && expected == isMatch) value = value with { Liveness = member.Name == "IsAlive" ? Liveness.Alive : Liveness.None };
                        else if (place is { } asked && state.Find(asked) is { } known) value = known;
                    }
                }
                else
                {
                    var below = place?.Below(member.Name);
                    Match(part.Pattern, isMatch, below, below is { } reached && state.Find(reached) is { } known ? known : JudgeMember(member, value), null);
                }
            }

            if (isMatch && pattern.DeclaredSymbol is { } declared) Write(new(declared), value, place);
        }

        /// <summary>What can be known of the value: the fact of its place, or what the code it comes from promises.</summary>
        private LivenessFact Evaluate(IOperation value)
        {
            if (FindPlace(value) is { } place && state.Find(place) is { } known) return known;
            return value switch
            {
                IConversionOperation conversion => Evaluate(conversion.Operand),
                IDeclarationExpressionOperation declaration => Evaluate(declaration.Expression),
                ILiteralOperation or IDefaultValueOperation => new(value.Type is { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T } or ITypeParameterSymbol
                    ? Liveness.None : Liveness.Nothing),
                IFlowCaptureReferenceOperation reference when rule._captured.TryGetValue(reference.Id, out var captured) && FindPlace(captured) is not null => Evaluate(captured),
                IParameterReferenceOperation reference => LivenessPromises.FindStated(reference.Parameter.OriginalDefinition) is { } stated ? new(stated, LivenessCause.Parameter, reference.Parameter)
                    : LivenessFact.Unknown(LivenessPromises.FindRequired(reference.Parameter) is null ? LivenessCause.Parameter : LivenessCause.Captured, reference.Parameter),
                ILocalReferenceOperation => LivenessFact.Unknown(LivenessCause.Captured),
                IFieldReferenceOperation reference => EvaluateMember(reference.Field, reference.Instance),
                IPropertyReferenceOperation reference => EvaluateMember(reference.Property, reference.Instance),
                IArrayElementReferenceOperation or IImplicitIndexerReferenceOperation or IInlineArrayAccessOperation => FindContainer(value) is { } collection
                    ? AsElement(Evaluate(collection)) : LivenessFact.Unknown(LivenessCause.Collection),
                IInvocationOperation call => EvaluateCall(call),
                IObjectCreationOperation { Type.IsValueType: true, Arguments.IsEmpty: true } creation => new(LivenessTypes.LeavesDefaults(creation) ? Liveness.None : Liveness.Nothing),
                IObjectCreationOperation creation => EvaluateParts(creation.Arguments.Select(static argument => argument.Value)),
                IDelegateCreationOperation creation => EvaluateDelegate(creation.Target),
                // A new array counts as empty until it is filled, as one of strings that may not be null does.
                IArrayCreationOperation creation => EvaluateParts(creation.Initializer?.ElementValues ?? []),
                ICollectionExpressionOperation collection => EvaluateParts(collection.Elements.Select(static element => element is ISpreadOperation spread ? spread.Operand : element)),
                ITupleOperation tuple => EvaluateParts(tuple.Elements),
                IAnonymousObjectCreationOperation anonymous => EvaluateParts(anonymous.Initializers.Select(static part => part is ISimpleAssignmentOperation assignment ? assignment.Value : part)),
                _ => LivenessFact.Unknown(LivenessCause.Unproven),
            };
        }

        /// <summary>What something made of several values holds. Without any it holds nothing.</summary>
        private LivenessFact EvaluateParts(IEnumerable<IOperation> parts) =>
            parts.Where(static part => LivenessTypes.HoldsHandles(part.Type)).Aggregate(new LivenessFact(Liveness.Nothing), (all, part) => all.Or(Evaluate(part)));

        /// <summary>What a delegate gives each time it is called.</summary>
        private LivenessFact EvaluateDelegate(IOperation target) => target switch
        {
            IFlowAnonymousFunctionOperation lambda when rule._lambdas.TryGetValue(lambda, out var result) => result.Returned,
            IMethodReferenceOperation { Method: var method } => FindReturnPromise(method) ?? LivenessFact.Unknown(LivenessCause.Returned, method),
            _ => LivenessFact.Unknown(LivenessCause.Unproven),
        };

        private static LivenessFact? FindReturnPromise(IMethodSymbol method) => LivenessPromises.FindStatedReturn(method) is { } stated ? new(stated, LivenessCause.Returned, method)
            : LivenessPromises.PromisesReturn(method) && method.OriginalDefinition.ReturnType is not ITypeParameterSymbol ? new(Liveness.Alive) : null;

        private LivenessFact EvaluateMember(ISymbol member, IOperation? holder) => LivenessPromises.FindStated(member) is { } stated ? new(stated, LivenessCause.Member, member)
            : holder is null ? LivenessFact.Unknown(LivenessCause.Member, member)
            : JudgeMember(member, Evaluate(holder), holder.Type);

        /// <summary>
        /// What a member holds, by what its holder does. A collection's members and a tuple's give what is in them, and a struct or record holds what it was made
        /// of. A class may have got its handles elsewhere.
        /// </summary>
        private static LivenessFact JudgeMember(ISymbol member, LivenessFact holder, ITypeSymbol? holderType = null)
        {
            if (LivenessPromises.FindStated(member) is { } stated) return new(stated, LivenessCause.Member, member);
            var type = (member.OriginalDefinition as IPropertySymbol)?.Type ?? (member.OriginalDefinition as IFieldSymbol)?.Type;
            if (LivenessTypes.MentionsTypeParameter(type) || member.ContainingType.IsTupleType || member.Name == "Current") return AsElement(holder);
            return member.ContainingType is { IsValueType: true } or { IsRecord: true } or { IsAnonymousType: true } && !holder.Allows(Liveness.Dead) && holderType?.TypeKind != TypeKind.TypeParameter
                ? holder
                : LivenessFact.Unknown(LivenessCause.Member, member);
        }

        /// <summary>What comes out of a collection of which nothing is known comes from a collection, whatever the collection itself comes from.</summary>
        private static LivenessFact AsElement(LivenessFact collection) =>
            collection is { Liveness: Liveness.Unknown, Cause: not LivenessCause.Destroyed } ? LivenessFact.Unknown(LivenessCause.Collection) : collection;

        private LivenessFact EvaluateCall(IInvocationOperation call)
        {
            var method = call.TargetMethod;
            // Narrowing keeps the entity.
            if (call.Instance is { } handle && method.Name == "As" && LivenessPromises.IsHandle(method.ContainingType)) return Evaluate(handle);
            // Nothing holds a lambda to what its delegate returns, so what counts is where the delegate comes from.
            if (method.MethodKind == MethodKind.DelegateInvoke && LivenessPromises.FindStatedReturn(method) is null)
                return Evaluate(call.Instance!) is { Liveness: not Liveness.Unknown } known ? known : LivenessFact.Unknown(LivenessCause.Returned, method);
            if (FindReturnPromise(method) is { } promised) return promised;
            var type = method.OriginalDefinition.ReturnType;
            var source = method.Name == "GetEnumerator" ? Evaluate(call.Instance ?? call.Arguments[0].Value) : LivenessTypes.MentionsTypeParameter(type)
                ? FindSource(type, call.Instance, call.Arguments, isReturned: true) : null;
            if (source is not { } found) return LivenessFact.Unknown(LivenessCause.Returned, method);
            if (Filters.Contains(method.Name) && FindFiltered(call) is { } filtered) found = filtered;
            return AsElement(!call.IsImplicit && (method.Name.EndsWith("OrDefault", System.StringComparison.Ordinal) || method.Name is "Find" or "FindLast") ? found.Or(new(Liveness.None)) : found);
        }

        /// <summary>What the condition of a filter shows of the elements it lets through.</summary>
        private LivenessFact? FindFiltered(IInvocationOperation call)
        {
            if (call.Arguments.Select(static argument => FindLambda(argument.Value)).FirstOrDefault(static lambda => lambda is not null) is not { } lambda ||
                !rule._lambdas.TryGetValue(lambda, out var result) || lambda.Symbol.Parameters.Length == 0)
                return null;
            return result.WhenTrue is { } state ? state.Find(new(lambda.Symbol.Parameters[0])) : new LivenessFact(Liveness.Nothing);
        }

        /// <summary>
        /// The place that the operation names, or null for what has none, such as an element. A narrowed or converted handle and the value of a nullable one are in
        /// the place of what they come from, because a check of one holds for the other.
        /// </summary>
        private LivenessPlace? FindPlace(IOperation? operation)
        {
            switch (operation)
            {
                case ILocalReferenceOperation reference:
                    return new(reference.Local);
                case IParameterReferenceOperation reference:
                    return new(reference.Parameter);
                case IInstanceReferenceOperation:
                    return new(LivenessPlace.This);
                case IFieldReferenceOperation { Instance: null } reference:
                    return new(reference.Field);
                case IFieldReferenceOperation reference:
                    return FindPlace(reference.Instance)?.Below(reference.Field.Name);
                case IPropertyReferenceOperation { Instance: { } instance, Arguments.IsEmpty: true } reference:
                    return IsNullable(instance.Type) ? FindPlace(instance) : FindPlace(instance)?.Below(reference.Property.Name);
                case IPropertyReferenceOperation { Arguments.IsEmpty: true } reference:
                    return new(reference.Property);
                case IConversionOperation conversion:
                    return FindPlace(conversion.Operand);
                case IDeclarationExpressionOperation declaration:
                    return FindPlace(declaration.Expression);
                case IFlowCaptureReferenceOperation reference:
                    return rule._captured.TryGetValue(reference.Id, out var captured) && FindPlace(captured) is { } place ? place : new(reference.Id);
                case IInvocationOperation { Instance: { } instance, TargetMethod: { Name: "As" or "GetValueOrDefault", Parameters.IsEmpty: true } }
                    when LivenessPromises.IsHandle(instance.Type):
                    return FindPlace(instance);
                default:
                    return null;
            }
        }

        private static bool IsNullable(ITypeSymbol? type) => type?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

        private static IOperation? FindContainer(IOperation element) => element switch
        {
            IArrayElementReferenceOperation reference => reference.ArrayReference,
            IPropertyReferenceOperation reference => reference.Instance,
            IImplicitIndexerReferenceOperation reference => reference.Instance,
            IInlineArrayAccessOperation access => access.Instance,
            _ => null,
        };

        /// <summary>What is stated of the place that a value is put into, or of the collection it is put into, or null when nothing is.</summary>
        private Liveness? FindTargetPromise(IOperation target) => target switch
        {
            IFieldReferenceOperation reference => LivenessPromises.FindStated(reference.Field),
            IPropertyReferenceOperation { Property.IsIndexer: false } reference => LivenessPromises.FindStated(reference.Property) ??
                (reference.Instance is { } instance && LivenessTypes.MentionsTypeParameter(reference.Property.OriginalDefinition.Type) ? FindTargetPromise(instance) : null),
            IParameterReferenceOperation { Parameter: { RefKind: not RefKind.Out } parameter } when !LivenessPromises.IsHandle(parameter.Type) || parameter.RefKind == RefKind.Ref =>
                LivenessPromises.FindStated(parameter.OriginalDefinition),
            IFlowCaptureReferenceOperation reference => rule._captured.TryGetValue(reference.Id, out var captured) ? FindTargetPromise(captured) : null,
            _ => null,
        };

        /// <summary>
        /// Looks at how the block leaves its function: what it returns, and whether a handle that it hands back is what the method promises. An out parameter of a
        /// method that returns whether it succeeded only has to be when it did.
        /// </summary>
        /// <param name="ends">What is known at the end of each block that was looked at before this one.</param>
        internal FunctionResult VisitExit(BasicBlock block, IMethodSymbol? method, FunctionResult result, LivenessState?[] ends)
        {
            var isEnd = block.Kind == BasicBlockKind.Exit;
            if (block.FallThroughSuccessor?.Semantics != ControlFlowBranchSemantics.Return && !isEnd) return result;
            var value = isEnd ? null : block.BranchValue;
            var isAsked = method?.ReturnType.SpecialType == SpecialType.System_Boolean;
            if (value is not null)
            {
                result = result with { Returned = result.Returned.Or(Evaluate(value)) };
                if (method is { MethodKind: not MethodKind.AnonymousFunction } && LivenessPromises.PromisesReturn(method)) Require(value, Liveness.Alive);
            }

            // A method that returns a value has checked its out parameters where it did.
            if (isEnd && method?.ReturnsVoid != true) return result;
            var success = isAsked && value is not null ? FindWhenTrue(block, value, ends) : state;
            if (isAsked && success is not null) result = result with { WhenTrue = result.WhenTrue is { } known ? LivenessState.Join(known, success) : success };
            foreach (var parameter in method?.Parameters.Where(static parameter => parameter.RefKind == RefKind.Out) ?? [])
            {
                // What an attribute states is the author's word.
                if (LivenessPromises.FindStated(parameter) is not null || !LivenessPromises.IsHandle(parameter.Type) || success?.Find(new(parameter)) is not { } known) continue;
                Report(parameter.Locations.FirstOrDefault() ?? Location.None, parameter.Name, known, Liveness.Alive);
            }

            return result;
        }

        /// <summary>
        /// What is known where the value that the block returns is true, or null when it never is. A value made of conditions was put together in the blocks before,
        /// each of which knows more than what they have in common.
        /// </summary>
        private LivenessState? FindWhenTrue(BasicBlock block, IOperation value, LivenessState?[] ends)
        {
            var parts = new List<(LivenessState State, IOperation Value)>();
            foreach (var before in block.Operations.IsEmpty && value is IFlowCaptureReferenceOperation ? block.Predecessors.Select(static branch => branch.Source) : [])
                if (ends[before.Ordinal] is { } end && before.Operations.LastOrDefault() is IFlowCaptureOperation capture && capture.Id.Equals(((IFlowCaptureReferenceOperation)value).Id))
                    parts.Add((end.Copy(), capture.Value));
            if (parts.Count != block.Predecessors.Length || parts.Count == 0) parts = [(state.Copy(), value)];

            LivenessState? all = null;
            foreach (var (known, part) in parts.Where(static part => part.Value.ConstantValue is not { HasValue: true, Value: false }))
            {
                new Visitor(rule, graph, known, isReporting: false).Learn(part, isTrue: true);
                all = all is null ? known : LivenessState.Join(all, known);
            }

            return all;
        }

        private void Require(IOperation handle, Liveness required) => Require(handle, Evaluate(handle), required);

        private void Require(IOperation handle, LivenessFact known, Liveness required) => Report(handle.Syntax.GetLocation(), handle.Syntax.ToString(), known, required);

        private void Report(Location location, string handle, LivenessFact known, Liveness required)
        {
            if (!isReporting || (known.Liveness & ~required) == 0 || !rule._reported.Add(location)) return;
            rule._report(Diagnostic.Create(Diagnostics.MaybeDeadEntity, location, handle, Explain(known)));
        }

        private static string Explain(LivenessFact known)
        {
            if (!known.Allows(Liveness.Dead)) return "may be none; check IsNone first";
            var reason = known switch
            {
                { Cause: LivenessCause.Destroyed } => "entities may have been destroyed since it was known to be alive",
                { Cause: LivenessCause.Collection } => "it comes from a collection",
                { Cause: LivenessCause.Member, Source: { } member } => $"nothing keeps {(member is IFieldSymbol ? "field" : "property")} '{member.ContainingType.Name}.{member.Name}' alive",
                { Cause: LivenessCause.Parameter, Source: { } parameter } => $"parameter '{parameter.Name}' promises nothing",
                { Cause: LivenessCause.Returned, Source: { } method } => $"'{method.Name}' promises nothing",
                { Cause: LivenessCause.Captured } => "it was captured and may be used at any later time",
                { Cause: LivenessCause.NotFound, Source: { } method } => $"'{method.Name}' may have failed",
                _ => "nothing shows that it is alive",
            };
            return $"may name an entity that is gone: {reason}; check IsAlive first";
        }
    }
}
