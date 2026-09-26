using JetBrains.Annotations;

namespace StarEcs;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IsStageAttribute : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesBeforeAttribute<TStage> : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesInAttribute<TStage> : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesAfterAttribute<TStage> : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.InstantiatedWithFixedConstructorSignature)]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IsManagerAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class RequiresManagerAttribute<TManager> : Attribute;

[MeansImplicitUse]
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class UpdatesInAttribute<TStage> : Attribute;
