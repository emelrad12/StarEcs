using JetBrains.Annotations;

namespace StarEcs;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IsStageAttribute : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesBeforeAttribute(params Type[] stages) : Attribute
{
    public IReadOnlyList<Type> Stages { get; } = stages;
}

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesInAttribute(params Type[] stages) : Attribute
{
    public IReadOnlyList<Type> Stages { get; } = stages;
}

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesAfterAttribute(params Type[] stages) : Attribute
{
    public IReadOnlyList<Type> Stages { get; } = stages;
}

[MeansImplicitUse(ImplicitUseKindFlags.InstantiatedWithFixedConstructorSignature)]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IsManagerAttribute : Attribute
{
    /// <summary>
    /// Whether only the host can make the manager, because it holds what exists before StarEcs starts. It then needs no constructor that takes managers, and creating the managers
    /// without it throws.
    /// </summary>
    public bool FromHost { get; init; }
}

[MeansImplicitUse]
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class UpdatesInAttribute(Type stage) : Attribute
{
    public Type Stage { get; } = stage;
}
