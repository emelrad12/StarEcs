using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace StarEcs;

/// <summary>The managers of a program, one of each type.</summary>
public sealed class ManagerBag : IDisposable
{
    // Hooks are in it only when the host handed them over.
    private readonly Dictionary<Type, Manager> _instances = new();
    private readonly List<Manager> _constructionOrder = [];
    private bool _disposed;

    private ManagerBag() { }

    /// <summary>
    /// Builds a manager of each type, after the managers that its constructor takes. That is the one constructor whose parameters are all managers.
    /// </summary>
    /// <param name="managerTypes">The managers to build. Those in <paramref name="fromHost"/> are left out.</param>
    /// <param name="fromHost">
    /// Managers that the host made itself. They are there before any other is built, and the bag does not dispose them. A test hands over <see cref="Hooks"/> of its own here, in
    /// place of the program's <see cref="Ecs.Hooks"/>, to keep its listeners to itself.
    /// </param>
    public static ManagerBag Create(IEnumerable<Type> managerTypes, params IReadOnlyList<Manager> fromHost)
    {
        ArgumentNullException.ThrowIfNull(managerTypes);
        ArgumentNullException.ThrowIfNull(fromHost);
        var bag = new ManagerBag();
        foreach (Manager manager in fromHost)
        {
            ArgumentNullException.ThrowIfNull(manager, nameof(fromHost));
            if (!bag._instances.TryAdd(manager.GetType(), manager)) throw new InvalidOperationException($"The host hands over {manager.GetType()} more than once.");
        }

        var constructors = new Dictionary<Type, ConstructorInfo>();
        foreach (Type type in managerTypes)
        {
            if (!IsManager(type)) throw new InvalidOperationException($"{type} is not a concrete class that derives from {nameof(Manager)}.");
            if (bag._instances.ContainsKey(type)) continue;
            if (!constructors.TryAdd(type, FindConstructor(type))) throw new InvalidOperationException($"Manager {type} is registered more than once.");
        }

        // A constructor that throws propagates at once. The managers already built are not disposed: a failure at startup is a bug the host stops on.
        foreach (Type type in Order(constructors, bag._instances))
        {
            object[] arguments = Array.ConvertAll(constructors[type].GetParameters(), parameter => bag.Get(parameter.ParameterType));
            var instance = (Manager)constructors[type].Invoke(BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
            bag._instances.Add(type, instance);
            bag._constructionOrder.Add(instance);
        }

        return bag;
    }

    /// <summary>Those that the bag built and those that the host handed over.</summary>
    public IReadOnlyCollection<Manager> Managers => _instances.Values;

    public T Get<T>() where T : Manager => (T)Get(typeof(T));

    /// <summary>The manager of a type. For <see cref="Hooks"/> it is the program's <see cref="Ecs.Hooks"/>, unless the host handed over others.</summary>
    public Manager Get(Type type)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(type);
        if (_instances.TryGetValue(type, out Manager? instance)) return instance;
        return type == typeof(Hooks) ? Ecs.Hooks : throw new InvalidOperationException($"Manager {type} is not constructed.");
    }

    /// <summary>
    /// Disposes the managers that the bag built, in reverse construction order. A <c>Dispose</c> that throws propagates at once, and the managers after it are not disposed: a
    /// failure at shutdown is a bug the host stops on. Disposing the bag twice throws.
    /// </summary>
    public void Dispose()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _disposed = true;
        for (int index = _constructionOrder.Count - 1; index >= 0; index--)
            if (_constructionOrder[index] is IDisposable disposable) disposable.Dispose();
    }

    private static bool IsManager([NotNullWhen(true)] Type? type) =>
        type is { IsAbstract: false, ContainsGenericParameters: false } && type.IsSubclassOf(typeof(Manager));

    private static ConstructorInfo FindConstructor(Type manager)
    {
        if (manager.IsSubclassOf(typeof(HostManager))) throw new InvalidOperationException($"Manager {manager} comes from the host, which did not hand it over.");
        ConstructorInfo[] usable =
        [
            .. manager.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(static constructor => constructor.GetParameters().All(static parameter => IsManager(parameter.ParameterType))),
        ];
        return usable is [var constructor] ? constructor : throw new InvalidOperationException($"Manager {manager} needs one constructor that takes only managers, but has {usable.Length}.");
    }

    /// <summary>The managers to build, each after those it takes. A missing one and a cycle throw before any is built.</summary>
    private static List<Type> Order(Dictionary<Type, ConstructorInfo> constructors, Dictionary<Type, Manager> ready)
    {
        var visiting = new HashSet<Type>();
        var visited = new HashSet<Type>();
        var ordered = new List<Type>(constructors.Count);
        foreach (Type type in constructors.Keys) Visit(type);
        return ordered;

        void Visit(Type type)
        {
            if (visited.Contains(type)) return;
            if (!visiting.Add(type)) throw new InvalidOperationException($"Manager dependency cycle includes {type}.");
            foreach (Type dependency in constructors[type].GetParameters().Select(static parameter => parameter.ParameterType))
            {
                // StarEcs makes the program's hooks itself, when it starts.
                if (dependency == typeof(Hooks) || ready.ContainsKey(dependency)) continue;
                if (!constructors.ContainsKey(dependency)) throw new InvalidOperationException($"Manager {type} requires missing manager {dependency}.");
                Visit(dependency);
            }

            visiting.Remove(type);
            visited.Add(type);
            ordered.Add(type);
        }
    }
}
