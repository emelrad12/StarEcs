using StarEcs.SchemaFixtures.Game;

namespace StarEcs.SchemaFixtures.Mod;

/// <summary>A mod component that extends the game's ship through its own <see cref="PartOfAttribute"/>.</summary>
[Component, PartOf(typeof(GameShip))]
public struct ModFuel
{
    public int Amount;
}

/// <summary>A mod component that needs another one, which no archetype and no group names.</summary>
[Component, Needs(typeof(ModShieldCharge))]
public struct ModShield
{
    public int Strength;
}

[Component]
public struct ModShieldCharge
{
    public int Seconds;
}

[Tag]
public struct ModShieldsUp;

/// <summary>A mod tag that extends the game's ship through its own <see cref="PartOfAttribute"/>; unlike a component, it still needs <see cref="TagAttribute"/>.</summary>
[Tag, PartOf(typeof(GameShip))]
public struct ModTargeted;

/// <summary>A mod group that extends both game archetypes with its components and its tag.</summary>
[ComponentGroup, PartOf(typeof(GameShip), typeof(GameWall)), WithComponent(typeof(ModShield)), WithTag(typeof(ModShieldsUp))]
public struct ModDefences;
