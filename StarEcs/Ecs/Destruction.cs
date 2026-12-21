namespace StarEcs;

/// <summary>Calls one destructor component's destructor for one archetype in one world. Archetype storage keeps one per destructor component (P6).</summary>
internal abstract class DestructorInvoker<TWorld> where TWorld : struct, IWorld
{
    internal abstract void Invoke(Entity<TWorld> entity, DestroyContext<TWorld> context);
}

internal sealed class DestructorInvoker<TWorld, TArchetype, TComponent> : DestructorInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
    where TComponent : struct, IComponentDestructor
{
    // A constrained call on the stored element, so the component is neither copied nor boxed (P1).
    internal override void Invoke(Entity<TWorld> entity, DestroyContext<TWorld> context) =>
        ComponentArray<TWorld, TArchetype, TComponent>.Items[entity.Slot].OnDestroy(entity, context);
}

/// <summary>Calls a columnar component's destructor with its view of the entity's slot (columnar components spec C8).</summary>
internal sealed class ColumnarDestructorInvoker<TWorld, TArchetype, TComponent, TRef> : DestructorInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
    where TComponent : struct, IColumnarComponent<TComponent, TRef>, IColumnarDestructor<TRef>
    where TRef : allows ref struct
{
    internal override void Invoke(Entity<TWorld> entity, DestroyContext<TWorld> context) =>
        TComponent.OnDestroy(TComponent.CreateRef(new ColumnSlot(ComponentColumns<TWorld, TArchetype, TComponent>.Columns, entity.Slot, 1)), entity, context);
}

/// <summary>
/// One world's destroys with destructors. A destroy runs the entity's destructors while it is still alive, frees it, then destroys the entities they
/// queued, first in, first out, until none are left (C2). While that runs, <see cref="WorldGuard{TWorld}"/> makes direct structural changes and disposal
/// of this world throw (C5, C11); other worlds are unaffected (C9). Structural changes are already synchronized per world by the caller, so the state needs
/// no lock. A destructor that throws faults the world, and nothing is undone: the queue and the guard stay as they were until the world is released.
/// </summary>
internal static class Destruction<TWorld> where TWorld : struct, IWorld
{
    private static readonly Queue<Entity<TWorld>> Pending = new();

    // Every entity queued or destroyed by the running operation, so each is queued once and the entity being destroyed cannot queue itself (C7).
    private static readonly HashSet<Entity<TWorld>> Seen = [];

    /// <summary>Destroys a live entity with its destructors and the destroys they queue. The caller checks liveness and the guard.</summary>
    internal static void Destroy(ArchetypeStorage<TWorld> storage, int slot, uint generation)
    {
        if (storage.Destructors.Length == 0)
        {
            storage.DestroyDirect(slot, generation);
            return;
        }

        WorldGuard<TWorld>.Enter();
        try
        {
            RunDestructors(storage, new Entity<TWorld>(storage.Id, slot, generation));
            storage.DestroyDirect(slot, generation);
            Drain();
        }
        catch (Exception exception)
        {
            WorldState<TWorld>.Fault(exception);
            throw;
        }

        End();
    }

    /// <summary>Ends an operation that ran destructors or hooks: forgets what it queued and destroyed, and lifts the guard.</summary>
    internal static void End()
    {
        Pending.Clear();
        Seen.Clear();
        WorldGuard<TWorld>.Exit();
    }

    /// <summary>
    /// Destroys every live entity that has destructors, each through the normal path with its queue, for world disposal (C3, P4). Entities without
    /// destructors stay alive unless a destructor queues them. A destructor that throws stops the rest, and its exception propagates to the disposal.
    /// </summary>
    internal static void DestroyAllForDisposal(ArchetypeStorage<TWorld>[] archetypes)
    {
        if (archetypes.All(storage => storage.Destructors.Length == 0)) return;

        WorldGuard<TWorld>.Enter();
        foreach (var storage in archetypes.Where(storage => storage.Destructors.Length != 0))
        {
            // Destructors cannot spawn, so the used length cannot grow. A slot that a queued destroy already freed, or a reserved one, reads as free and is
            // skipped.
            for (var slot = 0; slot < storage.UsedLength; slot++)
            {
                var generation = storage.GetGeneration(slot);
                if (generation != 0)
                {
                    RunDestructors(storage, new Entity<TWorld>(storage.Id, slot, generation));
                    storage.DestroyDirect(slot, generation);
                    Drain();
                }
            }
        }

        End();
    }

    /// <summary>Runs a live entity's destructors without freeing it, for a caller that frees it next. Exceptions propagate.</summary>
    internal static void RunDestructors(ArchetypeStorage<TWorld> storage, Entity<TWorld> entity)
    {
        Seen.Add(entity);
        var context = new DestroyContext<TWorld>(valid: true);
        foreach (var destructor in storage.Destructors) destructor.Invoke(entity, context);
    }

    /// <summary>Destroys the queued entities, first in, first out, including those their own destructors queue. One that died meanwhile is skipped.</summary>
    internal static void Drain()
    {
        while (Pending.TryDequeue(out var queued))
        {
            var storage = WorldState<TWorld>.GetStorage(queued.ArchetypeId);
            if (storage.IsAlive(queued.Slot, queued.Generation))
            {
                RunDestructors(storage, queued);
                storage.DestroyDirect(queued.Slot, queued.Generation);
            }
        }
    }

    /// <summary>Queues a destroy for a running destructor. A dead entity, or one already queued or destroyed by this operation, is ignored (C7).</summary>
    internal static void Queue(Entity<TWorld> entity)
    {
        if (entity.Generation != 0 && WorldState<TWorld>.GetStorage(entity.ArchetypeId).IsAlive(entity.Slot, entity.Generation) && Seen.Add(entity))
            Pending.Enqueue(entity);
    }
}
