using System.Globalization;
using System.Numerics;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;
using StarEcs.TestSupport;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Whole ticks of a dense scene with every kind of body and particle: repeatable bit for bit in single-threaded mode, sound in multi-threaded mode, and free of
/// allocation once warm.
/// </summary>
public partial class PhysicsSpaceTest
{
    /// <summary>The tick of the scene tests, in seconds.</summary>
    internal const double SceneSeconds = 0.05;

    /// <summary>Runs <paramref name="body"/> on the owner thread with StarEcs reinitialized single-threaded, and puts StarEcs back as it was in all cases.</summary>
    private static void SingleThreaded(Action body) => PhysicsTestHost.RunOnOwner(() =>
    {
        Ecs.Dispose();
        try
        {
            Ecs.Initialize(PhysicsTestHost.SettingsWithoutCard, SchedulerThreadingMode.SingleThreaded);
            try
            {
                body();
            }
            finally
            {
                Ecs.Dispose();
            }
        }
        finally
        {
            Ecs.Initialize(PhysicsTestHost.Settings);
        }
    });

    [TestClass]
    [DoNotParallelize]
    public class SingleThreadedRuns
    {
        [TestMethod]
        public void Step_SameDenseSceneTwice_GivesBitIdenticalComponentsAndContactLists()
        {
            SceneRecord? first = null, second = null;

            SingleThreaded(() =>
            {
                first = SceneRecord.Run<RepeatWorld>();
                second = SceneRecord.Run<RepeatWorld>();
            });

            Assert.IsGreaterThan(1000, first!.Contacts.Count, "the scene has plenty of contacts to order");
            Assert.IsTrue(first.ContactKinds.SetEquals(["bodies", "interceptors", "particles"]), "contacts of every phase");
            Assert.HasCount(first.Contacts.Count, second!.Contacts);
            for (int index = 0; index < first.Contacts.Count; index++) Assert.AreSequenceEqual(first.Contacts[index], second.Contacts[index], $"contact {index}");
            Assert.AreSequenceEqual(first.State, second.State, "every component of every entity");
        }

        [TestMethod]
        public void StepCalls_SteadySceneAfterWarmUp_AllocateNothing()
        {
            long allocated = -1;

            SingleThreaded(() => allocated = SteadyScene.AllocatedOverTicks<SteadySingleWorld>(warmSchedulerSlotPools: true, countThisThreadOnly: true));

            Assert.AreEqual(0, allocated);
        }

        private readonly struct RepeatWorld : IWorld;

        private readonly struct SteadySingleWorld : IWorld;
    }

    [TestClass]
    [DoNotParallelize]
    public class MultiThreadedRuns
    {
        [TestMethod]
        public void Step_DenseScene_KeepsEveryInvariant()
        {
            using WorldLifetime<InvariantWorld> world = Ecs.CreateWorld<InvariantWorld>();
            var space = new PhysicsSpace();
            var scene = DenseScene<InvariantWorld>.Build(space, seed: 11, particles: 20000);
            Vector3D momentum = scene.IsolatedMomentum();
            double moving = scene.IsolatedMomentumScale();
            List<(Entity A, Entity B, float Depth)> overlapping = [];

            for (int tick = 0; tick < 50; tick++)
            {
                var record = new SceneRecord();
                scene.Tick(record, checkKinds: true);

                // Every pair left overlapping by a tick is found at time zero by the next and pushed apart. New overlaps come only from the documented limit of
                // second legs: a body stopped on its second leg can be run into by a third body, by no more than the closing distance of one tick.
                foreach ((Entity a, Entity b, float _) in overlapping)
                    Assert.Contains(contact => contact.Time == 0 && contact.Depth > 0 && SamePair(contact, a, b), scene.LastBodyContacts, $"tick {tick}: {a} and {b} were left overlapping");
                overlapping = scene.Overlapping();
                float deepest = overlapping.Count == 0 ? 0 : overlapping.Max(pair => pair.Depth);
                Assert.IsLessThanOrEqualTo(2 * scene.FastestBody() * (float)PhysicsSpaceTest.SceneSeconds + 0.1f, deepest, $"tick {tick}: the deepest overlap");
                scene.AssertFinite(tick);
            }

            Vector3D after = scene.IsolatedMomentum();
            Assert.AreEqual(momentum.X, after.X, 1e-4 * moving, "the isolated cluster's momentum along X");
            Assert.AreEqual(momentum.Y, after.Y, 1e-4 * moving, "along Y");
            Assert.AreEqual(momentum.Z, after.Z, 1e-4 * moving, "along Z");
        }

