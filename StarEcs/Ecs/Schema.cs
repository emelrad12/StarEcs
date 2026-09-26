using System.ComponentModel;
using JetBrains.Annotations;

namespace StarEcs;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
public sealed class ArchetypeAttribute : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ComponentOfAttribute<TArchetype> : Attribute;

[MeansImplicitUse(ImplicitUseKindFlags.Access)]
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
    private static int _nextId;

    protected SchemaModule() => Id = Interlocked.Increment(ref _nextId);

    internal int Id { get; }

    public abstract int ArchetypeCount { get; }

    public abstract ArchetypeMutationState GetMutationState<TWorld>(int localId);

    public abstract bool IsAlive<TWorld>(int localId, int slot, uint generation);

    public abstract PreparedArchetypeStorage Prepare<TWorld>(int localId, int requiredCapacity, int requiredFreeSlotCapacity);

    public abstract void Publish<TWorld>(int localId, PreparedArchetypeStorage prepared);

    public abstract GeneratedEntity Spawn<TWorld>(int localId);

    public abstract void Destroy<TWorld>(int localId, int slot, uint generation);
}
