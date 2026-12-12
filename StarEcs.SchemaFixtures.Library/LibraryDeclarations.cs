namespace StarEcs.SchemaFixtures.Library;

[Component]
public struct LibraryPosition
{
    public int X;
}

[Component]
public struct LibraryVelocity
{
    public int X;
}

/// <summary>A tag that reaches the game's ship through <see cref="LibraryBody"/>.</summary>
[Tag]
public struct LibraryResting;

/// <summary>A reusable library group; it names no archetypes, so a game or mod uses it with <see cref="WithGroupAttribute"/>. It also brings a tag.</summary>
[ComponentGroup, WithComponent(typeof(LibraryPosition), typeof(LibraryVelocity)), WithTag(typeof(LibraryResting))]
public struct LibraryBody;

/// <summary>An archetype in this unlisted library, so it is outside the schema: typed access compiles, but resolving it at runtime throws (D30).</summary>
[WithComponent(typeof(LibraryPosition))]
public struct LibraryStray : IArchetype;
