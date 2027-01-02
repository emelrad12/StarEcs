# Schema

The schema is the set of archetypes, components, tags, groups and worlds that a program declares before it starts. Declarations are attributes on structs. The analyzer checks them as each assembly compiles, and `Ecs.Initialize` reads them from the listed assemblies, validates them together, and closes the schema. Once closed, the schema never changes for the life of the program. This document owns the declaration rules. Storage layout is in [storage.md](storage.md), entity handles and tags in [entities.md](entities.md), and query declarations in [queries.md](queries.md).

## Roles

Every type in the schema carries exactly one role marker. A type with no marker, or with two, is a schema error.

| Marker | Applies to | Meaning |
|---|---|---|
| `IArchetype` | struct | An archetype: one entity shape. Declares its components with `[WithComponent]`, `[WithGroup]` and `[WithTag]`. |
| `[Component]` | struct | A component. Named by `[WithComponent]`, or added to archetypes by `[PartOf]`. |
| `[ComponentGroup]` | struct | A reusable bundle of components, tags and groups. Named by `[WithGroup]`, or added by `[PartOf]`. |
| `[Tag]` | struct | A per-entity on/off flag. Named by `[WithTag]`, or added by `[PartOf]`. See [entities.md](entities.md). |

`[PartOf(...)]` is not a role. It sits beside a role marker and declares where the type is added. A `[PartOf]` alone, or on an archetype, is an error. `[WithComponent]`, `[WithGroup]` and `[WithTag]` are allowed only on archetypes and groups, and [`[Needs]`](#needs) only on components.

Attributes name types with `typeof(...)` arguments, never generic type arguments, so each concept has one attribute type.

## Archetypes

```csharp
[Component] public struct Position { public Vector2 Value; }
[Component] public struct Velocity { public Vector2 Value; }
[Component] public struct Fuel { public float Value; }
[Tag] public struct Docked;

[ComponentGroup, WithComponent(typeof(Position), typeof(Velocity))]
public struct Motion;

[WithGroup(typeof(Motion)), WithComponent(typeof(Fuel)), WithTag(typeof(Docked))]
public struct Ship : IArchetype;
```

- An archetype is a struct that implements the empty `IArchetype` marker. It need not be `partial`.
- A component named in `[WithComponent]` must be marked `[Component]`. A tag named in `[WithTag]` must be marked `[Tag]`. A group named in `[WithGroup]` must be marked `[ComponentGroup]`.
- An archetype's component set is complete before the first spawn. An entity keeps its archetype for its whole life, so no component or archetype transition exists. State that switches on and off at runtime uses a tag.
- Two archetypes with the same full name in different assemblies are an error. Archetype ids are assigned in ordinal order of full names, so they do not depend on declaration order or on the assembly list order.

## Component declarations

A component is a non-generic, non-byref-like struct. It and every containing type must be non-private, non-protected and non-file-local. It may hold managed references. A component type is the same for every archetype that holds it.

Components may be declared with one of two layouts:

- `ComponentLayout.Structs` (the default): one array of whole structs per archetype.
- `ComponentLayout.Columns`: one array per field, a column. The struct must be `partial`, because the generator adds its views to it. Such a component is declared like this:

```csharp
[Component(Layout = ComponentLayout.Columns)]
public partial struct Body { public double X, Y, Z, VX, VY, VZ; }
```

Rules for a columnar component (`SECS017` for `partial`, `SECS020` for the rest, and all of them again at `Initialize`):

- It needs at least one instance field, and every instance field is public and mutable.
- A field may not be `readonly`, an auto-property, a pointer or a fixed-size buffer.
- A field may not use the names the generated members take: `Ref`, `ReadOnlyRef`, `Columns`, `ReadOnlyColumns`, `Of`, `Load` or `Store`.
- A nested struct field is one column. Managed fields are allowed as columns, with `Span` access only.
- The generator emits `Ref`, `ReadOnlyRef`, `Columns`, `ReadOnlyColumns` and `Of` into the partial struct. A component built without the generator's views fails `Initialize`.

Reasons for the field rules: each field must map to exactly one column the generator can read, and a field whose meaning the column form cannot express would be silently dead.

## Groups

A group is a compile-time bundle. It lists its own components, tags and other groups. Groups exist only while the schema is resolved: an archetype's component set is the union of its direct declarations and the expansion of its groups, and the runtime schema never contains a group. Nothing queries by group.

- A group may nest other groups. A cycle through nested groups is an error that names the cycle.
- A type reached through two groups, or through a diamond of nested groups, is a duplicate path (see below).

## Mod extensions: `PartOf`

`[PartOf(...)]` lets an assembly add a component, tag or whole group to archetypes it does not own. It is repeatable and names archetypes, or components of such archetypes.

```csharp
[Component, PartOf(typeof(Host.Ship))]
public struct Cargo { public int Units; }

[ComponentGroup, PartOf(typeof(Host.Ship)), WithGroup(typeof(Body)), WithComponent(typeof(Fuel))]
public struct ShipPhysics;

[Tag, PartOf(typeof(Host.Ship))]
public struct Smuggler;
```

Rules:

- An archetype never carries `[PartOf]`.
- Every type named by `[PartOf]` must be an archetype in the schema or a component.
- Every component reaches an archetype by exactly one path. The paths are a direct `[WithComponent]` or `[WithTag]`, one group (possibly nested), the component's own `[PartOf]`, and a group's `[PartOf]`. A second path is an error, and the error names both. This includes two groups sharing a member and a diamond of nested groups. Each archetype stores a member once, so a second path would make two entries for one member.
- The assembly that declares an extension must be listed in `EcsSettings.Assemblies` (see [architecture.md](architecture.md)).

### Extending whatever has a component

`[PartOf]` naming a component adds to every archetype that has the component, also to those of assemblies that the extension knows nothing of:

```csharp
// the host
[Component, Needs(typeof(Body), typeof(Engines))]
public struct Vessel;

// one mod
[Component, PartOf(typeof(Host.Vessel))]
public struct Radar { public float Range; }

// another mod, which does not know the first
[WithComponent(typeof(Host.Vessel), typeof(Shield))]
public struct ShieldedShip : IArchetype;   // has Vessel, Body, Engines, Shield and Radar
```

So a component can stand for a kind of thing, as `Vessel` does here. It is the list of what belongs to that kind, every mod can extend it, and whoever bases an archetype on it gets what all others have added. A group cannot do that, because nothing can ask an entity for a group.

- It is as if the component named the extension in its own [`[Needs]`](#needs), and the same rules hold: it applies however the component reached the archetype, it brings its own needs and extensions, and it only fills a gap. So it is not a path, and an archetype may also name the extension itself.
- A component that no archetype has can be named. That adds to nothing.

## Needs

A component that cannot work without others names them in `[Needs(...)]`. Every archetype with the component gets what it does not have already. So an archetype names only what sets it apart, and nobody has to know, or can forget, what else the component's queries ask for. That matters most for a mod, whose author did not write those queries: a query passes over an archetype that lacks one of its components, and says nothing.

```csharp
[Component, Needs(typeof(Aim), typeof(Shooting))]
public struct Gun { public float Range; }

[ComponentGroup, WithComponent(typeof(Ammo)), WithTag(typeof(Loaded))]
public struct Shooting;

[WithComponent(typeof(Gun))]
public struct Cannon : IArchetype;   // has Gun, Aim, Ammo and Loaded
```

Rules:

- `[Needs]` is repeatable, stands on a component, and names components, tags and groups.
- It applies however the component reached the archetype: by the archetype's own declaration, by a group, by `[PartOf]`, or because another component needs it.
- What is added brings its own needs. Two components may need each other.
- A need only fills a gap. It is not a path by which a member reaches an archetype, so an archetype, a group or a `[PartOf]` may bring the same member, and several components may need it. Groups named in `[Needs]` may overlap for the same reason.
- An archetype cannot have a component without its needs, so a component names only what it cannot work without.
- Needs cost nothing at runtime. They are resolved when the schema is built, and `Ecs.GetComponents` lists what they added like everything else.

## The closed schema

`Ecs.Initialize` builds the schema from every listed assembly, validates it and closes it.

- Validation runs for every archetype, component, tag, group and world, and all problems appear in one exception.
- Every world contains storage for every schema archetype, so the set of archetypes is the same in every world.
- Runtime code cannot introduce component types, tags or archetypes. Entities are created only for archetypes in the schema, and a type outside it is rejected with an error that names `EcsSettings.Assemblies`.
- The schema's component and archetype order is fixed at close, so the runtime ids (archetype ids and world ids) are stable for the program's life.

A program can read the closed schema: `Ecs.Archetypes` lists every archetype in the order of the archetype ids, and `Ecs.GetComponents(archetype)` and `Ecs.GetTags(archetype)` list what one of them has, however it got it, in ordinal order of the full names. They throw while StarEcs is not initialized, and the last two also for a type that is no archetype of the schema.

Diagnostics come from two places, and the split matters when you change a rule:

| Check | Where | Reported as |
|---|---|---|
| Roles, shapes, what the attributes name, group cycles, repeated paths, columnar fields, destructor and spawn hook forms | `EcsAnalyzer` at compile time, and `RuntimeSchema` at `Initialize` | `SECS017`, `SECS020` and `SECS021`, and one `InvalidOperationException` |
| Duplicate full names, `[PartOf]` naming an archetype outside the listed assemblies | `RuntimeSchema` at `Initialize` | The same `InvalidOperationException` |
| Query declaration shape, repeated types in `[Query]` or `[Without]`, membership proofs, the role of a type in component and tag access | `EcsAnalyzer` at compile time | The other `SECS0xx` diagnostics, which fail the build |

The declaration rules are checked twice because each check sees something the other cannot. The analyzer reports a mistake at the line that makes it, but it knows only the compiling assembly and its references. The runtime sees every listed assembly, so it finds what two mods that do not reference each other do together, such as both adding one component to an archetype, it brings what one of them adds to a component to the archetypes of the other, and it also covers an assembly built without the analyzer. A change to a declaration rule changes `SchemaRules` and `RuntimeSchema` together.

The generator reports nothing itself; it emits code.

## Membership proof

Typed access (`Entity<TWorld, TArchetype>.Get<T>()`, the same members on `SpawnReservation<TWorld, TArchetype>`, `Read<T>()` on `ReadOnlyEntity<TWorld, TArchetype>`, `Set<T>()` on `BufferedSpawn<TWorld, TArchetype>`, generated query parameters and `Of` on a typed handle) reads or writes the component array directly, or stages a value for it. The analyzer proves that the archetype has the component before the code compiles. The proof counts:

- the archetype's own `[WithComponent]` and `[WithTag]` declarations and its expanded `[WithGroup]` declarations;
- every `[PartOf]` naming the archetype, in the compiling assembly and in every referenced assembly that uses StarEcs;
- what the components found so far name in `[Needs]`, and every `[PartOf]` naming one of them, and the same again for what that adds.

If the proof fails, the build fails (`SECS005` for a component, `SECS015` for a tag). A cycle in group expansion is reported as the cycle rather than as a membership result. An unresolved generic type parameter cannot be proven and fails the build as well. The analyzer must be on in every consumer. With it off, an invalid access compiles and reads an empty array.

## Query-relevant schema

Queries name archetypes in `[Query(typeof(A), ...)]` and `[VectorizedQuery(...)]`, or match by component when no archetype is named. A query over an argument-free `[Query]` resolves its matching archetypes at runtime, on the first call per world type. A `[Without]` component that exists in no archetype excludes nothing. The query rules are in [queries.md](queries.md).

## Worlds

A world is a marker: a struct that implements the empty `IWorld` interface.

```csharp
public struct MainWorld : IWorld;
```

- Every world type parameter in StarEcs is constrained `where TWorld : struct, IWorld`. Passing anything else does not compile.
- A world is a non-generic, non-byref-like struct. Unlike an archetype, it may be private, nested or file-local. Generated code names a world only for a query whose handle names it, and that code is in the query's own type, which can see the world. A private nested test world works.
- `Initialize` discovers worlds in the listed assemblies, validates them and gives each a dense runtime id, in ordinal order of its full name. The plain `Entity` handle carries that id.
- There is no default world. Every spawn, destroy and handle narrowing names its world. A query's world is named by its callback's handle or else by each call (see [queries.md](queries.md#the-querys-world)).
- Each world marker has at most one live lifetime. `Ecs.CreateWorld<TWorld>()` returns a `WorldLifetime<TWorld>` disposable token. Creating a second live lifetime throws "World ... is already active."
- Creating a world requires an initialized program. A world outside the schema cannot be created or narrowed to: `CreateWorld` and `As<TWorld>()` throw, naming the world and `EcsSettings.Assemblies`.
- Disposal completes the world's outstanding jobs, runs the destructors of its live entities, and then releases its storage. It throws and changes nothing if a registered mutation buffer still holds commands. After disposal the same marker may be created again, from clean per-world state. Storage and disposal mechanics are in [storage.md](storage.md) and [entities.md](entities.md).
- Parallel tests use a distinct world marker per test class or method, so their storage stays separate. A private nested world struct serves this purpose.

## Rules and invariants

- The schema is closed at `Initialize`: no component, tag or archetype can be added at runtime, and an entity never changes archetype. Runtime on/off state is a tag.
- Every type has exactly one role marker, and every member reaches an archetype by exactly one path. What a component needs, and what is part of it, is filled in where no path brings it.
- Attributes name types with `typeof`, never generic arguments.
- Schema errors are collected and reported together, at compile time as at `Initialize`, so a mod author sees every problem in one run.
- `SchemaRules` and `RuntimeSchema` state the same declaration rules. The runtime's are the complete set. When every assembly is listed, the analyzer rejects nothing that the runtime accepts.
- Every assembly that declares archetypes, worlds, extensions, managers or stages is listed in `EcsSettings.Assemblies`.
- Typed access relies on the analyzer's membership proof; analyzers stay enabled in every consumer.

## Code map

- `StarEcs/Ecs/Schema.cs`: the attributes (`ComponentAttribute`, `ComponentGroupAttribute`, `WithComponentAttribute`, `WithGroupAttribute`, `PartOfAttribute`, `NeedsAttribute`, `TagAttribute`, `WithTagAttribute`, `QueryAttribute`, `VectorizedQueryAttribute`, `WithoutAttribute`, `IfTagAttribute`, `IfNotTagAttribute`) and `IArchetype`.
- `StarEcs/Ecs/RuntimeSchema.cs`: `RuntimeSchema.Build`, `Builder`, every validation rule, the path and cycle checks, the needs, and the id assignment.
- `StarEcs/Ecs/Columns.cs`: `ComponentLayout`, `ColumnarLayout` (the field rules), `IColumnarComponent<TSelf>`, and `IColumnarView<TSelf>`, which the generated `Ref` and `ReadOnlyRef` implement so a columnar destructor or spawn hook can be given its view.
- `StarEcs/Ecs/Ecs.cs`: `IWorld`, `Ecs.CreateWorld`, `WorldLifetime<TWorld>` and `WorldState<TWorld>`.
- `StarEcs/Ecs/ComponentDestructor.cs`: `IComponentDestructor` and `IColumnarDestructor<TRef>`.
- `StarEcs/Ecs/SpawnHooks.cs`: the component, columnar and archetype validator and spawned interfaces, and `SpawnHookLayout`, the rules `RuntimeSchema` checks for them.
- `StarEcs.Generators/SchemaRules.cs`: the declaration rules as the analyzer checks them.
- `StarEcs.Generators/EcsAnalyzer.cs`: the membership proof and the query diagnostics.
- `StarEcs.Generators/Diagnostics.cs`: the `SECS` descriptors.
- `StarEcs.Generators/MembershipIndex.cs`: the membership index the analyzer builds from the compiling assembly and its references.

## Testing

- `StarEcs.Tests/Ecs/RuntimeSchemaTest.cs`, `RuntimeSchemaTest.Columnar.cs`, `RuntimeSchemaTest.Tags.cs`, `RuntimeSchemaTest.Needs.cs` and `RuntimeSchemaTest.SpawnHooks.cs` cover the role, path, cycle, columnar, need and spawn hook rules, with fixtures in `RuntimeSchemaTest.Fixtures.cs`.
- `StarEcs.Tests/Ecs/ArchetypeIdTest.cs` and `WorldIdTest.cs` cover id assignment. `WorldLifetimeTest.cs` and `IWorldTest.cs` cover world lifetimes and the marker constraint.
- `StarEcs.Tests/Ecs/ColumnarSchema.cs` and `ColumnarAccessTest.cs` cover columnar declarations.
- `StarEcs.Generators.Tests/EcsAnalyzerTest.cs`, `EcsAnalyzerTest.Tags.cs` and `EcsAnalyzerTest.Needs.cs` cover the membership proof and the diagnostics, and `EcsAnalyzerTest.Schema.cs` the declaration rules.

## Not built yet

- `[Flatten]` for nested struct fields of a columnar component.
