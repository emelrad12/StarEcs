using StarEcs.SchemaFixtures.Library;

namespace StarEcs.SchemaFixtures.Game;

[WithGroup(typeof(LibraryBody)), WithComponent(typeof(GameHealth))]
public struct GameShip : IArchetype;

[WithComponent(typeof(LibraryPosition))]
public struct GameWall : IArchetype;

[Component]
public struct GameHealth
{
    public int Value;
}

[PartOf(typeof(GameShip))]
public struct GameCargo
{
    public int Units;
}
