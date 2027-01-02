# Physics

`StarEcs.Physics` is a collision and motion library for space games built on StarEcs. Bodies are ordinary entities: an archetype opts in with one component
group, and the library's queries step every archetype that has it. It is designed for a million bodies or more in a world, most of them particles.

## Body kinds

An archetype includes exactly one of three groups. Including two fails `Ecs.Initialize`.

| Group | What it is | Its components |
|---|---|---|
| `RigidBody` | A ship or a crate: forces and torques move and turn it | position, rotation, linear and angular velocity, mass, inertia, drag, wrench |
| `ImmovableBody` | An asteroid or a station: it collides as an infinite mass and is never written | position, rotation, and the `Collider` group |
| `Particle` | A projectile: a point with a sphere around it, moved along its velocity | position, linear velocity, mass, particle (radius, restitution, friction) |

A body collides when its archetype also includes a collider group:

| Group | For | Its components |
|---|---|---|
| `Collider` | A `RigidBody`. An `ImmovableBody` already has it | shape, collision filter |
| `ParticleCollider` | A `Particle`, which collides as its own sphere | collision filter, and the `Interceptor` tag |

```csharp
[WithGroup(typeof(RigidBody), typeof(Collider))] public partial struct Ship : IArchetype;
[WithGroup(typeof(ImmovableBody))] public partial struct Asteroid : IArchetype;
[WithGroup(typeof(Particle), typeof(ParticleCollider))] public partial struct Shell : IArchetype;
[WithGroup(typeof(RigidBody))] public partial struct Wreck : IArchetype;  // moves, and passes through everything
```

A body without a collider passes through everything, and no ray cast or range query finds it. The step moves it and does nothing else with it: finding
contacts is most of a tick's cost, and the queries that do it visit only archetypes with a collider. So leave the group out of whatever never collides. The
first step call throws if an archetype with a position has only a part of a collider, such as a shape and no filter. An archetype without a position is no
body, so it may keep either one for a use of its own.

A particle with the `Interceptor` tag is an interceptor, such as a point-defence round: it moves before the other particles and can hit them.

Positions are doubles, so a body can be a billion kilometres from the origin. Masses are doubles too, and everything else is a float. The units are metres, kilograms, seconds and
radians. Velocities are in world space, and angular velocity, inertia, drag and torque are in the body's frame.

A rigid body tumbles by Euler's equations. Angular drag only slows a spin and never reverses it, and a body without drag or torque keeps its angular momentum.

## Shapes

A shape is a set of spheres, capsules, boxes and convex hulls placed in the body's frame, registered once with the space's registry. A body names its shape by id in
`ShapeComponent`. Restitution and friction belong to the shape. When two bodies touch, the larger restitution counts, and the friction is the square root of the product of both. Registration checks the definition and lists every problem in one exception.

```csharp
var space = new PhysicsSpace();
int hull = space.Shapes.Register(new ShapeDefinition(
    new[] { Primitive.Capsule(new Vector3(0, 0, -40), new Vector3(0, 0, 40), 12), Primitive.Box(new Vector3(0, 15, 0), Quaternion.Identity, new Vector3(10, 4, 20)) },
    Restitution: 0.2f, Friction: 0.5f));
```

`Primitive.Hull` takes 4 to 64 points and is the smallest convex solid around them. Points inside it or in the middle of its faces change nothing. Points that all lie in one plane are
refused. Registration works out the solid's faces and edges once, so list each hull once and share the shape between bodies. `Primitive.FindHullFaces` gives the same faces to whoever wants
to show a hull.

A shape with a hollow, such as a carrier with a hangar, is made of several pieces, because one hull closes over every hollow it spans. Shapes may have hundreds of pieces: one with more
than 8 gets a tree of them at registration, so a body near it is tested only against the pieces it passes. A contact does not say which piece was hit.

## A tick

A tick is three calls in this order. A call out of order throws, and so does one for another world type than the first: a space serves one world. Each call runs its work on the StarEcs workers and returns when it is done.

```csharp
space.StepBodies<MainWorld>(1 / 20.0);  // move rigid bodies, find and resolve their contacts
// Read space.Contacts here: collision damage, effects.

space.StepInterceptors<MainWorld>();     // interceptors hit the particles where they stand
for (int buffer = 0; buffer < space.Contacts.BufferCount; buffer++)
{
    foreach (Contact hit in space.Contacts.GetBuffer(buffer))
    {
        if (hit.A.IsAlive) Ecs.Destroy(hit.A);  // the interceptor
        if (hit.B.IsAlive) Ecs.Destroy(hit.B);  // what it hit, which then takes no part in the particle phase
    }
}

space.StepParticles<MainWorld>();        // the other particles hit the bodies
// Read space.Contacts again: projectile hits.
```

