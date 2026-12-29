using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace StarEcs.Generators;

/// <summary>
/// Reports a spawn that some path through its method leaves without a commit. The spawn is a ref struct, so nothing but the method that opened it, or one it
/// is passed to, can commit it. Passing or returning it hands the commit on, so those count as one. A path that ends in an exception needs none, because an
/// exception ends the program.
/// </summary>
internal static class SpawnCommitRule
{
    internal static void Analyze(OperationBlockAnalysisContext context)
    {
        // A constructor's initializer and body are two blocks of one graph.
        var analyzed = new HashSet<IOperation>();
        foreach (var block in context.OperationBlocks.Where(static block => block.DescendantsAndSelf().Any(IsSpawn)))
        {
            var graph = context.GetControlFlowGraph(block);
            if (analyzed.Add(graph.OriginalOperation)) AnalyzeGraph(context, graph);
        }
    }

    private static bool IsSpawn(IOperation operation) => operation is IInvocationOperation { Type: { } type } && StarEcsSymbols.IsSpawn(type);

    private static void AnalyzeGraph(OperationBlockAnalysisContext context, ControlFlowGraph graph)
    {
        foreach (var function in graph.LocalFunctions) AnalyzeGraph(context, graph.GetLocalFunctionControlFlowGraph(function, context.CancellationToken));
        foreach (var block in graph.Blocks.Where(static block => block.IsReachable))
        {
            var statements = GetStatements(block);
            for (var index = 0; index < statements.Count; index++)
            {
                foreach (var operation in statements[index].DescendantsAndSelf())
                {
                    if (operation is IFlowAnonymousFunctionOperation lambda) AnalyzeGraph(context, graph.GetAnonymousFunctionControlFlowGraph(lambda, context.CancellationToken));
                    if (!IsSpawn(operation) || !IsLost(graph, block, index, operation)) continue;
                    var type = operation.Type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UncommittedSpawn, operation.Syntax.GetLocation(), type));
                }
            }
        }
    }

    /// <summary>The block's operations, and last the value it returns or branches on.</summary>
    private static List<IOperation> GetStatements(BasicBlock block)
    {
        var statements = block.Operations.ToList();
        if (block.BranchValue is { } value) statements.Add(value);
        return statements;
    }

    /// <summary>Whether the spawn opened in the statement can reach the end of its method, or be overwritten, before anything commits it.</summary>
    private static bool IsLost(ControlFlowGraph graph, BasicBlock block, int statement, IOperation spawn)
    {
        var holders = new Holders();
        var use = holders.ReadUse(spawn);
        if (use != SpawnUse.Kept) return use != SpawnUse.Committed;

        var visited = new Dictionary<int, List<Holders>>();
        var pending = new Stack<(BasicBlock Block, int Start, Holders Holders)>();
        pending.Push((block, statement + 1, holders));
        while (pending.Count != 0)
        {
            var (current, start, state) = pending.Pop();
            var end = GetStatements(current).Skip(start).Select(state.ReadStatement).FirstOrDefault(static next => next is SpawnUse.Committed or SpawnUse.Overwritten);
            if (end == SpawnUse.Overwritten) return true;
            if (end == SpawnUse.Committed) continue;
            foreach (var branch in new[] { current.FallThroughSuccessor, current.ConditionalSuccessor })
            {
                // A branch without a destination throws.
                if (branch?.Destination is not { } destination || branch.FinallyRegions.Any(region => IsCommittedIn(graph, region, state))) continue;
                if (destination.Kind == BasicBlockKind.Exit) return true;
                var next = state.Copy();
                if (MarkVisited(visited, destination.Ordinal, next)) pending.Push((destination, 0, next));
            }
        }

        return false;
    }

    /// <summary>Whether every normal path through the finally region commits the spawn without overwriting all of its holders.</summary>
    private static bool IsCommittedIn(ControlFlowGraph graph, ControlFlowRegion region, Holders holders)
    {
        var visited = new Dictionary<int, List<Holders>>();
        var pending = new Stack<(BasicBlock Block, Holders Holders)>();
        pending.Push((graph.Blocks[region.FirstBlockOrdinal], holders.Copy()));
        while (pending.Count != 0)
        {
            var (current, state) = pending.Pop();
            var end = GetStatements(current).Select(state.ReadStatement).FirstOrDefault(static next => next is SpawnUse.Committed or SpawnUse.Overwritten);
            if (end == SpawnUse.Overwritten) return false;
            if (end == SpawnUse.Committed) continue;
            foreach (var branch in new[] { current.FallThroughSuccessor, current.ConditionalSuccessor })
            {
                if (branch is null) continue;
                // A path that leaves by throwing needs no commit.
                if (branch.Semantics is ControlFlowBranchSemantics.Throw or ControlFlowBranchSemantics.Rethrow) continue;
                if (branch.Destination is not { } destination) return false;
                if (destination.Ordinal < region.FirstBlockOrdinal || destination.Ordinal > region.LastBlockOrdinal) return false;
                var next = state.Copy();
                if (MarkVisited(visited, destination.Ordinal, next)) pending.Push((destination, next));
            }
        }

        return true;
    }

    private static bool MarkVisited(Dictionary<int, List<Holders>> visited, int ordinal, Holders holders)
    {
        if (!visited.TryGetValue(ordinal, out var seen))
        {
            visited[ordinal] = [holders.Copy()];
            return true;
        }

        if (seen.Any(existing => existing.KnowsTheSame(holders))) return false;
        seen.Add(holders.Copy());
        return true;
    }

    private enum SpawnUse
    {
        /// <summary>It is dropped, or only a member other than the commit is used, so the spawn goes no further.</summary>
        Read,

        /// <summary>It is stored in a local or in one of the graph's temporaries, which hold it from then on.</summary>
        Kept,

        /// <summary>The last local or temporary that holds it gets another value.</summary>
        Overwritten,

        /// <summary>It is committed, or handed on to code that can commit it.</summary>
        Committed,
    }

    /// <summary>The locals and graph temporaries that hold one spawn. A copy holds the same spawn, so a commit through any of them counts.</summary>
    private sealed class Holders
    {
        private readonly HashSet<ILocalSymbol> _locals = new(SymbolEqualityComparer.Default);
        private readonly HashSet<CaptureId> _captures = [];

        internal Holders Copy()
        {
            var copy = new Holders();
            copy._locals.UnionWith(_locals);
            copy._captures.UnionWith(_captures);
            return copy;
        }

        internal bool KnowsTheSame(Holders other) => _locals.SetEquals(other._locals) && _captures.SetEquals(other._captures);

        /// <summary>What the statement does with the spawn, by its most decisive use.</summary>
        internal SpawnUse ReadStatement(IOperation statement)
        {
            var uses = statement.DescendantsAndSelf().Where(Holds).Select(ReadUse).ToArray();
            if (uses.Contains(SpawnUse.Committed)) return SpawnUse.Committed;
            if (uses.Contains(SpawnUse.Kept)) return SpawnUse.Kept;
            return uses.Contains(SpawnUse.Overwritten) ? SpawnUse.Overwritten : SpawnUse.Read;
        }

        /// <summary>What is done with the value, which is the spawn or a holder of it. A local or temporary that it is stored in becomes a holder.</summary>
        internal SpawnUse ReadUse(IOperation value)
        {
            switch (value.Parent)
            {
                case IExpressionStatementOperation:
                case IMemberReferenceOperation:
                case ISimpleAssignmentOperation { Target: IDiscardOperation }:
                    return SpawnUse.Read;
                case IInvocationOperation call when call.Instance == value:
                    return call.TargetMethod.Name == "Commit" ? SpawnUse.Committed : SpawnUse.Read;
                case ISimpleAssignmentOperation assignment when assignment.Target == value:
                    if (Holds(assignment.Value)) return SpawnUse.Kept;
                    Remove(assignment.Target);
                    return _locals.Count == 0 && _captures.Count == 0 ? SpawnUse.Overwritten : SpawnUse.Read;
                case ISimpleAssignmentOperation { Target: ILocalReferenceOperation target, Parent: null or IExpressionStatementOperation }:
                    _locals.Add(target.Local);
                    return SpawnUse.Kept;
                case IFlowCaptureOperation capture:
                    _captures.Add(capture.Id);
                    return SpawnUse.Kept;
                default:
                    return SpawnUse.Committed;
            }
        }

        private void Remove(IOperation target)
        {
            if (target is ILocalReferenceOperation local) _locals.Remove(local.Local);
            else if (target is IFlowCaptureReferenceOperation capture) _captures.Remove(capture.Id);
        }

        private bool Holds(IOperation operation) => operation switch
        {
            ILocalReferenceOperation local => _locals.Contains(local.Local),
            IFlowCaptureReferenceOperation capture => _captures.Contains(capture.Id),
            _ => false,
        };
    }
}
