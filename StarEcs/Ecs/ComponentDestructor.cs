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
    void OnDestroy<TWorld>(AnyEntity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;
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

    public void Destroy(AnyEntity<TWorld> entity)
    {
        if (!_valid)
        {
            throw new InvalidOperationException("A default DestroyContext cannot queue destroys. Use the context a destructor receives.");
        }

        Destruction<TWorld>.Queue(entity);
    }

    public void Destroy<TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetype => Destroy((AnyEntity<TWorld>)entity);
}
