using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public sealed partial class EcsTest
{
    /// <summary>How long the program's hooks live.</summary>
    [TestClass]
    public sealed class ProgramHooks
    {
        // It restarts the program that the other tests share, so it runs on its own.
        [TestMethod]
        [DoNotParallelize]
        public void Hooks_ProgramStartedAgain_AreNewAndThereAreNoneInBetween()
        {
            Hooks before = global::StarEcs.Ecs.Hooks;

            EcsTestHost.RunOnOwner(() =>
            {
                global::StarEcs.Ecs.Dispose();
                try
                {
                    Assert.ThrowsExactly<InvalidOperationException>(() => _ = global::StarEcs.Ecs.Hooks);
                    // A bag needs the program only for a manager that requires its hooks.
                    using (ManagerBag.Create([typeof(QuietManager)])) { }
                    Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(HookedManager)]));
                }
                finally
                {
                    global::StarEcs.Ecs.Initialize(EcsTestHost.Settings);
                }

                return 0;
            });

            Assert.AreNotSame(before, global::StarEcs.Ecs.Hooks);
        }

        [IsManager]
        private sealed class QuietManager
        {
            public QuietManager(ManagerBag managers) { }
        }

        [IsManager]
        [RequiresManager(typeof(global::StarEcs.Hooks))]
        private sealed class HookedManager
        {
            public HookedManager(ManagerBag managers) => managers.Get<global::StarEcs.Hooks>();
        }
    }
}