`Contacts` holds the latest call's contacts, in one or more buffers: walk `GetBuffer(0)` to `GetBuffer(BufferCount - 1)`. A contact names both entities, and
gives the world point, the normal, the time within the tick, the overlap depth, the closing speed and the impulse. The step has already applied the response.
Game code reads contacts to apply damage or play effects. A buffer is valid until the next step call.

Bodies that lie against each other have a contact in every tick, with the time 0 and the impulse that presses them together over the tick. Code that reacts to
hits should therefore look at the closing speed, which is about zero for them. A body that lies in a corner is pushed by the floor and by the wall; its one contact
names the direction of the harder push, and its impulse is only what acted along that direction.

A tick may be 20 to 200 ms; `StepBodies` throws for any other length.

## Broken state

The step repairs nothing. When it finds a body that it cannot go on with, the call throws and names the body, and as after
[any other exception](architecture.md#error-handling) the program is expected to end.

- **A body that is not finite.** Each call throws if a body or particle that it moves gets a position, rotation, velocity or spin that is infinite or not a
  number, and `StepBodies` also looks at the immovable bodies. In the index, one such body would hide healthy ones: they would fly through each other, and rays
  and range queries would miss them. It comes from a value that the game wrote, such as a wrench along the direction of a zero vector, or from a motion too fast
  for the arithmetic, such as a spin of a billion radians per second. A body that a contact leaves like that is found when it is moved next, and a
  [held](#held-bodies) one once it is let go.
- **A velocity written between the calls.** From `StepBodies` to the end of `StepParticles`, the velocity and spin of a rigid body with a collider belong to the
  step. A particle's impulse is added to what the step left the body with, and the sum is written back, so anything written in between would be lost. The call
  throws when a particle hits such a body. Nothing notices one that is not hit, so write velocities before `StepBodies` or after `StepParticles`.
- **An `Interceptor` tag changed between `StepInterceptors` and `StepParticles`.** Each of the two calls moves the particles that it finds with or without the tag.
  One that loses it in between moves twice in that tick, and one that gets it does not move at all. Nothing checks this, because only a record of every particle
  that has moved would show it. Change the tag at any other time.

## Piles

Bodies that lie against each other are solved together, so a push on one goes through it to all the others in the same tick. That is what lets things lie still in
a ship that speeds up, and a stack stand.

- **What a pile is.** Two bodies are near each other when the gap between them is less than a tenth of the smaller one's radius as the tick begins, or when they
  touch during the tick. Bodies joined by such pairs, one after another, are a pile. It is solved as one if two of its bodies begin the tick near each other and
  any two of them touch in it. All others, such as two ships that fly into each other, get one impulse at the moment they meet, which costs less.
- **How it is solved.** The tick is cut into substeps of at most 1/240 s. In each, every contact is a stiff, damped spring that forgets a little of its push, so
  an error dies away in place of being handed on. A contact starts from the push it ended the last tick with, so a pile at rest has almost nothing left to work
  out. The push that holds a pile grows and shrinks with what drives it: when a thrust ends, the pushes it caused end too, and the pile does not spring apart.
  A push that changed during the tick, because a hit went through it, is trusted less, so a hard hit on one side of a hull does not disturb what lies on the
  other.
- **Contact points.** Boxes and convex hulls touch each other in up to four points, which carry the push, and friction acts once for each pair of pieces, in the middle of those points.
  A body so rests on its face and does not rock. The points are found as the tick begins, for the whole way that the bodies would go. If a push turns one of
  them away, they are found again before the two would touch, so a body is not held up by what it now flies past. They are also found again each time the two
  have turned by 0.2 rad against each other: a craft that hits a deck with its nose falls over within a tick, and its other end comes down where no point was
  before. Points that have kept their place on the lighter body go on with the push they had.
- **Overlaps.** Bodies can get inside each other between two ticks, because one is spawned there or turns into the other. They then drift apart, at no more than
  10 m/s, until they are clear. An overlap of less than a metre is gone after one tick of 100 ms, while two big ships spawned on one spot take many seconds. The
  drift only moves the bodies and gives them no speed. It is slow so that nothing jumps, and so that the walls of a hull take along what lies in it. While it
  lasts, the contacts stop the two from getting deeper into each other. Where there is no room for all, bodies that drift apart shove others into each other. The
  contacts of those only keep them from getting deeper too, and they drift apart from the next tick on. If their contacts parted them, they would keep the speed.
- **One way out.** Each pair drifts along one way, the shortest that clears all their pieces together. The pieces cannot each push their own way: a body that lies
  across a floor and a wall would be pushed up by one and down by the other, and be thrown or stay stuck. The way is searched once and then turns with the
  heavier body. For shapes of many pieces that are deep in each other the search stops early, so their way may be a little longer than the shortest. A pile
  searches only for so long in a tick. The pairs that are left over hold each other where they are until a later tick, so a crowd of big hulls does not hold up
  the tick.
- **Pressed bodies.** The slight overlap of bodies that press on each other is not one to drift out of. Their contacts part it slowly, so it adds little speed.
- **Bodies stuck in a hull.** Until it is out, a body that is inside one at least ten times as heavy is held like a part of it. If it could slide and turn in
  there, a hull that is hit would leave it behind, and it would come out on the other side of a deck.
- **Squeezed bodies.** A body that has turned upright in a low hangar is a little in the floor and a little in the ceiling, and the only place clear of both is
  outside. It does not drift out through the deck. Its contacts turn it instead until it fits. This holds for a body in one at least ten times as heavy, if it is
  less than a third of the way through the piece that it is deepest in. If it is still as deep after three seconds, it does not fit, and it takes the way out
  after all.
- **Pushes from two sides.** A body that is squeezed or stuck cannot give way to everything that pushes it. What each contact remembers of its push is limited
  for it, because the pushes would otherwise grow from substep to substep and fling it away.
- **Speed does not matter.** What happens between bodies depends only on how they move against each other, never on how fast all of them move together.

Piles are independent of each other and are solved in parallel, but one pile is solved by one thread. The method is that of
[bepuphysics2](https://github.com/bepu/bepuphysics2) and other current engines, substepping with soft contacts; the code is StarEcs's own.

## Filters

`CollisionFilterComponent` holds the layers a body is on, the layers it collides with, and an optional group. Two bodies collide when each one's mask
covers the other's layers and they do not share a nonzero group. A ship and its own shells share a group so they never hit each other.

An entity never changes archetype, so to switch off the collisions of one that has a collider, set its `Layers` to zero: it then collides with nothing and no
query finds it. It still moves, and costs as much as a body that collides. A body that something else moves is [held](#held-bodies) instead.

## Held bodies

The `Held` tag takes a rigid body out of the physics while it is set, for one that something else moves: a craft that rails carry through a hangar, or a crate on
a crane. Every `RigidBody` declares it.

```csharp
ship.SetTag<Held>();    // from here on the physics leaves it alone
// In every tick, after the step calls: write its position, rotation and velocities.
ship.ClearTag<Held>();  // it goes on from what was written last
```

- **A held body is not moved, hit or found.** It passes through everything and everything passes through it, and no ray cast or range query finds it. That holds
  at once: particles and queries skip a body that is held between the step calls, although `StepBodies` indexed it.
- **It costs next to nothing.** The step's queries pass over held bodies, so they are in no index and in no pile. All it does with them is empty their wrenches.
- **Nothing is left over when it is let go.** A wrench added to a held body is dropped, as it would otherwise add up and act all at once. What the step remembers
  of bodies that lie against each other, how hard they press and which way they get out of an overlap, lasts one tick, so a held body is forgotten. One that is
  let go inside another is a new [overlap](#piles), which it drifts out of.
- **Set and clear the tag between step calls,** not while one runs.
- **Every rigid body has the tag.** An archetype that lists the components of `RigidBody` one by one and leaves out the tag fails the first step call.
- **Only rigid bodies can be held.** An immovable body or a particle whose archetype declares the tag fails the first step call.

## Ray casts and range queries

`RayCast` finds the closest rigid or immovable body along a ray, optionally with a radius. `QueryRange` finds every body whose shape comes within a
radius of a point, and writes the hits into a buffer you supply. It returns how many it found, which can be more than fit in the buffer. Both see bodies where the latest `StepBodies` left them: their answers hold from the end
of one `StepBodies` until the next starts. A body the game moves in between is seen where the step left it, and one that is [held](#held-bodies) or destroyed is
not seen. Both may be called from any number of threads, allocate nothing, and must not run while a step call is running. A ray's precision does not depend on its
length, which may be up to `PhysicsSpace.MaxRayLength`, 10¹² metres.

`RayCast(rays, hits)` casts many rays in one call, on all cores, and returns when every hit is there. `hits[i]` is what a cast of `rays[i]` alone gives, and a ray
that hits nothing leaves a hit without an entity:

```csharp
space.RayCast(rays, hits);
if (!hits[7].Entity.IsNone) Aim(hits[7].Entity, hits[7].Distance);
```

An invalid ray throws as it does alone, and the message says which one it is. One batch runs at a time in a space, because it already uses every core; a second
one throws. Single casts and range queries may run beside it.

**Where a hit is.** A ray or a particle without a radius that goes into a box or a convex hull hits it exactly on the surface. Every other hit may lie up to the
[touching tolerance](#limits) before the surface: that of one with a radius, on a sphere or a capsule, or of one that comes so near a box or a convex hull
without reaching it. Along a ray that only grazes a surface, that centimetre can be metres.

**How a ray finds its hit.** The tree of bodies is walked nearest first, so a hit soon rules out most of what lies behind it. A body's box in the tree lies along the
world's axes and goes round its pieces as the body is turned, both when the tick begins and when it ends. A box round its bounding sphere would be cheaper to find, but
mostly empty for a long ship, and every ray or particle that crosses it costs a test. At each body, the ray is turned into
the body's own frame once, where eight boxes are tested with one set of instructions (`HullCast`). A convex hull is first tested as the box around it, among those
eight, and then by its own faces, eight at a time. Spheres and capsules are tested one by one, with the swept test that also serves rays with a radius.
A particle without a radius finds the body it hits in the same way.

**On the graphics card.** With an [accelerator](accelerator.md), batches of 20,000 rays or more go to the graphics card. Smaller ones gain little from the trip.
Nothing else changes for the caller. A hit from the card agrees within the touching tolerance: a ray that just grazes an edge may hit there and miss on the
processor, and of two bodies at the same distance either may be named.

- **Speed.** With 23,000 bodies, the RTX 5070 Ti of a laptop casts 285,000 rays in 2.4 ms and 4 million in 24 ms, sending the bodies included. The 16 cores beside it
  take 28 ms for the 285,000. A card with nothing else to do falls asleep between ticks and then takes longer: 13 ms for one such batch every 50 ms.
- **Bodies** are sent with the first big batch after a `StepBodies`, and later batches use them again. So a few large batches in a tick cost less than many
  small ones.
- **Range.** The card finds what is within 2,000 km, along each axis, of where the ray in the middle of the batch starts. Rays that leave this space are cast on the
  processor, so put rays from the same region into one batch. A body too far out for the card and so large that it reaches in sends the whole batch to the processor.
- **Rays for the processor.** The processor also casts rays with a radius, rays that met a body held or destroyed since the step, and the few whose hit
  the touching tolerance decides: those that start at a surface or pass very close to an edge. All of this happens within the same call. A portion of 262,144 rays with none
  for the card is not sent.
- **Waiting.** The calling thread [sleeps while the card works](accelerator.md#building-blocks), so it runs no queued work then.
- **Memory.** The card holds the bodies, the shapes and up to 45 MB of rays and hits for each space that cast a big batch. `Ecs.Dispose` frees it, so do not make a
  new space again and again.

`QueryParticleRange` does the same for particles, but only between `StepInterceptors` and `StepParticles`. It sees only the particles that some
interceptor's mask covered this tick, and with no interceptors it finds nothing.

## Determinism

With the scheduler single-threaded (`Ecs.Initialize(settings, SchedulerThreadingMode.SingleThreaded)`), two runs from the same state give the same
results bit for bit, contact lists included. Multi-threaded, contacts are found in an order that depends on timing, so results may differ slightly between
runs while each is valid. The accelerator cannot be switched on together with the single-threaded mode, because a card does not promise the same bits.

## Limits

- **Spin is ignored in sweeps.** A body sweeps along its path turned as it was when the tick began; its new rotation takes effect next tick.
- **A contact ends a body's first path.** After its first contact a body goes on with its new velocity for the rest of the tick. If that second leg meets
  another body, the two go on together from there with the velocity of their shared momentum. There is no contact and they keep their own velocities; the next
  tick reports the contact. A body at least ten times as heavy as the other goes on unchanged and takes the lighter one along. If one of the two is a hull, the
  much lighter bodies of its pile go with it and stay where they lie in it. Any other body can still run into one that was turned aside or taken along, by at
  most one tick's travel, and drifts out of it from the next tick on.
- **A deep overlap lasts.** Bodies that begin deep in each other are seen in each other until they have drifted apart: two battleships on one spot for about
  twenty seconds, and a dozen for about a minute.
- **A very long row settles slowly.** A push gets one body further in each substep. Rows of thirty bodies come to rest within seconds; longer ones ripple for
  longer, and so does any row that loose bodies keep hitting.
- **A particle stops against a light body.** A body's share of a particle's impulse lands after the phase, so a particle that hits a light body with
  little restitution stops at the contact for the rest of the tick. It never sinks in.
- **A fast tumble in a pile is only roughly right.** While a pile is solved, each body turns at a steady spin through the tick, but a long body that
  tumbles by a radian or more in a tick, at 10 rad/s and above in a tick of 100 ms, changes its spin on the way. Its contacts are then found where it would be
  at the steady spin. What they add to its turn goes on top of its free tumble, so it keeps its angular momentum. Its spin never comes out with more energy than
  the contacts left it, so after a hard hit it may lose a little momentum.
- **A very fast spin can still take a body into a thin wall.** Contact points are found at most once in a substep. Above about 50 rad/s a long body turns so far
  in one that its end can be in the wall before the next look.
- **One contact per pair a tick**, at the point that is pushed hardest, also when they touch in several places.
- **No joints, no sleeping, no continuous rotation.** Every body is stepped every tick.
- **Touching tolerance.** Surfaces count as touching within 1 cm, or 0.1% of the smaller shape for large ones.

## Code map

- `StarEcs.Physics/PhysicsSpace.cs`: `PhysicsSpace`: the three step calls, ray casts and range queries.
- `StarEcs.Physics/Components.cs`: the components, the `Interceptor` and `Held` tags and the body and collider groups.
- `StarEcs.Physics/Contacts.cs`: `Contact`, `ContactList`, `Ray`, `RayHit`, `RangeQuery`, `RangeHit`.
- `StarEcs.Physics/Shapes.cs`: `Primitive`, `ShapeRegistry` and the tables of registered shapes.
- `StarEcs.Physics/PointCast.cs`, `HullCast.cs`, `HullBoxes.cs`: a ray without a radius through the bodies and through one body's shape, and the shape's boxes laid out for it.
- `StarEcs.Physics/HullBuilder.cs`, `HullData.cs`, `HullMath.cs`: a convex hull built from its points, what is kept of it, and its distances and swept tests.
- `StarEcs.Physics/RayBatch.cs`: the job that casts many rays, and what makes a ray valid.
- `StarEcs.Physics/CardRays.cs`, `Shaders/rays.hlsl`: big batches on the graphics card: what is sent and read back, and the search itself.
- `StarEcs.Physics/StepQueries.cs`: the StarEcs queries the step runs over the bodies.
- `StarEcs.Physics/RigidMotion.cs`: `RigidMotion`, `Wrench`, `BodyProperties`, `MotionState`: how forces and torques move and turn a body.
- `StarEcs.Physics/Piles.cs`: `PileSolver`: finds the piles of a tick, solves them in parallel and remembers their pushes.
- `StarEcs.Physics/PileStep.cs`, `Patches.cs`: one tick of one pile, and the bodies, patches and points it works on.
- `StarEcs.Physics/WayOut.cs`: the shortest way by which one shape gets out of another.
- `StarEcs.Physics/Manifolds.cs`: the points in which two primitives touch.
- `StarEcs.Physics/BoxTree.cs`, `Bounds.cs`, `ShapeExtents.cs`: the tree of bounding boxes that finds which bodies are near each other, one such box, and how far a
  turned shape reaches, which gives a body's box its size.
- `StarEcs.Physics/Primitives.cs`, `ShapeMath.cs`, `Reach.cs`: swept tests, distances and the impulse response.
- `StarEcs.Physics/BodyValidation.cs`, `Validation.cs`: the checks of archetypes and component values. What a single mass, moment of inertia, drag, radius, friction or restitution may be is public in
  `PhysicsValidation`, so that a program that loads bodies from data can name the wrong value before it spawns anything.

## Testing

`StarEcs.Physics.Tests` covers shape and contact math, motion, ray casts and range queries, checks casts of every kind against a reference in doubles (`RayReference`), runs piles in a bucket under thrust, and runs whole scenes for repeatability, invariants and allocation. The tests of rays on the graphics card check it against the same reference, and are inconclusive on a machine without one. `PhysicsBenchmarks` measures six scenes, and `RayBatchOnCardBenchmarks` one of them on the card; see [benchmarks.md](benchmarks.md).
