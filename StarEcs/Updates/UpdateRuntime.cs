using System.Reflection;

namespace StarEcs;

public sealed class UpdateRuntime : IDisposable
{
    private const BindingFlags DeclaredMethods = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly Dictionary<UpdatesRules, UpdateTick> _profiles;
    private volatile State _state;

    private UpdateRuntime(ManagerBag managers, Dictionary<UpdatesRules, UpdateTick> profiles)
    {
        Managers = managers;
        _profiles = profiles;
    }

    public ManagerBag Managers { get; }

    /// <summary>Discovers stages and managers in the assemblies listed in <see cref="EcsSettings.Assemblies"/>, so StarEcs must be initialized.</summary>
    public static UpdateRuntime Create(params UpdatesRules[] profiles) => Create([], profiles);

    /// <summary>
    /// Discovers stages and managers in the assemblies listed in <see cref="EcsSettings.Assemblies"/>, so StarEcs must be initialized. The managers in
    /// <paramref name="fromHost"/>, which the host made itself, are there before any other is built, and are not disposed with the runtime.
    /// </summary>
    public static UpdateRuntime Create(IReadOnlyList<Manager> fromHost, params UpdatesRules[] profiles)
    {
        var declarations = Discover(ProgramState.Assemblies);
        return CreateFromTypes(declarations.Stages, declarations.Managers, fromHost, profiles);
    }

    internal static UpdateRuntime CreateFromTypes(IEnumerable<Type> stageTypes, IEnumerable<Type> managerTypes, IReadOnlyList<Manager> fromHost, params UpdatesRules[] profiles)
    {
        ArgumentNullException.ThrowIfNull(stageTypes);
        ArgumentNullException.ThrowIfNull(managerTypes);
        ArgumentNullException.ThrowIfNull(fromHost);
        ArgumentNullException.ThrowIfNull(profiles);
        Type[] stages = stageTypes.ToArray();
        Type[] managers = managerTypes.ToArray();
        Dictionary<UpdatesRules, StagePlan> plans = CompileProfiles(StageCatalog.Create(stages), profiles);
        List<UpdateMethodDeclaration> methods = ReadUpdateMethods([.. managers.Union(fromHost.Select(static manager => manager.GetType()))], stages.ToHashSet());

        // A failure from here on propagates without disposing what was built: a failure at startup is a bug the host stops on.
        ManagerBag bag = ManagerBag.Create(managers, fromHost);
        ILookup<Type, Action<UpdateContext>> callbacks = methods.ToLookup(method => method.Stage,
            method => method.Method.CreateDelegate<Action<UpdateContext>>(bag.Get(method.Manager)));
        return new UpdateRuntime(bag, plans.ToDictionary(profile => profile.Key,
            profile => new UpdateTick(profile.Value, Array.ConvertAll(profile.Value.StageTypes, stage => callbacks[stage].ToArray()), profile.Key.ProfilerName)));
    }

    private static Dictionary<UpdatesRules, StagePlan> CompileProfiles(StageCatalog catalog, UpdatesRules[] profiles)
    {
        var plans = new Dictionary<UpdatesRules, StagePlan>();
        foreach (UpdatesRules rules in profiles)
        {
            if (rules is null) throw new InvalidOperationException("A registered update profile is null.");
            if (!plans.TryAdd(rules, catalog.Compile(rules))) throw new InvalidOperationException("An update profile is registered more than once.");
        }

        return plans;
    }

    /// <summary>The managers' <see cref="UpdatesInAttribute"/> methods, in manager and then declaration order. An invalid one throws.</summary>
    private static List<UpdateMethodDeclaration> ReadUpdateMethods(Type[] managers, HashSet<Type> stages)
    {
        var methods = new List<UpdateMethodDeclaration>();
        foreach (Type manager in managers)
        {
            if (manager is null) throw new InvalidOperationException("A registered manager type is null.");
            ThrowIfInheritsUpdateMethod(manager);
            foreach (MethodInfo method in manager.GetMethods(DeclaredMethods))
            {
                if (method.GetCustomAttribute<UpdatesInAttribute>(false) is not { } updatesIn) continue;
                if (!IsUpdateMethod(method)) throw new InvalidOperationException($"Update method {manager}.{method.Name} must be an instance void method taking one UpdateContext.");
                Type? stage = updatesIn.Stage;
                if (stage is null) throw new InvalidOperationException($"Update method {manager}.{method.Name} targets a null stage.");
                if (!stages.Contains(stage)) throw new InvalidOperationException($"Update method {manager}.{method.Name} targets missing stage {stage}.");
                methods.Add(new(manager, method, stage));
            }
        }

        return methods;
    }

