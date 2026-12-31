using System.Reflection;

namespace StarEcs;

public sealed class ManagerBag : IDisposable
{
    private readonly Dictionary<Type, object> _instances = new();
    private readonly Dictionary<Type, HashSet<Type>> _dependencies = new();
    private readonly List<object> _constructionOrder = [];
    private readonly Hooks? _hooks;
    private Type? _constructing;
    private bool _disposed;

    private ManagerBag(Hooks? hooks) => _hooks = hooks;

    /// <summary>
    /// Builds the managers, each after those it requires. A manager may require <see cref="Hooks"/>, which is no manager: it gets the program's, <see cref="Ecs.Hooks"/>.
    /// </summary>
    public static ManagerBag Create(IEnumerable<Type> managerTypes) => Build(managerTypes, null);

    /// <summary>Builds the managers with <paramref name="hooks"/> in place of the program's, so that a test keeps its listeners to itself.</summary>
    public static ManagerBag Create(IEnumerable<Type> managerTypes, Hooks hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        return Build(managerTypes, hooks);
    }

    private static ManagerBag Build(IEnumerable<Type> managerTypes, Hooks? hooks)
    {
        ArgumentNullException.ThrowIfNull(managerTypes);
        var types = managerTypes.ToArray();
        var constructors = new Dictionary<Type, ConstructorInfo>();
        foreach (Type type in types)
        {
            if (type is null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters || !type.IsDefined(typeof(IsManagerAttribute), false))
            {
                throw new InvalidOperationException($"{type} is not a concrete marked manager class.");
            }

            ConstructorInfo? constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .SingleOrDefault(candidate => candidate.GetParameters() is [{ ParameterType: var parameterType }] && parameterType == typeof(ManagerBag));
            if (constructor is null) throw new InvalidOperationException($"Manager {type} needs a constructor accepting ManagerBag.");
            if (!constructors.TryAdd(type, constructor)) throw new InvalidOperationException($"Manager {type} is registered more than once.");
        }

        var bag = new ManagerBag(hooks);
        foreach (Type type in types)
        {
            var dependencies = new HashSet<Type>();
            foreach (RequiresManagerAttribute attribute in type.GetCustomAttributes<RequiresManagerAttribute>(false))
            {
                IReadOnlyList<Type>? declared = attribute.Managers;
                if (declared is null || declared.Any(dependency => dependency is null)) throw new InvalidOperationException($"Manager {type} requires a null manager.");
                if (declared.Count == 0) throw new InvalidOperationException($"Manager {type} has a RequiresManager that names no managers.");
                foreach (Type dependency in declared)
                {
                    if (dependency != typeof(Hooks) && !constructors.ContainsKey(dependency)) throw new InvalidOperationException($"Manager {type} requires missing manager {dependency}.");
                    if (!dependencies.Add(dependency)) throw new InvalidOperationException($"Manager {type} repeats dependency {dependency}.");
                }
            }

            bag._dependencies.Add(type, dependencies);
        }

        var visiting = new HashSet<Type>();
        var visited = new HashSet<Type>();
        var ordered = new List<Type>(types.Length);
        void Visit(Type type)
        {
            // Hooks are there before any manager is, and have no dependencies.
            if (type == typeof(Hooks) || visited.Contains(type)) return;
            if (!visiting.Add(type)) throw new InvalidOperationException($"Manager dependency cycle includes {type}.");
            foreach (Type dependency in bag._dependencies[type]) Visit(dependency);
            visiting.Remove(type);
            visited.Add(type);
            ordered.Add(type);
        }

        foreach (Type type in types) Visit(type);

        // A constructor that throws propagates at once. The managers already built are not disposed: a failure at startup is a bug the host stops on.
        foreach (Type type in ordered)
        {
            bag._constructing = type;
            object instance = constructors[type].Invoke(BindingFlags.DoNotWrapExceptions, binder: null, [bag], culture: null);
            bag._constructing = null;
            bag._instances.Add(type, instance);
            bag._constructionOrder.Add(instance);
        }

        return bag;
    }

    public T Get<T>() where T : class => (T)Get(typeof(T));

    internal object Get(Type type)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(type);
        if (_constructing is not null && !_dependencies[_constructing].Contains(type))
        {
            throw new InvalidOperationException($"Manager {_constructing} did not declare dependency {type}.");
        }

        if (type == typeof(Hooks)) return _hooks ?? Ecs.Hooks;
        if (!_instances.TryGetValue(type, out object? instance)) throw new InvalidOperationException($"Manager {type} is not constructed.");
        return instance;
    }

    /// <summary>
    /// Disposes the managers in reverse construction order. A <c>Dispose</c> that throws propagates at once, and the managers after it are not disposed: a
    /// failure at shutdown is a bug the host stops on. Disposing the bag twice throws.
    /// </summary>
    public void Dispose()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _disposed = true;
        for (int index = _constructionOrder.Count - 1; index >= 0; index--)
            if (_constructionOrder[index] is IDisposable disposable) disposable.Dispose();
    }
}