        /// <summary>On a busy computer one thread may write all the contacts before another gets any time, so the scene is repeated until one tick had two writers.</summary>
        [TestMethod]
        public void StepParticles_DenseScene_WritesItsContactsOnSeveralThreads()
        {
            if (Environment.ProcessorCount == 1) Assert.Inconclusive("This machine has only one processor.");

            int mostWriters = 0;
            while (mostWriters < 2)
            {
                using WorldLifetime<WritersWorld> world = Ecs.CreateWorld<WritersWorld>();
                var scene = DenseScene<WritersWorld>.Build(new PhysicsSpace(), seed: 11, particles: 20000);
                for (int tick = 0; tick < 5; tick++)
                {
                    scene.Tick(new SceneRecord(), checkKinds: false);
                    mostWriters = Math.Max(mostWriters, scene.ParticleWriters);
                }
            }
        }

        private static bool SamePair(in Contact contact, Entity a, Entity b) => (contact.A == a && contact.B == b) || (contact.A == b && contact.B == a);

        [TestMethod]
        public void StepCalls_SteadySceneAfterWarmUp_AllocateNothing()
        {
            // Each worker allocates one small object once in its life, without physics too, and tiered compilation a few more, so a round can still allocate
            // after the warm-up. Those costs run out, so some round allocates nothing, unless the step calls themselves allocate.
            Assert.AreEqual(0, SteadyScene.AllocatedOverTicks<SteadyMultiWorld>(warmSchedulerSlotPools: true));
        }

        private readonly struct InvariantWorld : IWorld;

        private readonly struct WritersWorld : IWorld;

        private readonly struct SteadyMultiWorld : IWorld;
    }
}

/// <summary>What a run of a scene produced, as bits: each contact in list order, then every component of every entity.</summary>
file sealed class SceneRecord
{
    public readonly List<long[]> Contacts = [];
    public readonly List<long> State = [];
    public readonly HashSet<string> ContactKinds = [];

    /// <summary>Fifty ticks of the dense scene in a new world, recorded.</summary>
    public static SceneRecord Run<TWorld>() where TWorld : struct, IWorld
    {
        using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
        var space = new PhysicsSpace();
        var scene = DenseScene<TWorld>.Build(space, seed: 7, particles: 5000);
        var record = new SceneRecord();
        for (int tick = 0; tick < 50; tick++) scene.Tick(record);
        record.State.AddRange(scene.State());
        return record;
    }
}

