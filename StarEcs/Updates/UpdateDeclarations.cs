using JetBrains.Annotations;

namespace StarEcs;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IsStageAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesBeforeAttribute<TStage> : Attribute;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class IsStageThatUpdatesInAttribute<TStage> : Attribute;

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
