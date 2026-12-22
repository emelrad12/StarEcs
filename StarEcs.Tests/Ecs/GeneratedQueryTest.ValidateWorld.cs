using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

/// <summary>A single-archetype query over no live entities schedules nothing, so its own world check is all that rejects an inactive world.</summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public partial class ValidateWorld
    {
        [TestMethod]
        public void ValidateWorld_QueryAfterTheWorldIsDisposed_Throws()
        {
            using (global::StarEcs.Ecs.CreateWorld<DisposedWorld>()) TouchQuery<DisposedWorld>().Complete();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => TouchQuery<DisposedWorld>());

            StringAssert.Contains(failure.Message, "is not active");
        }

        [Query(typeof(GameShip))]
        private static void Touch<TWorld>(in LibraryPosition position) where TWorld : struct, IWorld { }

        private readonly struct DisposedWorld : IWorld;
    }
}
