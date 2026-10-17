using System.Collections.Concurrent;
using System.Reflection;

namespace StarEcs;

public sealed class UpdateRuntime : IDisposable
{
    private readonly Dictionary<UpdatesRules, FramePlan> _profiles;
    private int _state;

    private UpdateRuntime(ManagerBag managers, Dictionary<UpdatesRules, FramePlan> profiles)
    {
        Managers = managers;
        _profiles = profiles;
    }

    public ManagerBag Managers { get; }

    /// <summary>Discovers stages and managers in the assemblies listed in <see cref="EcsSettings.Assemblies"/>, so StarEcs must be initialized.</summary>
    public static UpdateRuntime Create(params UpdatesRules[] profiles)
    {
        var declarations = Discover(ProgramState.Assemblies);
        return CreateFromTypes(declarations.Stages, declarations.Managers, profiles);
    }

    internal static UpdateRuntime CreateFromTypes(IEnumerable<Type> stageTypes, IEnumerable<Type> managerTypes, params UpdatesRules[] profiles)
    {
        ArgumentNullException.ThrowIfNull(stageTypes);
        ArgumentNullException.ThrowIfNull(managerTypes);
        ArgumentNullException.ThrowIfNull(profiles);
        Type[] stages = stageTypes.ToArray();
        Type[] managers = managerTypes.ToArray();
        StageCatalog catalog = StageCatalog.Create(stages);
        var compiled = new Dictionary<UpdatesRules, StagePlan>();
        foreach (UpdatesRules rules in profiles)
        {
            if (rules is null) throw new InvalidOperationException("A registered update profile is null.");
            if (!compiled.TryAdd(rules, catalog.Compile(rules))) throw new InvalidOperationException("An update profile is registered more than once.");
        }

        var knownStages = stages.ToHashSet();
        var methods = new List<(Type Manager, MethodInfo Method, Type Stage)>();
        foreach (Type manager in managers)
        {
            if (manager is null) throw new InvalidOperationException("A registered manager type is null.");
            for (Type? baseType = manager.BaseType; baseType is not null && baseType != typeof(object); baseType = baseType.BaseType)
            {
                foreach (MethodInfo inherited in baseType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (inherited.IsDefined(typeof(UpdatesInAttribute), false))
                    {
                        throw new InvalidOperationException($"Manager {manager} inherits annotated update method {baseType}.{inherited.Name}.");
                    }
                }
            }

            foreach (MethodInfo method in manager.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                UpdatesInAttribute? updatesIn = method.GetCustomAttribute<UpdatesInAttribute>(false);
                if (updatesIn is null) continue;
                if (method.IsStatic || method.ContainsGenericParameters || method.ReturnType != typeof(void) ||
                    method.IsDefined(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute), false) ||
                    method.GetParameters() is not [{ ParameterType: var parameterType }] || parameterType != typeof(UpdateContext))
                {
                    throw new InvalidOperationException($"Update method {manager}.{method.Name} must be an instance void method taking one UpdateContext.");
                }

                Type? stage = updatesIn.Stage;
                if (stage is null) throw new InvalidOperationException($"Update method {manager}.{method.Name} targets a null stage.");
                if (!knownStages.Contains(stage)) throw new InvalidOperationException($"Update method {manager}.{method.Name} targets missing stage {stage}.");
                methods.Add((manager, method, stage));
            }
        }