/// <summary>
/// A seeded dense scene: rigid bodies of every shape kind converging on a cloud with immovable rocks in it, an isolated cluster far off, targets drifting with
/// interceptors aimed at them, and a wall of fast particles flying into the cloud. Each tick runs the three step calls, destroying what the interceptors hit
/// and the interceptors themselves between the phases, as a game would.
/// </summary>
file sealed class DenseScene<TWorld> where TWorld : struct, IWorld
{
    private const double Seconds = PhysicsSpaceTest.SceneSeconds;
    internal const uint BodyLayer = 1, TargetLayer = 2, InterceptorLayer = 4, ParticleLayer = 8;

    private readonly PhysicsSpace _space;
    private readonly List<(Entity Entity, Type Archetype)> _spawned = [];
    private readonly Dictionary<Entity, int> _index = [];
    private readonly HashSet<Entity> _bodies = [], _rigid = [], _targets = [], _interceptors = [], _ordinary = [];
    private readonly List<Entity> _isolated = [];
    private readonly List<Entity> _hit = [];

    private DenseScene(PhysicsSpace space) => _space = space;

    public List<Contact> LastBodyContacts { get; private set; } = [];

    /// <summary>
    /// How many threads wrote the most recent particle phase's contacts, at least: each thread fills chunks of its own and ends with one that is not full, so
    /// every buffer short of a full chunk is a thread's last.
    /// </summary>
    public int ParticleWriters { get; private set; }

    /// <summary>The scene, its wall of particles <paramref name="particleDistance"/> metres from the cloud's centre, which they cross at 150 m a tick.</summary>
    public static DenseScene<TWorld> Build(PhysicsSpace space, int seed, int particles, double particleDistance = 300)
    {
        var random = new Random(seed);
        var scene = new DenseScene<TWorld>(space);
        int[] shapes =
        [
            space.Shapes.Sphere(0.8f, restitution: 0.5f, friction: 0.3f),
            space.Shapes.Capsule(Vector3.UnitY, 0.8f, 0.5f, restitution: 0.3f, friction: 0.5f),
            space.Shapes.Box(new Vector3(0.9f, 0.6f, 0.4f), restitution: 0.2f, friction: 0.6f),
            space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 0.6f), Primitive.Box(new Vector3(0, 1, 0), Quaternion.Identity, new Vector3(0.3f)) }, 0.4f, 0.4f)),
            space.Shapes.Hull(TestHulls.Prism(7, 0.7f, 0.5f), restitution: 0.3f, friction: 0.4f),
            space.Shapes.Register(new ShapeDefinition(TestHulls.Tube(walls: 6, lengths: 2, inner: 0.7f, outer: 1, halfLength: 0.6f), 0.3f, 0.4f)),
        ];
        int rock = space.Shapes.Sphere(3);

        for (int index = 0; index < 2000; index++)
        {
            Vector3 at = Inside(random) * 40;
            Vector3 velocity = -Vector3.Normalize(at + new Vector3(1e-3f)) * (5 + 15 * (float)random.NextDouble()) + Inside(random) * 3;
            scene.AddShip(shapes[index % shapes.Length], new Vector3D(at.X, at.Y, at.Z), velocity, random);
        }

        for (int index = 0; index < 40; index++)
        {
            Vector3 at = Inside(random) * 30;
            scene.Add(TestBodies.Rock<TWorld>(rock, new Vector3D(at.X, at.Y, at.Z), BodyLayer, BodyLayer | ParticleLayer), typeof(TestRock), scene._bodies);
        }

        for (int index = 0; index < 200; index++)
        {
            Vector3 at = Inside(random) * 15;
            Vector3 velocity = new Vector3(3, 0, 0) - Vector3.Normalize(at + new Vector3(1e-3f)) * 8;
            scene._isolated.Add(scene.AddShip(shapes[index % shapes.Length], new Vector3D(at.X, at.Y - 3000, at.Z), velocity, random));
        }

        var targets = new List<Vector3>();
        for (int index = 0; index < 300; index++)
        {
            Vector3 at = Inside(random) * 30 + new Vector3(0, 200, 0);
            targets.Add(at);
            Entity target = TestBodies.Bullet<TWorld>(new Vector3D(at.X, at.Y, at.Z), Inside(random) * 5, 0.3f, 0.1, TargetLayer, InterceptorLayer);
            scene.Add(target, typeof(TestBullet), scene._targets);
            scene._ordinary.Add(target);
        }

        for (int index = 0; index < 100; index++)
        {
            Vector3 from = Inside(random) * 10 + new Vector3(0, 120, 0), toward = targets[random.Next(targets.Count)];
            Entity interceptor = TestBodies.Bullet<TWorld>(new Vector3D(from.X, from.Y, from.Z), Vector3.Normalize(toward - from) * 2000, 0.1f, 0.05, InterceptorLayer, TargetLayer,
                interceptor: true);
            scene.Add(interceptor, typeof(TestBullet), scene._interceptors);
        }

        for (int index = 0; index < particles; index++)
        {
            var at = new Vector3D(-particleDistance - 50 * random.NextDouble(), (random.NextDouble() - 0.5) * 80, (random.NextDouble() - 0.5) * 80);
            Entity particle = TestBodies.Bullet<TWorld>(at, new Vector3(3000, 0, 0), 0.05f, 0.01, ParticleLayer, BodyLayer, restitution: 0.5f);
            scene.Add(particle, typeof(TestBullet), scene._ordinary);
        }

        return scene;
    }

    private Entity AddShip(int shape, Vector3D at, Vector3 velocity, Random random)
    {
        Entity<TWorld, TestShip> ship = TestBodies.Ship<TWorld>(shape, at, velocity, 1 + 4 * random.NextDouble(), BodyLayer, BodyLayer | ParticleLayer);
        Quaternion turn = Quaternion.Normalize(new Quaternion(Inside(random), 1));
        ship.Set(new RotationComponent { X = turn.X, Y = turn.Y, Z = turn.Z, W = turn.W });
        ship.Set(new AngularVelocityComponent { X = Inside(random).X, Y = Inside(random).Y, Z = Inside(random).Z });
        Add(ship, typeof(TestShip), _bodies);
        _rigid.Add(ship);
        return ship;
    }

    private void Add(Entity entity, Type archetype, HashSet<Entity> kind)
    {
        _index.Add(entity, _spawned.Count);
        _spawned.Add((entity, archetype));
        kind.Add(entity);
    }

    /// <summary>One tick: the three step calls, recording each call's contacts, with what the interceptors hit destroyed between the phases.</summary>
    public void Tick(SceneRecord record, bool checkKinds = false)
    {
        _space.StepBodies<TWorld>(Seconds);
        LastBodyContacts = _space.Contacts.All();
        Record(record, "bodies", LastBodyContacts, checkKinds, _bodies, _bodies);

        _space.StepInterceptors<TWorld>();
        List<Contact> intercepted = _space.Contacts.All();
        Record(record, "interceptors", intercepted, checkKinds, _interceptors, [.. _bodies, .. _targets]);
        _hit.Clear();
        foreach (Contact contact in intercepted)
        {
            if (_targets.Contains(contact.B)) _hit.Add(contact.B);
            _hit.Add(contact.A);
        }

        foreach (Entity entity in _hit)
            if (entity.IsAlive)
                Ecs.Destroy(entity);

        _space.StepParticles<TWorld>();
        ParticleWriters = 0;
        for (int buffer = 0; buffer < _space.Contacts.BufferCount; buffer++)
            if (_space.Contacts.GetBuffer(buffer).Length < ThreadChunks<ContactBuffer>.ChunkSize)
                ParticleWriters++;
        Record(record, "particles", _space.Contacts.All(), checkKinds, _ordinary, _bodies);
    }

    private void Record(SceneRecord record, string phase, List<Contact> contacts, bool checkKinds, HashSet<Entity> kindsA, HashSet<Entity> kindsB)
    {
        if (contacts.Count > 0) record.ContactKinds.Add(phase);
        foreach (Contact contact in contacts)
        {
            if (checkKinds)
            {
                Assert.IsTrue(contact.A.IsAlive && contact.B.IsAlive, $"{phase}: a contact of an entity no longer alive");
                Assert.IsTrue(kindsA.Contains(contact.A) && kindsB.Contains(contact.B), $"{phase}: a contact between {contact.A} and {contact.B}");
                Assert.IsTrue(float.IsFinite(contact.Time) && float.IsFinite(contact.Depth) && float.IsFinite(contact.NormalImpulse), $"{phase}: a contact with a value not finite");
            }

            record.Contacts.Add(Bits(contact));
        }
    }

    /// <summary>Every component of every entity spawned, alive or not, as bits.</summary>
    public IEnumerable<long> State()
    {
        foreach ((Entity entity, Type archetype) in _spawned)
        {
            yield return entity.IsAlive ? 1 : 0;
            if (!entity.IsAlive) continue;
            foreach (Type component in Ecs.GetComponents(archetype))
                foreach (long bits in FieldBits(ReadMethod.MakeGenericMethod(component).Invoke(entity, null)!))
                    yield return bits;
        }
    }

    /// <summary>The rigid and immovable pairs that overlap by more than the touching tolerance, with how deep, found by sorting along X.</summary>
    public List<(Entity A, Entity B, float Depth)> Overlapping()
    {
        ShapeTable table = _space.Table;
        var entries = new List<(Entity Entity, Vector3D At, Quaternion Turn, int Shape, float Bound)>();
        foreach (Entity body in _bodies)
        {
            PositionComponent position = body.Read<PositionComponent>();
            RotationComponent rotation = body.Read<RotationComponent>();
            int shape = body.Read<ShapeComponent>().Id;
            entries.Add((body, new Vector3D(position.X, position.Y, position.Z), new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W), shape, table.Shapes[shape].BoundRadius));
        }

        entries.Sort((left, right) => left.At.X.CompareTo(right.At.X));
        var overlapping = new List<(Entity, Entity, float)>();
        for (int first = 0; first < entries.Count; first++)
        for (int second = first + 1; second < entries.Count && entries[second].At.X - entries[first].At.X <= entries[first].Bound + 4; second++)
        {
            var (a, b) = (entries[first], entries[second]);
            if (!_rigid.Contains(a.Entity) && !_rigid.Contains(b.Entity)) continue;
            Vector3 offset = b.At - a.At;
            if (offset.Length() > a.Bound + b.Bound) continue;
            if (ShapeMath.SweepShapes(table, table.Shapes[a.Shape], a.Turn, table.Shapes[b.Shape], b.Turn, offset, Vector3.Zero, out SweepHit hit) && hit.Depth > 0)
                overlapping.Add((a.Entity, b.Entity, hit.Depth));
        }

        return overlapping;
    }

    /// <summary>Where everything is and how it moves, to put the scene back as it was.</summary>
    public (PositionComponent, RotationComponent, LinearVelocityComponent, AngularVelocityComponent)[] Capture() =>
    [
        .. _spawned.Select(spawned => (spawned.Entity.Read<PositionComponent>(), _rigid.Contains(spawned.Entity) ? spawned.Entity.Read<RotationComponent>() : default,
            spawned.Archetype == typeof(TestRock) ? default : spawned.Entity.Read<LinearVelocityComponent>(),
            _rigid.Contains(spawned.Entity) ? spawned.Entity.Read<AngularVelocityComponent>() : default)),
    ];

    /// <summary>Puts the scene back as <see cref="Capture"/> found it, allocating nothing.</summary>
    public void Restore((PositionComponent, RotationComponent, LinearVelocityComponent, AngularVelocityComponent)[] captured)
    {
        for (int index = 0; index < captured.Length; index++)
        {
            Entity entity = _spawned[index].Entity;
            (PositionComponent position, RotationComponent rotation, LinearVelocityComponent linear, AngularVelocityComponent angular) = captured[index];
            if (_spawned[index].Archetype == typeof(TestRock)) continue;
            entity.Set(position);
            entity.Set(linear);
            if (_spawned[index].Archetype != typeof(TestShip)) continue;
            entity.Set(rotation);
            entity.Set(angular);
        }
    }

    public float FastestBody() => _rigid.Max(body => body.Read<LinearVelocityComponent>() is var v ? new Vector3(v.X, v.Y, v.Z).Length() : 0);

    public Vector3D IsolatedMomentum()
    {
        (double x, double y, double z) = (0, 0, 0);
        foreach (Entity body in _isolated)
        {
            double mass = body.Read<MassComponent>().Kilograms;
            LinearVelocityComponent v = body.Read<LinearVelocityComponent>();
            (x, y, z) = (x + mass * v.X, y + mass * v.Y, z + mass * v.Z);
        }

        return new Vector3D(x, y, z);
    }

    /// <summary>The sum of the isolated bodies' momentum magnitudes: the scale against which a change in their total is measured.</summary>
    public double IsolatedMomentumScale() =>
        _isolated.Sum(body => body.Read<MassComponent>().Kilograms * (body.Read<LinearVelocityComponent>() is var v ? new Vector3(v.X, v.Y, v.Z).Length() : 0));

    public void AssertFinite(int tick)
    {
        foreach ((Entity entity, Type archetype) in _spawned)
        {
            if (!entity.IsAlive || archetype == typeof(TestRock)) continue;
            PositionComponent position = entity.Read<PositionComponent>();
            LinearVelocityComponent velocity = entity.Read<LinearVelocityComponent>();
            Assert.IsTrue(double.IsFinite(position.X + position.Y + position.Z) && float.IsFinite(velocity.X + velocity.Y + velocity.Z), $"tick {tick}: {entity}");
            if (!_rigid.Contains(entity)) continue;
            RotationComponent rotation = entity.Read<RotationComponent>();
            AngularVelocityComponent spin = entity.Read<AngularVelocityComponent>();
            Assert.IsTrue(float.IsFinite(rotation.X + rotation.Y + rotation.Z + rotation.W + spin.X + spin.Y + spin.Z), $"tick {tick}: {entity} turns");
        }
    }

    private static readonly MethodInfo ReadMethod = typeof(Entity).GetMethod(nameof(Entity.Read))!;

    /// <summary>The bits of a contact's fields, with each entity as the order it was spawned in, so runs in different worlds compare.</summary>
    private long[] Bits(in Contact contact)
    {
        var bits = new List<long> { _index[contact.A], _index[contact.B] };
        foreach (FieldInfo field in typeof(Contact).GetFields())
            if (field.FieldType != typeof(Entity))
                bits.AddRange(FieldBits(field.GetValue(contact)!));
        return [.. bits];
    }

    private static IEnumerable<long> FieldBits(object value)
    {
        switch (value)
        {
            case float single:
                yield return BitConverter.SingleToInt32Bits(single);
                break;
            case double number:
                yield return BitConverter.DoubleToInt64Bits(number);
                break;
            case int or uint or long or ulong or bool:
                yield return Convert.ToInt64(value, CultureInfo.InvariantCulture);
                break;
            default:
                foreach (FieldInfo field in value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    foreach (long bits in FieldBits(field.GetValue(value)!))
                        yield return bits;
                break;
        }
    }

    private static Vector3 Inside(Random random)
    {
        while (true)
        {
            var point = new Vector3((float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1));
            if (point.LengthSquared() <= 1) return point;
        }
    }
}

