using System.Reflection;

namespace StarEcs;

internal sealed class StageCatalog
{
    private readonly StageInfo[] _stages;
    private readonly Dictionary<Type, StageInfo> _byType;

    private StageCatalog(StageInfo[] stages)
    {
        _stages = stages;
        _byType = stages.ToDictionary(stage => stage.Type);
    }

    internal static StageCatalog Create(IEnumerable<Type> stageTypes)
    {
        ArgumentNullException.ThrowIfNull(stageTypes);
        var stages = new List<StageInfo>();
        var seen = new HashSet<Type>();
        foreach (Type type in stageTypes)
        {
            if (type is null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters || !seen.Add(type))
            {
                throw new InvalidOperationException($"{type} is not a unique concrete stage class.");
            }
            for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
            {
                if (current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length != 0)
                {
                    throw new InvalidOperationException($"Stage {type} contains instance data on {current}.");
                }
            }

            bool isBase = type.IsDefined(typeof(IsStageAttribute), false);
            var relations = new List<StageRelation>();
            var relationSet = new HashSet<StageRelation>();
            foreach (Attribute attribute in type.GetCustomAttributes(false))
            {
                (StageRelationKind Kind, IReadOnlyList<Type>? Targets)? declared = attribute switch
                {
                    IsStageThatUpdatesBeforeAttribute before => (StageRelationKind.Before, before.Stages),
                    IsStageThatUpdatesInAttribute inside => (StageRelationKind.In, inside.Stages),
                    IsStageThatUpdatesAfterAttribute after => (StageRelationKind.After, after.Stages),
                    _ => null,
                };
                if (declared is not var (kind, targets)) continue;
                if (targets is null || targets.Any(target => target is null)) throw new InvalidOperationException($"Stage {type} has a {kind} relation to a null stage.");
                if (targets.Count == 0) throw new InvalidOperationException($"Stage {type} has a {kind} relation that names no stages.");
                foreach (Type target in targets)
                {
                    var relation = new StageRelation(kind, target);
                    if (!relationSet.Add(relation)) throw new InvalidOperationException($"Stage {type} repeats {kind} relation to {relation.Target}.");
                    relations.Add(relation);
                }
            }

            if (isBase == (relations.Count != 0)) throw new InvalidOperationException($"Stage {type} must be either a base stage or a related stage.");
            stages.Add(new StageInfo(type, isBase, relations.ToArray()));
        }

        var catalog = new StageCatalog(stages.ToArray());
        foreach (StageInfo stage in catalog._stages)
        {
            foreach (StageRelation relation in stage.Relations)
            {
                if (!catalog._byType.ContainsKey(relation.Target)) throw new InvalidOperationException($"Stage {stage.Type} targets missing stage {relation.Target}.");
                if (relation.Target == stage.Type) throw new InvalidOperationException($"Stage {stage.Type} cannot target itself.");
            }
        }

        BuildGraph(catalog._stages);
        return catalog;
    }

    internal StagePlan Compile(UpdatesRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var active = new HashSet<Type>();
        foreach (Type type in rules.BaseStages)
        {
            if (!_byType.TryGetValue(type, out StageInfo? stage) || !stage.IsBase) throw new InvalidOperationException($"{type} is not a registered base stage.");
            active.Add(type);
        }

        // ponytail: O(stage²) activation at startup; add reverse relation indexes if mod stage counts make profile compilation slow.
        bool changed;
        do
        {
            changed = false;
            foreach (StageInfo stage in _stages)
            {
                if (active.Contains(stage.Type) || !stage.Relations.Any(relation => active.Contains(relation.Target))) continue;
                active.Add(stage.Type);
                changed = true;
            }
        }
        while (changed);

        StageInfo[] selected = _stages.Where(stage => active.Contains(stage.Type)).ToArray();
        var (predecessorCounts, successors) = BuildGraph(selected);
        return new StagePlan(selected.Select(stage => stage.Type).ToArray(), predecessorCounts, successors);
    }

    private static (int[] PredecessorCounts, int[][] Successors) BuildGraph(StageInfo[] stages)
    {
        var indices = stages.Select((stage, index) => (stage.Type, index)).ToDictionary(pair => pair.Type, pair => pair.index);
        var nodeCount = stages.Length * 3;
        var successors = Enumerable.Range(0, nodeCount).Select(_ => new List<int>()).ToArray();
        var predecessorCounts = new int[nodeCount];
        static int Start(int stage) => stage * 3;
        static int Updated(int stage) => stage * 3 + 1;
        static int Finished(int stage) => stage * 3 + 2;
        void AddEdge(int from, int to)
        {
            successors[from].Add(to);
            predecessorCounts[to]++;
        }

        for (int index = 0; index < stages.Length; index++)
        {
            AddEdge(Start(index), Updated(index));
            AddEdge(Updated(index), Finished(index));
            foreach (StageRelation relation in stages[index].Relations)
            {
                if (!indices.TryGetValue(relation.Target, out int target))
                    throw new InvalidOperationException($"Stage {stages[index].Type} waits for inactive stage {relation.Target}.");

                switch (relation.Kind)
                {
                    case StageRelationKind.Before:
                        AddEdge(Finished(index), Start(target));
                        break;
                    case StageRelationKind.In:
                        AddEdge(Updated(target), Start(index));
                        AddEdge(Finished(index), Finished(target));
                        break;
                    case StageRelationKind.After:
                        AddEdge(Finished(target), Start(index));
                        break;
                }
            }
        }

        int[] remaining = [.. predecessorCounts];
        var ready = new Queue<int>(Enumerable.Range(0, remaining.Length).Where(node => remaining[node] == 0));
        int visited = 0;
        while (ready.TryDequeue(out int node))
        {
            visited++;
            foreach (int successor in successors[node])
                if (--remaining[successor] == 0) ready.Enqueue(successor);
        }

        if (visited != remaining.Length)
        {
            Type[] unresolved = Enumerable.Range(0, remaining.Length).Where(node => remaining[node] != 0)
                .Select(node => stages[node / 3].Type).Distinct().ToArray();
            throw new InvalidOperationException($"Stage relations contain a cycle. Unresolved stages: {string.Join(", ", unresolved.Select(type => type.ToString()))}.");
        }

        return (predecessorCounts, Array.ConvertAll(successors, static list => list.ToArray()));
    }

    private sealed record StageInfo(Type Type, bool IsBase, StageRelation[] Relations);
    private readonly record struct StageRelation(StageRelationKind Kind, Type Target);
    private enum StageRelationKind { Before, In, After }
}

internal sealed class StagePlan(Type[] stageTypes, int[] predecessorCounts, int[][] successors)
{
    internal Type[] StageTypes { get; } = stageTypes;

    internal int[] PredecessorCounts { get; } = predecessorCounts;

    internal int[][] Successors { get; } = successors;
}
