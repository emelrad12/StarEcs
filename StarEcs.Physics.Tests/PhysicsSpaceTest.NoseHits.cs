using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Long bodies that hit something with one end, and then turn so fast that their other end comes down within a tick.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class NoseHits
    {
        private const float Mass = 1e4f, DeckTop = 1.5f;

        /// <summary>The inertia of a box of that mass, 18 m long along Y.</summary>
        private static readonly Vector3 Inertia = new(2.7e5f, 1.1e4f, 2.8e5f);

        /// <summary>
        /// The nose stops at the deck and the craft goes on, so it falls over around its nose. The deck is so thin that a craft which is held at its nose alone would
        /// lie on the other side of it before the next tick.
        /// </summary>
        [TestMethod]
        public void StepBodies_LongBodiesHitAThinDeckNoseFirst_StayOnTheirSide()
        {
            using WorldLifetime<DeckWorld> world = Ecs.CreateWorld<DeckWorld>();
            var space = new PhysicsSpace();
            List<Entity<DeckWorld>> craft = SpawnDivers<DeckWorld>(space, friction: 0.4f);

            var hit = new HashSet<Entity>();
            for (int tick = 0; tick < 10; tick++)
            {
                foreach (Contact contact in RunTick<DeckWorld>(space, 0.1)) hit.Add(contact.A);
                for (int index = 0; index < craft.Count; index++) Assert.IsGreaterThan(0.5f, craft[index].Position().Z, $"tick {tick}: craft {index} is above the middle of the deck");
            }

            Assert.IsGreaterThan(craft.Count / 2, hit.Count, "how many hit the deck");
        }

        /// <summary>Game code works out damage from the impulse, so it must hold all of it, also where the craft lay on other points before.</summary>
        [TestMethod]
        public void StepBodies_LongBodiesHitADeckNoseFirst_ReportAllTheImpulseAndGainNoEnergy()
        {
            using WorldLifetime<ImpulseWorld> world = Ecs.CreateWorld<ImpulseWorld>();
            var space = new PhysicsSpace();
            List<Entity<ImpulseWorld>> craft = SpawnDivers<ImpulseWorld>(space, friction: 0);

            for (int tick = 0; tick < 10; tick++)
            {
                (float Speed, float Energy)[] before = [.. craft.Select(body => (body.Linear().Z, EnergyOf(body)))];
                Dictionary<Entity, float> impulses = RunTick<ImpulseWorld>(space, 0.1).ToDictionary(contact => contact.A, contact => -contact.NormalZ * contact.NormalImpulse);
                for (int index = 0; index < craft.Count; index++)
                {
                    float gained = (craft[index].Linear().Z - before[index].Speed) * Mass;
                    Assert.AreEqual(gained, impulses.GetValueOrDefault(craft[index]), 1e-3f * Mass, $"tick {tick}: the impulse on craft {index}");
                    Assert.IsLessThan(before[index].Energy * 1.01f, EnergyOf(craft[index]), $"tick {tick}: the energy of craft {index}");
                }
            }
        }

        /// <summary>Craft that each fly nose first at a deck of their own, at 100 to 400 m/s and at any angle that is not almost flat.</summary>
        private static List<Entity<TWorld>> SpawnDivers<TWorld>(PhysicsSpace space, float friction) where TWorld : struct, IWorld
        {
            var random = new Random(5);
            int deck = space.Shapes.Box(new Vector3(500, 500, DeckTop), friction: friction), shape = space.Shapes.Box(new Vector3(1.5f, 9, 1), friction: friction);
            var craft = new List<Entity<TWorld>>();
            for (int index = 0; index < 200; index++)
            {
                var place = new Vector3D(index * 2000, 0, 0);
                TestBodies.Rock<TWorld>(deck, place);
                float dive = 0.2f + 1.2f * random.NextSingle(), heading = random.NextSingle() * MathF.Tau;
                Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -dive);
                Entity<TWorld> body = TestBodies.Ship<TWorld>(shape, place + new Vector3(0, 0, 15 + 10 * random.NextSingle()),
                    Vector3.Transform(Vector3.UnitY, turn) * (100 + 300 * random.NextSingle()), mass: Mass);
                body.Set(new RotationComponent { X = turn.X, Y = turn.Y, Z = turn.Z, W = turn.W });
                body.Set(new InertiaComponent { X = Inertia.X, Y = Inertia.Y, Z = Inertia.Z });
                craft.Add(body);
            }

            return craft;
        }

        private static float EnergyOf<TWorld>(Entity<TWorld> body) where TWorld : struct, IWorld =>
            0.5f * (Mass * body.Linear().LengthSquared() + Vector3.Dot(Inertia, body.Angular() * body.Angular()));

        private readonly struct DeckWorld : IWorld;

        private readonly struct ImpulseWorld : IWorld;
    }
}
