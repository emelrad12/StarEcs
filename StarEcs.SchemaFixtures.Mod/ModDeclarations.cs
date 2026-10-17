using StarEcs.SchemaFixtures.Game;

namespace StarEcs.SchemaFixtures.Mod;

/// <summary>A mod component that extends the game's ship through its own <see cref="PartOfAttribute"/>.</summary>
[PartOf(typeof(GameShip))]
public struct ModFuel
{
    public int Amount;
}

[Component]
public struct ModShield
{
    public int Strength;
}

/// <summary>A mod group that extends both game archetypes with its components (D10).</summary>
[ComponentGroup, PartOf(typeof(GameShip), typeof(GameWall)), WithComponent(typeof(ModShield))]
public struct ModDefences;
