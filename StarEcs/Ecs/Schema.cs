using System.ComponentModel;

namespace StarEcs;

[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
public sealed class ArchetypeAttribute : Attribute;

[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ComponentOfAttribute<TArchetype> : Attribute;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class QueryAttribute<TArchetype> : Attribute;

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IArchetypeSchema<TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    static abstract int LocalId { get; }

    static abstract int ComponentCount { get; }

    static abstract SchemaModule Module { get; }

    static abstract void EnsureCapacity<TWorld>(int requiredCapacity);

    static abstract void ResetSlot<TWorld>(int slot);

    static abstract void Clear<TWorld>();
}

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IArchetypeComponent<TComponent>
{
}

[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class SchemaModule
{
    public abstract int ArchetypeCount { get; }
}
