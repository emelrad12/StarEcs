using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class DestroyContextTest
{
    [TestClass]
    public sealed class Destroy
    {
        [TestMethod]
        public void Destroy_DeadEntity_DoesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DeadWorld>();
            var dead = global::StarEcs.Ecs.Spawn<DeadWorld, PlainArchetype>().Commit();
            global::StarEcs.Ecs.Destroy(dead);
            var log = new DestroyLog();
            var target = Destructors.Spawn(log.Record("target", Destructors.Queue<DeadWorld>(dead)));
            // The replacement takes the dead entity's slot, so a queued stale handle must not reach it.
            var replacement = global::StarEcs.Ecs.Spawn<DeadWorld, PlainArchetype>().Commit();

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsTrue(replacement.IsAlive);
            CollectionAssert.AreEqual(new[] { "target" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_AlreadyQueuedEntity_DestroysItOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TwiceWorld>();
            var log = new DestroyLog();
            var queued = Destructors.Spawn(log.Record<TwiceWorld>("queued"));
            var target = Destructors.Spawn(Destructors.Queue<TwiceWorld>(queued), Destructors.Queue<TwiceWorld>(queued));

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsFalse(queued.IsAlive);
            CollectionAssert.AreEqual(new[] { "queued" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_EntityBeingDestroyed_DoesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SelfWorld>();
            var log = new DestroyLog();
            var target = Destructors.Spawn(log.Record<SelfWorld>("target", (entity, context) => context.Destroy(entity)));

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsFalse(target.IsAlive);
            CollectionAssert.AreEqual(new[] { "target" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_TypedEntity_DestroysItInTheSameCall()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TypedWorld>();
            var plain = global::StarEcs.Ecs.Spawn<TypedWorld, PlainArchetype>().Commit();
            var target = Destructors.Spawn<TypedWorld>((_, context) => context.Destroy(plain));

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsFalse(plain.IsAlive);
        }

        [TestMethod]
        public void Destroy_DefaultContext_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultContextWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DefaultContextWorld, PlainArchetype>().Commit();

            Assert.ThrowsExactly<InvalidOperationException>(() => default(DestroyContext<DefaultContextWorld>).Destroy(plain));
            Assert.IsTrue(plain.IsAlive);
        }

        [TestMethod]
        public void Destroy_NarrowedPlainEntity_DestroysItInTheSameCall()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NarrowedWorld>();
            Entity entity = global::StarEcs.Ecs.Spawn<NarrowedWorld, PlainArchetype>().Commit();
            var target = Destructors.Spawn<NarrowedWorld>((_, context) => context.Destroy(entity.As<NarrowedWorld>()));

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsFalse(entity.IsAlive);
        }

        [TestMethod]
        public void Destroy_NarrowedDefaultPlainEntity_DoesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoneWorld>();
            var log = new DestroyLog();
            var target = Destructors.Spawn(log.Record<NoneWorld>("target", (_, context) => context.Destroy(default(Entity).As<NoneWorld>())));

            global::StarEcs.Ecs.Destroy(target);

            CollectionAssert.AreEqual(new[] { "target" }, log.Calls);
        }

        private readonly struct DeadWorld : IWorld;

        private readonly struct TwiceWorld : IWorld;

        private readonly struct SelfWorld : IWorld;

        private readonly struct TypedWorld : IWorld;

        private readonly struct DefaultContextWorld : IWorld;

        private readonly struct NarrowedWorld : IWorld;

        private readonly struct NoneWorld : IWorld;
    }
}