/// <summary>
/// The dense scene put back where it started before every tick, so every tick does the same work and meets as many contacts of every kind as the warm-up did:
/// anything allocated after the warm-up is allocated by the step calls.
/// </summary>
file static class SteadyScene
{
    /// <summary>The slots StarEcs.Scheduling keeps per job type (<c>SlotPool&lt;T&gt;.Capacity</c>), and how many it creates at once.</summary>
    private const int SchedulerSlotsPerPool = 4096, SchedulerSlotBlock = 256;

    /// <summary>
    /// The bytes 20 ticks of a steady dense scene allocate after warm-up. With <paramref name="countThisThreadOnly"/>, only this thread's allocations count:
    /// right for a single-threaded scheduler, which runs every job on the calling thread, and immune to the test host's own threads, which allocate while
    /// they report earlier tests. Otherwise every thread in the process counts. Costs paid once do not count, but anything a tick always allocates does.
    /// </summary>
    public static long AllocatedOverTicks<TWorld>(bool warmSchedulerSlotPools = false, bool countThisThreadOnly = false) where TWorld : struct, IWorld
    {
        if (warmSchedulerSlotPools) WarmSchedulerSlotPools<TWorld>(countThisThreadOnly);
        using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
        var space = new PhysicsSpace();
        var scene = DenseScene<TWorld>.Build(space, seed: 3, particles: 2000, particleDistance: 90);
        var start = scene.Capture();
        var counts = new int[3];

        for (int tick = 0; tick < 5; tick++) Tick(space, scene, start, counts);
        Assert.IsTrue(counts.All(count => count > 0), $"contacts of every kind: {string.Join(", ", counts)}");
        return Allocations.LeastOf(() =>
        {
            for (int tick = 0; tick < 20; tick++) Tick(space, scene, start, counts);
        }, read: () => Allocated(countThisThreadOnly));
    }

    /// <summary>
    /// Warms StarEcs.Scheduling, not the physics. On a multi-threaded scheduler every scheduled job rents a slot from a pool of 4,096 for its job type, and a
    /// record from one more such pool. A pool hands its free slots out first in, first out, and creates each block of 256 the first time it reaches one, so
    /// until all 4,096 have been rented once, every 256 rents of a job type allocate a block. The physics job types are generic over the world, so only
    /// ticks in this world type rent from their pools; a world with one body of each kind, and one that leans on another so there is a pile to solve, runs
    /// every job the dense scene runs, at a fraction of the cost.
    /// Every tick rents each of those job types at least once, so a round of 256 ticks that allocates nothing means every pool the tick uses has all its
    /// blocks. At most 4,096 / 256 rounds can allocate a block; as many again leave room for what each worker allocates once in its life.
    /// </summary>
    private static void WarmSchedulerSlotPools<TWorld>(bool countThisThreadOnly) where TWorld : struct, IWorld
    {
        const uint bodies = DenseScene<TWorld>.BodyLayer, targets = DenseScene<TWorld>.TargetLayer, interceptors = DenseScene<TWorld>.InterceptorLayer;
        const uint particles = DenseScene<TWorld>.ParticleLayer;
        const int maxRounds = 2 * SchedulerSlotsPerPool / SchedulerSlotBlock;
        using WorldLifetime<TWorld> world = Ecs.CreateWorld<TWorld>();
        var space = new PhysicsSpace();
        int shape = space.Shapes.Sphere(1);
        TestBodies.Ship<TWorld>(shape, new Vector3D(0, 0, 0), layers: bodies, mask: bodies | particles);
        TestBodies.Rock<TWorld>(shape, new Vector3D(100, 0, 0), bodies, bodies | particles);
        Entity<TWorld> leaning = TestBodies.Ship<TWorld>(shape, new Vector3D(98, 0, 0), layers: bodies, mask: bodies | particles);
        TestBodies.Bullet<TWorld>(new Vector3D(0, 200, 0), radius: 0.3f, layers: targets, mask: interceptors);
        TestBodies.Bullet<TWorld>(new Vector3D(0, -200, 0), radius: 0.1f, layers: interceptors, mask: targets, interceptor: true);
        TestBodies.Bullet<TWorld>(new Vector3D(-300, 0, 0), radius: 0.05f, layers: particles, mask: bodies);

        for (int round = 1; ; round++)
        {
            long before = Allocated(countThisThreadOnly);
            for (int tick = 0; tick < SchedulerSlotBlock; tick++)
            {
                leaning.Set(new WrenchComponent { ForceX = 1 });
                space.StepBodies<TWorld>(PhysicsSpaceTest.SceneSeconds);
                if (space.Contacts.Count == 0) Assert.Fail("The body that leans on the rock left it, so there was no pile to solve.");
                space.StepInterceptors<TWorld>();
                space.StepParticles<TWorld>();
            }

            long allocated = Allocated(countThisThreadOnly) - before;
            if (allocated == 0) return;
            if (round == maxRounds) Assert.Fail($"The scheduler's slot pools still allocated {allocated} bytes in round {round} of {SchedulerSlotBlock} ticks.");
        }
    }

    private static long Allocated(bool thisThreadOnly) => thisThreadOnly ? GC.GetAllocatedBytesForCurrentThread() : GC.GetTotalAllocatedBytes(precise: true);

    private static void Tick<TWorld>(PhysicsSpace space, DenseScene<TWorld> scene, (PositionComponent, RotationComponent, LinearVelocityComponent, AngularVelocityComponent)[] start,
        int[] counts) where TWorld : struct, IWorld
    {
        scene.Restore(start);
        space.StepBodies<TWorld>(PhysicsSpaceTest.SceneSeconds);
        counts[0] += space.Contacts.Count;
        space.StepInterceptors<TWorld>();
        counts[1] += space.Contacts.Count;
        space.StepParticles<TWorld>();
        counts[2] += space.Contacts.Count;
    }
}
