using System.Reflection;

namespace StarEcs;

/// <summary>
/// Reflection helpers adapted from Industry-And-Magic's TypeHelper. Every scan covers exactly the assemblies listed in <see cref="EcsSettings.Assemblies"/>, so
/// calling one while StarEcs is not initialized throws. Each public member delegates to an internal one that takes the assemblies explicitly.
/// </summary>
public static class TypeHelper
{
    /// <summary>Every type carrying <typeparamref name="TAttribute"/>, including attributes derived from it and those a type inherits when the attribute allows it.</summary>
    public static List<Type> GetAllTypesWithAttribute<TAttribute>() where TAttribute : Attribute => GetAllTypesWithAttributeIn<TAttribute>(ProgramState.Assemblies);

    /// <summary>Every non-abstract class or struct assignable to <typeparamref name="T"/>.</summary>
    public static List<Type> GetAllTypesImplementing<T>() where T : class => GetAllTypesImplementingIn<T>(ProgramState.Assemblies);

    /// <summary>
    /// The first generic argument of the nearest generic type in <paramref name="type"/>'s base chain, the type itself included. Without one, the first
    /// argument of its only generic interface; none or several throw.
    /// </summary>
    public static Type GetFirstGenericArgument(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            if (current.IsGenericType) return current.GetGenericArguments()[0];
        }

        Type[] interfaces = type.GetInterfaces().Where(candidate => candidate.IsGenericType).ToArray();
        return interfaces.Length switch
        {
            1 => interfaces[0].GetGenericArguments()[0],
            0 => throw new InvalidOperationException($"Type '{type.FullName}' does not have a generic argument."),
            _ => throw new InvalidOperationException($"Type '{type.FullName}' has no generic base type and several generic interfaces, so its first generic argument is ambiguous."),
        };
    }

    /// <summary>Instantiates every class implementing <typeparamref name="T"/> and gives each the id of its position in the returned list.</summary>
    public static List<T> InstantiateAllTypesAndGiveIds<T>(params object?[]? args) where T : class, IHasId => InstantiateAllTypesAndGiveIdsIn<T>(ProgramState.Assemblies, args);

    /// <summary>Instantiates every class implementing <typeparamref name="T"/>, passing <paramref name="args"/> to each constructor.</summary>
    public static List<T> InstantiateAllTypes<T>(params object?[]? args) where T : class => InstantiateAllTypes<T>(GetAllTypesImplementing<T>(), args);

    /// <summary>Instantiates each of <paramref name="types"/> as <typeparamref name="T"/>. Only classes are instantiated; a struct throws.</summary>
    public static List<T> InstantiateAllTypes<T>(List<Type> types, params object?[]? args) where T : class
    {
        ArgumentNullException.ThrowIfNull(types);
        var instances = new List<T>(types.Count);
        foreach (Type type in types)
        {
            if (!type.IsClass) throw new InvalidOperationException($"Type {type.Name} is not a class, so it is not instantiated as {typeof(T).Name}.");
            if (Activator.CreateInstance(type, args) is not T instance) throw new InvalidOperationException($"Type {type.Name} does not implement {typeof(T).Name}");
            instances.Add(instance);
        }

        return instances;
    }

    internal static List<Type> GetAllTypesWithAttributeIn<TAttribute>(IReadOnlyList<Assembly> assemblies) where TAttribute : Attribute =>
        GetAllTypesWithAnyAttributeIn(assemblies, [typeof(TAttribute)]);

    internal static List<Type> GetAllTypesWithAnyAttributeIn(IReadOnlyList<Assembly> assemblies, params Type[] attributes) =>
        GetTypesIn(assemblies).Where(type => attributes.Any(attribute => type.IsDefined(attribute, true))).ToList();

    internal static List<Type> GetAllTypesImplementingIn<T>(IReadOnlyList<Assembly> assemblies) where T : class =>
        GetTypesIn(assemblies).Where(type => typeof(T).IsAssignableFrom(type) && type is { IsAbstract: false, ContainsGenericParameters: false } && (type.IsClass || type.IsValueType)).ToList();

    /// <summary>Every type assignable to <typeparamref name="T"/> except <typeparamref name="T"/> itself, abstract types and interfaces included, so a schema can reject them.</summary>
    internal static List<Type> GetAllTypesAssignableToIn<T>(IReadOnlyList<Assembly> assemblies) where T : class =>
        GetTypesIn(assemblies).Where(type => type != typeof(T) && typeof(T).IsAssignableFrom(type)).ToList();

    internal static List<T> InstantiateAllTypesAndGiveIdsIn<T>(IReadOnlyList<Assembly> assemblies, object?[]? args) where T : class, IHasId
    {
        List<T> instances = InstantiateAllTypes<T>(GetAllTypesImplementingIn<T>(assemblies), args);
        for (var index = 0; index < instances.Count; index++) instances[index].Id = index;
        return instances;
    }

    internal static IEnumerable<Type> GetTypesIn(IReadOnlyList<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        foreach (Assembly assembly in assemblies)
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException exception) { throw new InvalidOperationException($"Cannot inspect assembly {assembly.FullName}.", exception); }
            foreach (Type type in types) yield return type;
        }
    }
}