        ManagerBag bag = ManagerBag.Create(managers);
        try
        {
            var byStage = stages.ToDictionary(stage => stage, _ => new List<Action<UpdateContext>>());
            foreach (var (manager, method, stage) in methods)
            {
                try { byStage[stage].Add(method.CreateDelegate<Action<UpdateContext>>(bag.Get(manager))); }
                catch (Exception exception) { throw new InvalidOperationException($"Cannot bind update method {manager}.{method.Name}.", exception); }
            }

            var framePlans = new Dictionary<UpdatesRules, FramePlan>();
            foreach (var (rules, plan) in compiled)
            {
                Action<UpdateContext>[][] callbacks = plan.StageTypes.Select(stage => byStage[stage].ToArray()).ToArray();
                framePlans.Add(rules, new FramePlan(plan, callbacks));
            }

            return new UpdateRuntime(bag, framePlans);
        }
        catch (Exception failure)
        {
            try { bag.Dispose(); }
            catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
            throw;
        }
    }

    /// <summary>Stages carry <see cref="IsStageAttribute"/> or a relation attribute, and managers carry <see cref="IsManagerAttribute"/>.</summary>
    internal static (Type[] Stages, Type[] Managers) Discover(IReadOnlyList<Assembly> assemblies)
    {
        Type[] stages =
        [
            .. TypeHelper.GetAllTypesWithAttributeIn<IsStageAttribute>(assemblies)
                .Concat(TypeHelper.GetAllTypesWithAttributeIn<IsStageThatUpdatesBeforeAttribute>(assemblies))
                .Concat(TypeHelper.GetAllTypesWithAttributeIn<IsStageThatUpdatesInAttribute>(assemblies))
                .Concat(TypeHelper.GetAllTypesWithAttributeIn<IsStageThatUpdatesAfterAttribute>(assemblies))
                .Distinct(),
        ];
        return (stages, [.. TypeHelper.GetAllTypesWithAttributeIn<IsManagerAttribute>(assemblies)]);
    }

    public Task RunTickAsync(UpdatesRules rules, UpdateContext context)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);
        if (!_profiles.TryGetValue(rules, out FramePlan? plan)) throw new InvalidOperationException("This update profile was not registered at startup.");
        int state = Interlocked.CompareExchange(ref _state, 1, 0);
        if (state != 0) throw new InvalidOperationException(state == 1 ? "An update tick is already running." : "The update runtime is faulted or disposed.");
        return RunTickCoreAsync(plan, context);
    }

    private async Task RunTickCoreAsync(FramePlan plan, UpdateContext context)
    {
        try
        {
            await ExecuteAsync(plan, context).ConfigureAwait(false);
            Volatile.Write(ref _state, 0);
        }
        catch
        {
            Volatile.Write(ref _state, 2);
            throw;
        }
    }

    private static async Task ExecuteAsync(FramePlan frame, UpdateContext context)
    {
        StagePlan plan = frame.Plan;
        var signals = Enumerable.Range(0, plan.Prerequisites.Length)
            .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var failures = new ConcurrentQueue<Exception>();
        var failureLock = new object();
        bool failed = false;

        Task WaitFor(int eventId) => Task.WhenAll(plan.Prerequisites[eventId].Select(predecessor => signals[predecessor].Task));

        async Task RunStageAsync(int stageIndex)
        {
            int start = stageIndex * 3;
            int updated = start + 1;
            int finished = start + 2;
            try
            {
                await WaitFor(start).ConfigureAwait(false);
                lock (failureLock)
                {
                    if (failed) throw new OperationCanceledException("The update tick has failed.");
                    signals[start].TrySetResult(true);
                }

                Task[] methods = frame.Callbacks[stageIndex].Select(callback => Task.Run(() =>
                {
                    lock (failureLock) { if (failed) return; }
                    try { callback(context); }
                    catch (Exception exception)
                    {
                        failures.Enqueue(exception);
                        lock (failureLock) { failed = true; }
                        throw;
                    }
                })).ToArray();
                await Task.WhenAll(methods).ConfigureAwait(false);
                lock (failureLock)
                {
                    if (failed) throw new OperationCanceledException("The update tick has failed.");
                    signals[updated].TrySetResult(true);
                }

                await WaitFor(finished).ConfigureAwait(false);
                lock (failureLock)
                {
                    if (failed) throw new OperationCanceledException("The update tick has failed.");
                    signals[finished].TrySetResult(true);
                }
            }
            catch (Exception exception)
            {
                lock (failureLock)
                {
                    if (!failed) failures.Enqueue(exception);
                    failed = true;
                }

                signals[start].TrySetException(exception);
                signals[updated].TrySetException(exception);
                signals[finished].TrySetException(exception);
            }
        }

        Task[] stages = Enumerable.Range(0, plan.StageTypes.Length).Select(RunStageAsync).ToArray();
        await Task.WhenAll(stages).ConfigureAwait(false);
        try { await Task.WhenAll(signals.Select(signal => signal.Task)).ConfigureAwait(false); }
        catch { /* Callback failures are reported below; this observes all event-task failures. */ }
        if (!failures.IsEmpty) throw new AggregateException("One or more update methods failed.", failures);
    }

    public void Dispose()
    {
        while (true)
        {
            int state = Volatile.Read(ref _state);
            if (state == 3) return;
            if (state == 1) throw new InvalidOperationException("The update runtime cannot be disposed during a tick.");
            if (Interlocked.CompareExchange(ref _state, 3, state) == state) break;
        }

        Managers.Dispose();
    }

    private sealed record FramePlan(StagePlan Plan, Action<UpdateContext>[][] Callbacks);
}
