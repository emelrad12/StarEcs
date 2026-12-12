using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>A tag's index is per archetype, dense from 0 in ordinal full-name order, and resolves only for a tag the archetype declares (entity tags spec P2).</summary>
[TestClass]
public class TagTest
{
    [TestClass]
    public class Id
    {
        [TestMethod]
        public void Id_TagsOfTheArchetype_ReturnTheirIndicesInNameOrder()
        {
            Assert.AreEqual(0, Tag<GameShip, GameDocked>.Id);
            Assert.AreEqual(1, Tag<GameShip, LibraryResting>.Id);
            Assert.AreEqual(2, Tag<GameShip, ModShieldsUp>.Id);
            Assert.AreEqual(3, Tag<GameShip, ModTargeted>.Id);
        }

        [TestMethod]
        public void Id_SameTagOnAnotherArchetype_ReturnsThatArchetypesIndex() => Assert.AreEqual(0, Tag<GameWall, ModShieldsUp>.Id);

        [TestMethod]
        public void Id_TagTheArchetypeLacks_ThrowsNamingBoth()
        {
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => Tag<GameWall, GameDocked>.Id);

            StringAssert.Contains(exception.Message, typeof(GameWall).FullName);
            StringAssert.Contains(exception.Message, typeof(GameDocked).FullName);
        }

        [TestMethod]
        public void Id_TypeThatIsNoTag_ThrowsNamingIt()
        {
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => Tag<GameShip, GameHealth>.Id);

            StringAssert.Contains(exception.Message, typeof(GameHealth).FullName);
        }

        [TestMethod]
        public void Id_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => Tag<LibraryStray, LibraryResting>.Id);

            StringAssert.Contains(exception.Message, typeof(LibraryStray).FullName);
            StringAssert.Contains(exception.Message, "EcsSettings.Assemblies");
        }
    }
}