    private static void ThrowIfInheritsUpdateMethod(Type manager)
    {
        for (Type? baseType = manager.BaseType; baseType is not null && baseType != typeof(object); baseType = baseType.BaseType)
        {
            if (baseType.GetMethods(DeclaredMethods).FirstOrDefault(static method => method.IsDefined(typeof(UpdatesInAttribute), false)) is { } inherited)
                throw new InvalidOperationException($"Manager {manager} inherits annotated update method {baseType}.{inherited.Name}.");
        }
    }

    private static bool IsUpdateMethod(MethodInfo method) =>
        !method.IsStatic && !method.ContainsGenericParameters && method.ReturnType == typeof(void) &&
        !method.IsDefined(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute), false) &&
        method.GetParameters() is [{ ParameterType: var parameterType }] && parameterType == typeof(UpdateContext);

    /// <summary>
    /// Stages carry <see cref="IsStageAttribute"/> or a relation attribute. Managers derive from <see cref="Manager"/>. A class that only has an <see cref="UpdatesInAttribute"/> method
    /// is listed too, so that making the managers refuses it.
    /// </summary>
    internal static (Type[] Stages, Type[] Managers) Discover(IReadOnlyList<Assembly> assemblies) =>
        ([.. TypeHelper.GetAllTypesWithAnyAttributeIn(assemblies, typeof(IsStageAttribute), typeof(IsStageThatUpdatesBeforeAttribute), typeof(IsStageThatUpdatesInAttribute),
                typeof(IsStageThatUpdatesAfterAttribute))],
            [.. TypeHelper.GetAllTypes(assemblies).Where(static type => !type.IsAbstract && type.IsSubclassOf(typeof(Manager)) ||
                type.GetMethods(DeclaredMethods).Any(static method => method.IsDefined(typeof(UpdatesInAttribute), false)))]);

    /// <summary>
    /// Runs one tick of a registered profile and returns once it has finished. The calling thread runs update methods itself; methods ready at the same
    /// time as one it runs go to the scheduler's workers, and the calling thread runs queued work while it waits. If any method throws, methods already
    /// running finish, the rest are skipped, and this throws an <see cref="AggregateException"/> holding every failure. The runtime does not record the
    /// failure: a host stops on it, and running another tick after one is unsupported.
    /// </summary>
    public void RunTick(UpdatesRules rules, UpdateContext context)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);
        if (!_profiles.TryGetValue(rules, out UpdateTick? tick)) throw new InvalidOperationException("This update profile was not registered at startup.");
        State state = Interlocked.CompareExchange(ref _state, State.Running, State.Idle);
        ObjectDisposedException.ThrowIf(state == State.Disposed, this);
        if (state == State.Running) throw new InvalidOperationException("An update tick is already running.");

        AggregateException? failure = tick.Run(context);
        _state = State.Idle;
        if (failure is not null) throw failure;
    }

    /// <summary>Disposes the managers. It throws during a tick, and when the runtime is already disposed.</summary>
    public void Dispose()
    {
        State state = Interlocked.CompareExchange(ref _state, State.Disposed, State.Idle);
        ObjectDisposedException.ThrowIf(state == State.Disposed, this);
        if (state == State.Running) throw new InvalidOperationException("The update runtime cannot be disposed during a tick.");

        foreach (UpdateTick tick in _profiles.Values) tick.Dispose();
        Managers.Dispose();
    }

    private readonly record struct UpdateMethodDeclaration(Type Manager, MethodInfo Method, Type Stage);

    private enum State
    {
        Idle,
        Running,
        Disposed,
    }
}
