# StarEcs

StarEcs is a C# library for programs that have to keep a huge number of things moving at once, such as a game with a million ships, bullets and asteroids. You write what should happen to **one** of them, and StarEcs does it to **all** of them, using every core of the processor.

## What is an ECS?

ECS stands for *entity component system*, a way to organise the things in a simulation:

- An **entity** is one thing, such as a ship.
- A **component** is one fact about it, such as its position or its speed.
- A **system** is a rule that runs over everything that has certain components, such as "whatever has a position and a speed moves".

In ordinary code each ship would be an object somewhere in memory, and the processor would spend much of its time fetching them one by one. An ECS keeps all positions side by side and all speeds side by side. The processor can then race through them, and several cores can share the work.

## What does it look like?

First say what a ship is, and write the rule for one ship:

```csharp
using StarEcs;

[Component] public struct Position { public float X, Y; }
[Component] public struct Velocity { public float X, Y; }

[WithComponent(typeof(Position), typeof(Velocity))]
public struct Ship : IArchetype;      // a kind of entity, and what it has

public struct Space : IWorld;         // a world for them to live in

public static partial class Flight
{
    [Query]                           // runs for everything with a position and a velocity
    private static void Move(ref Position position, in Velocity velocity, float seconds)
    {
        position.X += velocity.X * seconds;
        position.Y += velocity.Y * seconds;
    }
}
```

Then fill a world with ships and move them all:

```csharp
Ecs.Initialize(new EcsSettings { Assemblies = [typeof(Ship).Assembly] });
var world = Ecs.CreateWorld<Space>();

for (int i = 0; i < 1_000_000; i++)
{
    var ship = Ecs.Spawn<Space, Ship>();
    ship.Get<Velocity>().X = 10;
    ship.Commit();
}

Flight.MoveQuery<Space>(seconds: 0.1f).Complete();   // moves a million ships, on every core

world.Dispose();
Ecs.Dispose();
```

You never write `MoveQuery`. StarEcs generates it from `Move` while your program is being built.

## What is special about it?

- **It is made for speed.** It is at its best with very many things that mostly stay around, rather than things that keep changing what they are.
- **Mistakes show up early.** If a rule asks a ship for something that ships do not have, your program does not build, and the error says why.
- **Mods can join in.** A mod can add its own components to your ships, and your existing rules keep working.
- **It brings what a simulation needs.** It can run the steps of a game tick in the right order, and an optional [physics library](docs/physics.md) moves things and lets them collide.
- **Its parallel engine works alone.** If you only want to spread work over all cores, use the [scheduler](StarEcs.Scheduling/README.md) without the rest.

The price is that StarEcs trusts you in places. Above all, it does not notice when two rules that run at the same time change the same data. The [guide](docs/guide.md#things-to-know) lists what to look out for.

## How fast is it?

A game that shows 60 pictures a second has about 17 milliseconds for each. This is how long StarEcs takes on a processor with 16 cores, each of which can work on two things at once:

| What it does | On one core | On all cores | Faster by |
| --- | --- | --- | --- |
| Change a number on each of a million entities | 0.43 ms | 0.07 ms | 6 times |
| Move 100,000 simple ships and check whether any collide | 52 ms | 9.3 ms | 6 times |
| Find all ships around 100,000 places, among 10,000 ships | 301 ms | 13 ms | 24 times |
| Follow a million lines of sight and find the first ship on each, among 10,000 ships | 1,194 ms | 48 ms | 25 times |

.NET has parallel loops of its own. This is the same work done with them and with StarEcs, on a million items and all cores:

| | .NET `Parallel.For` | .NET `Parallel.ForEach`, in blocks | StarEcs |
| --- | --- | --- | --- |
| Tiny work: add one to a number | 0.28 ms | 0.10 ms | 0.05 ms |
| Heavier work: scramble a number 24 times | 4.1 ms | 4.6 ms | 3.8 ms |

So StarEcs helps most when there are very many things with a little to do each. The heavier the work on each one, the less it matters who hands it out.

The processor was an AMD Ryzen 9 9955HX3D held at 2.5 GHz, which is slower than it normally runs but gives steadier results. [Benchmarks](docs/benchmarks.md#the-numbers-in-the-readme) says which measurements these are and how to repeat them.

## What do I need?

- .NET 11
- A 64-bit Intel or AMD processor with AVX2, which most from about the last ten years have. StarEcs does not start without it.

You use StarEcs from its source code: get a copy of this repository and add its projects to yours, as the [guide](docs/guide.md#setup) shows.

## Want to know more?

- [Guide](docs/guide.md): how to use every part, with examples. Start here to write something
- [Physics](docs/physics.md): moving and colliding things
- [Scheduler](StarEcs.Scheduling/README.md): spreading work over all cores without the ECS
- [Architecture](docs/architecture.md): how StarEcs is built inside, and the place to start if you want to work on it
- [All documents](docs/)
