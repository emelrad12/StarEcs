namespace StarEcs;

/// <summary>
/// A component with a destructor. When an entity is destroyed, whether directly, by a replay or by its world's disposal, StarEcs calls
/// <see cref="OnDestroy"/> on each of the entity's components that implements this interface. The entity is still alive while they run. The order of one
/// entity's destructors is unspecified.
/// </summary>
public interface IComponentDestructor
{
    /// <summary>
    /// Runs before <paramref name="entity"/> is destroyed. It may read and write the components of live entities, queue destroys through
    /// <paramref name="context"/>, and record into mutation buffers. A direct spawn, destroy or replay in the same world throws.
    /// </summary>
    void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;
}

/// <summary>
/// A columnar component with a destructor, which runs as <see cref="IComponentDestructor"/> does. A columnar component has no stored struct to call a method
/// on, so it implements this with its own generated view: <c>public partial struct Body : IColumnarDestructor&lt;Body.Ref&gt;</c>.
/// </summary>
/// <typeparam name="TRef">The component's own generated <c>Ref</c> view. A type that is not a view does not compile, and any other view is a schema error.</typeparam>
public interface IColumnarDestructor<TRef> where TRef : IColumnarView<TRef>, allows ref struct
{
    /// <summary>Runs before <paramref name="entity"/> is destroyed, with <paramref name="component"/> viewing its columns; as <see cref="IComponentDestructor.OnDestroy"/>.</summary>
    static abstract void OnDestroy<TWorld>(TRef component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;
}

/// <summary>
/// Queues destroys from inside a destructor. Queued entities are destroyed before the destroy, replay or disposal that ran the destructor returns.
/// Queuing a dead entity, an entity already queued, or the entity being destroyed does nothing. Only the context a destructor receives works; a default
/// one throws.
/// </summary>
public readonly ref struct DestroyContext<TWorld> where TWorld : struct, IWorld
{
    private readonly bool _valid;

    internal DestroyContext(bool valid) => _valid = valid;

    /// <summary>
    /// Queues a destroy of a handle bound to this world; the compiler rejects another world's handle. A plain <see cref="Entity"/> is narrowed with
    /// <see cref="Entity.As{TWorld}"/> first, which yields none for none.
    /// </summary>
    public void Destroy<TEntity>([MaybeDead] in TEntity entity) where TEntity : struct, IEntity<TWorld>
    {
        if (!_valid)
        {
            throw new InvalidOperationException("A default DestroyContext cannot queue destroys. Use the context a destructor receives.");
        }

        Destruction<TWorld>.Queue(new Entity<TWorld>(entity.ArchetypeId, entity.Slot, entity.Generation));
    }
}
