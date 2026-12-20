using StarEcs.SchemaFixtures.Library;

namespace StarEcs.SchemaFixtures.Game;

[WithGroup(typeof(LibraryBody)), WithComponent(typeof(GameHealth)), WithTag(typeof(GameDocked))]
public struct GameShip : IArchetype;

[Tag]
public struct GameDocked;

[WithComponent(typeof(LibraryPosition))]
public struct GameWall : IArchetype;

[Component]
public struct GameHealth
{
    public int Value;
}

[Component, PartOf(typeof(GameShip))]
public struct GameCargo
{
    public int Units;
}
