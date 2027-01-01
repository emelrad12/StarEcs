using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The read-only schema query, over the schema the test host initializes: the game and mod fixtures and this assembly, but not the library fixture.
/// StarEcs is initialized for the whole test run, so the throws before <c>Initialize</c> are not covered here.
/// </summary>
public class SchemaQueryTest
{
    [TestClass]
    public class Archetypes
    {
        [TestMethod]
        public void Archetypes_ListedAssemblies_IncludeTheirArchetypes()
        {
            Assert.ContainsAll([typeof(GameShip), typeof(GameWall)], global::StarEcs.Ecs.Archetypes.ToArray());
        }

        [TestMethod]
        public void Archetypes_UnlistedLibraryArchetype_IsNotIncluded() => Assert.DoesNotContain(typeof(LibraryStray), global::StarEcs.Ecs.Archetypes.ToArray());

        [TestMethod]
        public void Archetypes_Order_IsTheOrdinalOrderOfTheirFullNames()
        {
            IReadOnlyList<Type> archetypes = global::StarEcs.Ecs.Archetypes;

            Assert.AreSequenceEqual(archetypes.OrderBy(archetype => archetype.FullName, StringComparer.Ordinal).ToArray(), archetypes.ToArray());
        }
    }

    [TestClass]
    public class GetComponents
    {
        [TestMethod]
        public void GetComponents_ArchetypeWithEveryKindOfMembership_ListsThemAllInOrdinalOrder()
        {
            // GameHealth is direct, LibraryPosition and LibraryVelocity come through a group, GameCargo and ModFuel through their own PartOf, and ModShield
            // through a mod group's PartOf. ModShieldCharge is there because ModShield needs it.
            Type[] expected = [typeof(GameCargo), typeof(GameHealth), typeof(LibraryPosition), typeof(LibraryVelocity), typeof(ModFuel), typeof(ModShield), typeof(ModShieldCharge)];

            Assert.AreSequenceEqual(expected, global::StarEcs.Ecs.GetComponents(typeof(GameShip)).ToArray());
        }

        [TestMethod]
        public void GetComponents_ArchetypeExtendedByAModGroup_ListsTheGroupsComponents() =>
            Assert.AreSequenceEqual(new[] { typeof(LibraryPosition), typeof(ModShield), typeof(ModShieldCharge) }, global::StarEcs.Ecs.GetComponents(typeof(GameWall)).ToArray());

        [TestMethod]
        public void GetComponents_ArchetypeOutsideTheSchema_ThrowsArgument() =>
            Assert.ThrowsExactly<ArgumentException>(() => global::StarEcs.Ecs.GetComponents(typeof(LibraryStray)));

        [TestMethod]
        public void GetComponents_TypeThatIsNoArchetype_ThrowsArgument() => Assert.ThrowsExactly<ArgumentException>(() => global::StarEcs.Ecs.GetComponents(typeof(GameHealth)));

        [TestMethod]
        public void GetComponents_Null_ThrowsArgumentNull() => Assert.ThrowsExactly<ArgumentNullException>(() => global::StarEcs.Ecs.GetComponents(null!));
    }

    [TestClass]
    public class GetTags
    {
        [TestMethod]
        public void GetTags_ArchetypeWithEveryKindOfMembership_ListsThemAllInOrdinalOrder() =>
            Assert.AreSequenceEqual(new[] { typeof(GameDocked), typeof(LibraryResting), typeof(ModShieldsUp), typeof(ModTargeted) }, global::StarEcs.Ecs.GetTags(typeof(GameShip)).ToArray());

        [TestMethod]
        public void GetTags_ArchetypeExtendedByAModGroup_ListsTheGroupsTags() =>
            Assert.AreSequenceEqual(new[] { typeof(ModShieldsUp) }, global::StarEcs.Ecs.GetTags(typeof(GameWall)).ToArray());

        [TestMethod]
        public void GetTags_ArchetypeOutsideTheSchema_ThrowsArgument() => Assert.ThrowsExactly<ArgumentException>(() => global::StarEcs.Ecs.GetTags(typeof(LibraryStray)));

        [TestMethod]
        public void GetTags_Null_ThrowsArgumentNull() => Assert.ThrowsExactly<ArgumentNullException>(() => global::StarEcs.Ecs.GetTags(null!));
    }
}
