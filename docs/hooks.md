# Hooks

A hook lets code say that something happened and other code react to it, without either knowing the other. A hook is a type, a value of it is what happened, and `Hooks` holds who listens to what. These are not the [spawn hooks](entities.md#spawn-hooks), which are static members of component and archetype types that a commit runs.

## Kinds of hook

| A hook implements | Publishing | A listener is |
|---|---|---|
| `IHookWithData` | `Publish(hook)` runs the listeners | `Action<THook>` |
| `IHookWithoutData` | `Publish<THook>()` runs the listeners | `Action` |
| `IOneShotEventHook`, which is an `IHookWithoutData` | `Publish<THook>()` only marks it; `TriggerOneShot<THook>()` runs the listeners | `Action` |

`IHook` is their common base. A hook implements one of the three, never `IHook` itself. Declare one as a `readonly record struct`, so that publishing it allocates nothing.

The hook is the type that the compiler sees where it is published or subscribed to. A value held as `IHookWithData` and published that way reaches the listeners of `IHookWithData`, not those of its own type.

## One for the whole program

`Ecs.Initialize` makes the program's `Hooks`, and `Ecs.Hooks` is it until `Ecs.Dispose`. Everything that publishes or subscribes gets that one, handed down from where the program is put together. A second one would separate listeners from publishers without any error, so only tests make their own, with `new Hooks()`.

A manager requires it as it requires a manager, and subscribes in its constructor:

```csharp
public readonly record struct ShipArrived(Entity<MainWorld, Ship> Ship) : IHookWithData;
public readonly record struct FleetChanged : IOneShotEventHook;

[IsManager, RequiresManager(typeof(Hooks))]
public sealed class LogbookManager
{
    public LogbookManager(ManagerBag managers)
    {
        Hooks hooks = managers.Get<Hooks>();
        hooks.Subscribe<ShipArrived>(hook => Note(hook.Ship));
        hooks.Subscribe<FleetChanged>(Recount);
    }
}
```

`Hooks` is no manager, though: a `ManagerBag` neither constructs nor disposes one. It hands out the program's, or the one passed to `ManagerBag.Create`, which is how a test keeps its listeners apart from those of the tests that run beside it.

## When listeners run

`Publish` calls every listener of the hook on the publisher's thread, before it returns. Nothing is queued or handed to another thread, because that costs more than most listeners do. Publishing allocates nothing.

- A hook that several threads publish runs its listeners on several threads at once, so they guard their own state.
- A listener is part of whatever publishes. Published from a query, it is part of that job; from a spawn hook or a destructor, it may do only what that code may do.
- The order of listeners is not promised.
- A listener may publish, and those listeners run at once. Nothing detects a circle.
- An exception from a listener reaches whoever published, and the listeners that have not run yet do not run. It ends the program like any other ([architecture.md](architecture.md#error-handling)).

## One-shot hooks

A one-shot hook is for what many places say often and somebody handles now and then. `Publish` only marks it, from any thread and as often as it likes. `TriggerOneShot` runs the listeners once on the calling thread if the hook is marked, and does nothing otherwise. Whoever owns the moment calls it: an update method in a stage, or a program's main loop for listeners that have to run on its thread.

No publish is lost. The listeners that a trigger runs see what publishers changed before the publishes it takes, and a publish that arrives while listeners run is kept for the next trigger. A mark made before anyone listens stays until a trigger.

A marked hook is only read by the next publisher, not written again, so that a hook that every worker publishes does not move one cache line between their cores.

## Subscribing

`Subscribe` and `Unsubscribe` are safe from any thread, also while hooks are published; a publish under way keeps the listeners it started with. A delegate subscribed twice runs twice, and `Unsubscribe` removes one of the two, as with a C# event. Unsubscribing what is not subscribed does nothing. Nothing unsubscribes by itself, so a listener that lives shorter than the `Hooks`, such as a manager whose bag is disposed, unsubscribes when it goes, and keeps its delegate to do so.

## Code map

- `StarEcs/Updates/Hooks.cs`: `Hooks` and the hook interfaces.
- `StarEcs/Updates/ManagerBag.cs`: handing it to managers.
- `StarEcs/Ecs/Ecs.cs`: the program's instance.

## Testing

- `StarEcs.Tests/Updates/HooksTest.cs`: the three kinds, subscribing and unsubscribing, several threads, exceptions, allocations.
- `StarEcs.Tests/Updates/ManagerBagTest.cs`: which one a bag hands out.
- `StarEcs.Tests/Ecs/EcsTest.Hooks.cs`: how long the program's one lives.
