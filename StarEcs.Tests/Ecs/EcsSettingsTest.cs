using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public class EcsSettingsTest
{
    private static readonly Assembly First = typeof(EcsSettingsTest).Assembly;
    private static readonly Assembly Second = typeof(global::StarEcs.Ecs).Assembly;

    [TestClass]
    public class ReadAssemblies
    {
        [TestMethod]
        public void ReadAssemblies_DistinctAssemblies_ReturnsThemInOrder()
        {
            var settings = new EcsSettings { Assemblies = [Second, First] };

            CollectionAssert.AreEqual(new[] { Second, First }, settings.ReadAssemblies());
        }

        [TestMethod]
        public void ReadAssemblies_AssemblyListedTwice_ThrowsNamingIt()
        {
            var settings = new EcsSettings { Assemblies = [First, Second, First] };

            var failure = Assert.ThrowsExactly<ArgumentException>(settings.ReadAssemblies);
            StringAssert.Contains(failure.Message, First.FullName!);
        }

        [TestMethod]
        public void ReadAssemblies_NullEntry_Throws()
        {
            var settings = new EcsSettings { Assemblies = [First, null!] };

            Assert.ThrowsExactly<ArgumentException>(settings.ReadAssemblies);
        }

        [TestMethod]
        public void ReadAssemblies_NullList_Throws()
        {
            var settings = new EcsSettings { Assemblies = null! };

            Assert.ThrowsExactly<ArgumentException>(settings.ReadAssemblies);
        }
    }

    [TestClass]
    public class Initialize
    {
        // The test host has already initialized StarEcs, so this only passes if the settings are checked before anything starts.
        [TestMethod]
        public void Initialize_AssemblyListedTwice_ThrowsBeforeStarting()
        {
            Assert.ThrowsExactly<ArgumentException>(() => global::StarEcs.Ecs.Initialize(new EcsSettings { Assemblies = [First, First] }));
        }

        [TestMethod]
        public void Initialize_WithAThreadingModeAndAnAssemblyListedTwice_ThrowsBeforeStarting()
        {
            var settings = new EcsSettings { Assemblies = [First, First] };

            Assert.ThrowsExactly<ArgumentException>(() => global::StarEcs.Ecs.Initialize(settings, StarEcs.Scheduling.SchedulerThreadingMode.SingleThreaded));
        }

        [TestMethod]
        public void Initialize_UnknownThreadingMode_ThrowsBeforeStarting()
        {
            var settings = new EcsSettings { Assemblies = [First] };

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => global::StarEcs.Ecs.Initialize(settings, (StarEcs.Scheduling.SchedulerThreadingMode)99));
        }

        [TestMethod]
        public void Initialize_AlreadyInitialized_ThrowsNamingStarEcs()
        {
            var settings = new EcsSettings { Assemblies = [First] };

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Initialize(settings));

            Assert.AreEqual("StarEcs is already initialized.", failure.Message);
        }
    }
}
