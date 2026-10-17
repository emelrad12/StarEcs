using System.Reflection;
using System.Runtime.ExceptionServices;

namespace StarEcs;

public sealed class ManagerBag : IDisposable
{
    private readonly Dictionary<Type, object> _instances = new();
    private readonly Dictionary<Type, HashSet<Type>> _dependencies = new();
    private readonly List<object> _constructionOrder = [];
    private Type? _constructing;
    private bool _disposed;

    private ManagerBag() { }

    public static ManagerBag Create(IEnumerable<Type> managerTypes)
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

        var bag = new ManagerBag();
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
                    if (!constructors.ContainsKey(dependency)) throw new InvalidOperationException($"Manager {type} requires missing manager {dependency}.");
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
            if (visited.Contains(type)) return;
            if (!visiting.Add(type)) throw new InvalidOperationException($"Manager dependency cycle includes {type}.");
            foreach (Type dependency in bag._dependencies[type]) Visit(dependency);
            visiting.Remove(type);
            visited.Add(type);
            ordered.Add(type);
        }

        foreach (Type type in types) Visit(type);

        try
        {
            foreach (Type type in ordered)
            {
                bag._constructing = type;
                object instance;
                try { instance = constructors[type].Invoke([bag]); }
                catch (TargetInvocationException exception) when (exception.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                    throw;
                }
                finally { bag._constructing = null; }

                bag._instances.Add(type, instance);
                bag._constructionOrder.Add(instance);
            }

            return bag;
        }
        catch (Exception failure)
        {
            try { bag.Dispose(); }
            catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
            throw;
        }
    }

    public T Get<T>() where T : class => (T)Get(typeof(T));

    internal object Get(Type type)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ManagerBag));
        ArgumentNullException.ThrowIfNull(type);
        if (_constructing is not null && !_dependencies[_constructing].Contains(type))
        {
            throw new InvalidOperationException($"Manager {_constructing} did not declare dependency {type}.");
        }

        if (!_instances.TryGetValue(type, out object? instance)) throw new InvalidOperationException($"Manager {type} is not constructed.");
        return instance;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception>? failures = null;
        for (int index = _constructionOrder.Count - 1; index >= 0; index--)
        {
            if (_constructionOrder[index] is not IDisposable disposable) continue;
            try { disposable.Dispose(); }
            catch (Exception exception) { (failures ??= []).Add(exception); }
        }

        if (failures is not null) throw new AggregateException("One or more managers failed to dispose.", failures);
    }
}
