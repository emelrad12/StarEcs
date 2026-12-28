using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string MaybeDeadEntityDiagnostic = "SECS029";

    /// <summary>
    /// An entity's components and tags are used only where its handle provably names a living entity: a promise of the code that handed it over, or a check
    /// that nothing has undone since. Each body has a living <c>other</c> and <c>ship</c>, a component <c>link</c> with handles of every kind, a <c>list</c> of
    /// unknown handles, a <c>crew</c> of living ones and <c>pads</c> that may be empty.
    /// </summary>
    [TestClass]
    public class Liveness
    {
        [TestMethod]
        [DataRow("other.Get<Position>().X = 1;", DisplayName = "a parameter")]
        [DataRow("ship.SetTag<Docked>(); ship.Set(new Position()); _ = Body.Of(ship).Mass;", DisplayName = "a typed parameter")]
        [DataRow("link.Owner.Get<Position>().X = 1;", DisplayName = "a field that promises it")]
        [DataRow("if (link.Target.IsAlive) link.Target.Get<Position>().X = 1;", DisplayName = "after a check")]
        [DataRow("if (!link.Target.IsAlive) return; link.Target.Set(new Position());", DisplayName = "after an early return")]
        [DataRow("if (!link.Target.IsAlive) throw new InvalidOperationException(); link.Target.Set(new Position());", DisplayName = "after a throw")]
        [DataRow("var target = link.Target; if (target.IsAlive && target.HasTag<Docked>()) target.ClearTag<Docked>();", DisplayName = "after a check in the same condition")]
        [DataRow("if (!link.Target.IsAlive || link.Target.HasTag<Docked>()) return; link.Target.SetTag<Docked>();", DisplayName = "after a check that leaves")]
        [DataRow("_ = link.Target.IsAlive ? link.Target.Read<Position>().X : 0;", DisplayName = "in a conditional expression")]
        [DataRow("if (link.Target is { IsAlive: true } target) target.Get<Position>().X = 1;", DisplayName = "matched by a pattern")]
        [DataRow("if (link is { Target.IsAlive: true }) link.Target.Get<Position>().X = 1;", DisplayName = "matched by a nested pattern")]
        [DataRow("if (link is not { Target.IsAlive: true } kept) return; kept.Target.Get<Position>().X = 1;", DisplayName = "matched into a copy")]
        [DataRow("while (link.Target.IsAlive) link.Target.Get<Position>().X = 1;", DisplayName = "in a loop that checks")]
        [DataRow("if (!link.Pad.IsNone) link.Pad.Get<Position>().X = 1;", DisplayName = "not none")]
        [DataRow("var pad = link.Pad; if (pad == default) return; pad.Get<Position>().X = 1;", DisplayName = "not the default")]
        [DataRow("foreach (var one in list) if (one.IsAlive) one.Get<Position>().X = 1;", DisplayName = "an element that was checked")]
        [DataRow("foreach (var one in crew) one.Get<Position>().X = 1;", DisplayName = "an element of living ones")]
        [DataRow("for (var i = 0; i < crew.Length; i++) crew[i].Get<Position>().X = 1;", DisplayName = "an indexed living one")]
        [DataRow("foreach (var one in pads) { if (one.IsNone) continue; one.Get<Position>().X = 1; }", DisplayName = "a place that is not empty")]
        [DataRow("foreach (var one in list.Where(one => one.IsAlive).ToArray()) one.Get<Position>().X = 1;", DisplayName = "filtered")]
        [DataRow("foreach (var one in pads.Where(one => !one.IsNone && one.HasTag<Docked>())) one.Get<Position>().X = 1;", DisplayName = "filtered by more than liveness")]
        [DataRow("var first = crew.OrderBy(one => one.Get<Position>().X).First(); first.Get<Position>().X = 1;", DisplayName = "picked by a query expression")]
        [DataRow("var owners = crew.Select(one => one.Read<Link>().Owner).ToList(); owners[0].Get<Position>().X = 1;", DisplayName = "selected")]
        [DataRow("crew.ToList().ForEach(one => one.SetTag<Docked>());", DisplayName = "in a lambda over living ones")]
        [DataRow("Entity<MainWorld>[] both = [.. crew, other]; both[0].Get<Position>().X = 1;", DisplayName = "collected")]
        [DataRow("var both = new List<Entity<MainWorld>>(crew); both.Add(other); both[0].Get<Position>().X = 1;", DisplayName = "added")]
        [DataRow("var byName = new Dictionary<string, Entity<MainWorld>> { [\"a\"] = other }; if (byName.TryGetValue(\"a\", out var one)) one.Get<Position>().X = 1;", DisplayName = "found in a dictionary")]
        [DataRow("var both = new Entity<MainWorld>[2]; for (var i = 0; i < 2; i++) both[i] = other; both[0].Get<Position>().X = 1;", DisplayName = "in a new array that was filled")]
        [DataRow("var both = new[] { other }; Array.Resize(ref both, 2); both[0].Get<Position>().X = 1;", DisplayName = "in an array that grew")]
        [DataRow("var pair = (Ship: other, Count: 1); pair.Ship.Get<Position>().X = 1;", DisplayName = "in a tuple")]
        [DataRow("var pairs = crew.Select(one => (one, 1)).ToArray(); foreach (var (one, count) in pairs) one.Get<Position>().X = count;", DisplayName = "deconstructed")]
        [DataRow("Entity<MainWorld>? maybe = flag ? other : null; if (maybe is { } some) some.Get<Position>().X = 1;", DisplayName = "nullable")]
        [DataRow("Entity<MainWorld>? maybe = null; if (flag) maybe = other; maybe?.SetTag<Docked>();", DisplayName = "through a conditional access")]
        [DataRow("Ecs.Spawn<MainWorld, Ship>().Commit().Get<Position>().X = 1;", DisplayName = "just spawned")]
        [DataRow("var open = Ecs.Spawn<MainWorld, Ship>(); var future = open.Entity; future.Get<Position>().X = 1; open.Commit();", DisplayName = "about to be spawned")]
        [DataRow("other.As<Ship>().Get<Position>().X = 1;", DisplayName = "narrowed")]
        [DataRow("if (other.TryAs(out Entity<MainWorld, Ship> typed)) typed.Get<Position>().X = 1;", DisplayName = "narrowed if it fits")]
        [DataRow("if (link.Target.IsAlive && link.Target.TryAs(out Entity<MainWorld, Ship> typed)) typed.Get<Position>().X = 1;", DisplayName = "narrowed after a check")]
        [DataRow("Entity plain = other; plain.As<MainWorld>().Get<Position>().X = 1;", DisplayName = "widened")]
        [DataRow("Use(other); Use(ship); UseAny(ship);", DisplayName = "passed on")]
        [DataRow("Check(link.Target);", DisplayName = "passed to a method that checks")]
        [DataRow("Find().Get<Position>().X = 1;", DisplayName = "returned")]
        [DataRow("if (TryFind(out var found)) found.Get<Position>().X = 1;", DisplayName = "found")]
        [DataRow("if (!TryFind(out var found)) return; found.Get<Position>().X = 1;", DisplayName = "found or left")]
        [DataRow("if (link.Target.IsAlive) Ecs.Destroy(link.Target);", DisplayName = "destroyed after a check")]
        [DataRow("Ecs.Destroy(other); if (ship.IsAlive) ship.SetTag<Docked>();", DisplayName = "checked again after a destroy")]
        [DataRow("Ecs.Destroy(other); link.Owner.SetTag<Docked>();", DisplayName = "promised after a destroy")]
        [DataRow("_ = link.Target.Has<Position>() || link.Target.ArchetypeHasTag<Docked>() || link.Target == other || list.Contains(link.Target);", DisplayName = "asked about only")]
        [DataRow("Inner(); void Inner() => other.Get<Position>().X = 1;", DisplayName = "captured by a local function")]
        [DataRow("var target = link.Target; if (!target.IsAlive) return; Inner(target); void Inner(Entity<MainWorld> one) => one.Get<Position>().X = target.Get<Position>().X;", DisplayName = "captured after a check")]
        [DataRow("Action<Entity<MainWorld>> use = one => one.SetTag<Docked>(); use(other);", DisplayName = "in a delegate")]
        [DataRow("try { Action<Entity<MainWorld>> use = one => one.SetTag<Docked>(); use(other); } finally { other.SetTag<Docked>(); }", DisplayName = "in a delegate made in a try block")]
        [DataRow("var target = link.Target; if (!target.IsAlive) return; crew.ToList().ForEach(one => target.Get<Position>().X = 1);", DisplayName = "used in a lambda that runs at once")]
        [DataRow("var found = new List<Entity<MainWorld>>(); crew.ToList().ForEach(one => found.Add(one)); found[0].SetTag<Docked>();", DisplayName = "added by a lambda")]
        [DataRow("var found = new List<Entity<MainWorld>> { other }; Count(found); found[0].SetTag<Docked>();", DisplayName = "in a list that another method only reads")]
        [DataRow("var found = new List<Entity<MainWorld>> { other }; Fill(found); found[0].SetTag<Docked>();", DisplayName = "in a list that another method keeps living")]
        [DataRow("Entity<MainWorld>[] sorted = [.. crew]; Array.Sort(sorted, (a, b) => a.Read<Position>().X.CompareTo(b.Read<Position>().X)); sorted[0].SetTag<Docked>();", DisplayName = "sorted")]
        [DataRow("var made = new Link { Owner = other, Target = other, Pad = other }; made.Target.SetTag<Docked>(); Entity<MainWorld>[] all = [made.Target];", DisplayName = "initialized")]
        [DataRow("Func<Entity<MainWorld>> find = () => other.IsAlive ? other : throw new InvalidOperationException(); find().SetTag<Docked>();", DisplayName = "returned by a lambda that checks")]
        [DataRow("var next = link.Target; next = other; next.Get<Position>().X = 1;", DisplayName = "overwritten by a living one")]
        [DataRow("var copy = link; if (copy.Target.IsAlive) { var again = copy; again.Target.Get<Position>().X = 1; }", DisplayName = "checked before its holder was copied")]
        public void Analyze_ProvenEntity_ReportsNothing(string body)
        {
            var result = RunBody(body);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("link.Target.Get<Position>().X = 1;", "link.Target", DisplayName = "a field")]
        [DataRow("var target = link.Target; target.Set(new Position());", "target", DisplayName = "a copy of a field")]
        [DataRow("_ = link.Target.Read<Position>();", "link.Target", DisplayName = "read")]
        [DataRow("_ = link.Target.HasTag<Docked>();", "link.Target", DisplayName = "a tag")]
        [DataRow("Body.Of(link.Target).Mass = 1;", "link.Target", DisplayName = "columns")]
        [DataRow("if (link.Target.IsAlive) { } link.Target.ClearTag<Docked>();", "link.Target", DisplayName = "after a check that decides nothing")]
        [DataRow("if (!link.Target.IsAlive) link.Target.Get<Position>().X = 1;", "link.Target", DisplayName = "known to be dead")]
        [DataRow("if (flag) { if (!link.Target.IsAlive) return; } link.Target.Get<Position>().X = 1;", "link.Target", DisplayName = "checked on one path")]
        [DataRow("if (flag || link.Target.IsAlive) link.Target.Get<Position>().X = 1;", "link.Target", DisplayName = "checked in a condition that can skip it")]
        [DataRow("link.Pad.Get<Position>().X = 1;", "link.Pad", DisplayName = "possibly none")]
        [DataRow("var none = default(Entity<MainWorld>); none.Get<Position>().X = 1;", "none", DisplayName = "none")]
        [DataRow("foreach (var one in list) one.Get<Position>().X = 1;", "one", DisplayName = "an element")]
        [DataRow("list[0].Get<Position>().X = 1;", "list[0]", DisplayName = "an indexed element")]
        [DataRow("foreach (var one in pads) one.Get<Position>().X = 1;", "one", DisplayName = "a place that may be empty")]
        [DataRow("_ = list.Count(one => one.HasTag<Docked>());", "one", DisplayName = "in a lambda")]
        [DataRow("_ = list.Where(IsDocked).ToArray();", "IsDocked", DisplayName = "in a method group")]
        [DataRow("var best = list.First(); best.Get<Position>().X = 1;", "best", DisplayName = "picked by a query expression")]
        [DataRow("var best = crew.FirstOrDefault(); best.Get<Position>().X = 1;", "best", DisplayName = "possibly not found")]
        [DataRow("var targets = crew.Select(one => one.Read<Link>().Target).ToList(); targets[0].Get<Position>().X = 1;", "targets[0]", DisplayName = "selected")]
        [DataRow("Entity<MainWorld>[] both = [.. crew, link.Target]; both[0].Get<Position>().X = 1;", "both[0]", DisplayName = "collected")]
        [DataRow("var both = new List<Entity<MainWorld>>(crew); both.Add(link.Target); both[0].Get<Position>().X = 1;", "both[0]", DisplayName = "added")]
        [DataRow("var both = new Entity<MainWorld>[2]; both[0] = link.Target; both[0].Get<Position>().X = 1;", "both[0]", DisplayName = "put into a new array")]
        [DataRow("var both = new[] { other }; both[0] = default; both[0].Get<Position>().X = 1;", "both[0]", DisplayName = "none put into an array")]
        [DataRow("Func<Entity<MainWorld>> find = () => default; find().Get<Position>().X = 1;", "find()", DisplayName = "returned by a delegate")]
        [DataRow("var pair = (Ship: link.Target, Count: 1); pair.Ship.Get<Position>().X = 1;", "pair.Ship", DisplayName = "in a tuple")]
        [DataRow("Ecs.Destroy(ship); other.Get<Position>().X = 1;", "other", DisplayName = "after a destroy")]
        [DataRow("if (link.Target.IsAlive) { Ecs.Replay<MainWorld>(); link.Target.Get<Position>().X = 1; }", "link.Target", DisplayName = "after a replay")]
        [DataRow("Clear(); other.Get<Position>().X = 1;", "other", DisplayName = "after a method that destroys")]
        [DataRow("ClearAll(); other.Get<Position>().X = 1;", "other", DisplayName = "after a method that calls one that destroys")]
        [DataRow("for (var i = 0; i < 3; i++) { other.SetTag<Docked>(); Ecs.Replay<MainWorld>(); }", "other", DisplayName = "in the next round of a loop")]
        [DataRow("try { Ecs.Replay<MainWorld>(); } finally { other.SetTag<Docked>(); }", "other", DisplayName = "in a finally block after a replay")]
        [DataRow("try { Ecs.Replay<MainWorld>(); } catch (Exception) { other.SetTag<Docked>(); }", "other", DisplayName = "in a catch block after a replay")]
        [DataRow("var found = new List<Entity<MainWorld>>(); foreach (var one in list) found.Add(one); found[0].SetTag<Docked>();", "found[0]", DisplayName = "added in a loop")]
        [DataRow("var found = new List<Entity<MainWorld>>(); list.ToList().ForEach(one => found.Add(one)); found[0].SetTag<Docked>();", "found[0]", DisplayName = "added by a lambda")]
        [DataRow("var found = new List<Entity<MainWorld>>(); Find(); found[0].SetTag<Docked>(); void Find() => found.Add(list[0]);", "found[0]", DisplayName = "added by a local function")]
        [DataRow("var found = new List<Entity<MainWorld>>(); Collect(found); found[0].SetTag<Docked>();", "found[0]", DisplayName = "added by another method")]
        [DataRow("var found = new Entity<MainWorld>[4]; Seat(found); found[0].SetTag<Docked>();", "found[0]", DisplayName = "in an array that another method leaves gaps in")]
        [DataRow("crew.ToList().ForEach(one => { other.SetTag<Docked>(); Ecs.Replay<MainWorld>(); });", "other", DisplayName = "in the next run of a lambda that destroys")]
        [DataRow("var next = other; crew.ToList().ForEach(one => next = list[0]); next.SetTag<Docked>();", "next", DisplayName = "overwritten by a lambda")]
        [DataRow("var next = other; Swap(); next.SetTag<Docked>(); void Swap() => next = list[0];", "next", DisplayName = "overwritten by a local function")]
        [DataRow("var later = new List<Action>(); later.Add(() => other.SetTag<Docked>());", "other", DisplayName = "captured by a lambda put into a list")]
        [DataRow("_ = new Lazy<bool>(() => other.HasTag<Docked>());", "other", DisplayName = "captured by a lambda given to a new object")]
        [DataRow("if (link.Target.TryAs(out Entity<MainWorld, Ship> typed)) typed.Get<Position>().X = 1;", "typed", DisplayName = "narrowed if it fits")]
        [DataRow("if (link.Pad.TryAs(out Entity<MainWorld, Ship> typed)) typed.Get<Position>().X = 1;", "typed", DisplayName = "none narrowed")]
        [DataRow("link.Target.As<Ship>().Get<Position>().X = 1;", "link.Target.As<Ship>()", DisplayName = "narrowed")]
        [DataRow("Use(link.Target);", "link.Target", DisplayName = "passed on")]
        [DataRow("UseAny(link.Target);", "link.Target", DisplayName = "passed to a generic helper")]
        [DataRow("Ecs.Destroy(link.Target);", "link.Target", DisplayName = "destroyed")]
        [DataRow("Ecs.DestroyBuffered(link.Target);", "link.Target", DisplayName = "destroyed later")]
        [DataRow("Action<Entity<MainWorld>> use = one => one.SetTag<Docked>(); use(link.Target);", "link.Target", DisplayName = "passed to a delegate")]
        [DataRow("var next = other; for (var i = 0; i < 3; i++) { next.Get<Position>().X = 1; next = link.Target; }", "next", DisplayName = "overwritten in a loop")]
        [DataRow("TryFind(out var found); found.Get<Position>().X = 1;", "found", DisplayName = "without asking whether it was found")]
        [DataRow("if (!TryFind(out var found)) found.Get<Position>().X = 1;", "found", DisplayName = "not found")]
        [DataRow("FindAny().Get<Position>().X = 1;", "FindAny()", DisplayName = "returned without a promise")]
        [DataRow("Entity<MainWorld> one = link.Target; Inner(); void Inner() => one.Get<Position>().X = 1;", "one", DisplayName = "captured by a local function")]
        [DataRow("Action later = () => other.SetTag<Docked>(); later();", "other", DisplayName = "captured by a stored lambda")]
        [DataRow("link.Owner = link.Target;", "link.Target", DisplayName = "stored where a living one is promised")]
        [DataRow("link.Owner = default;", "default", DisplayName = "none stored where a living one is promised")]
        [DataRow("link = new Link { Owner = link.Target };", "link.Target", DisplayName = "initializing what promises a living one")]
        public void Analyze_EntityThatMayBeDead_ReportsItOnce(string body, string handle)
        {
            var result = RunBody(body);

            GeneratorAssert.NoCompilationErrors(result);
            var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
            Assert.AreEqual(MaybeDeadEntityDiagnostic, diagnostic.Id);
            Assert.StartsWith("'" + handle + "'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("public Entity<MainWorld> Find(in Link link) => link.Owner;", DisplayName = "a returned handle that is promised")]
        [DataRow("[return: MaybeDead] public Entity<MainWorld> Find(in Link link) => link.Target;", DisplayName = "a returned handle without a promise")]
        [DataRow("[return: Alive] public Entity<MainWorld> Find(in Link link) => link.Target;", DisplayName = "a returned handle by the author's word")]
        [DataRow("private readonly record struct Berth([Alive] Entity<MainWorld> Craft, int Pad); private static void Run(Berth berth) => berth.Craft.SetTag<Docked>();", DisplayName = "a record's parameter")]
        [DataRow("private abstract class Finder { [return: MaybeDead] public abstract Entity<MainWorld> Find(); } private sealed class Nobody : Finder { public override Entity<MainWorld> Find() => default; }", DisplayName = "an override of a method that promises nothing")]
        [DataRow("public Entity<MainWorld>? Find(in Link link) => link.Target.IsAlive ? link.Target : null;", DisplayName = "a returned nullable")]
        [DataRow("public bool TryFind(in Link link, out Entity<MainWorld> found) { found = link.Target; return found.IsAlive; }", DisplayName = "found when it is alive")]
        [DataRow("public bool TryFind(in Link link, out Entity<MainWorld> found) { found = default; if (!link.Target.IsAlive) return false; found = link.Target; return true; }", DisplayName = "found after a check")]
        [DataRow("public bool TryFind(in Link link, [Alive] out Entity<MainWorld> found) { found = link.Target; return true; }", DisplayName = "found by the author's word")]
        [DataRow("private static bool TryFind([Alive] out Link found) { found = default; return false; } public void Run() { if (TryFind(out var found)) found.Target.SetTag<Docked>(); }", DisplayName = "in what is found")]
        [DataRow("public bool TryFind(in Link link, out Entity<MainWorld, Ship> found) => link.Owner.TryAs(out found);", DisplayName = "found by another method")]
        [DataRow("[Alive] private readonly Entity<MainWorld> _ship = Ecs.Spawn<MainWorld, Ship>().Commit(); public void Run() => _ship.SetTag<Docked>();", DisplayName = "a field of a class")]
        [DataRow("[Alive] public Entity<MainWorld> Ship { get; set; } public void Run(Entity<MainWorld> ship) { Ship = ship; Ship.SetTag<Docked>(); }", DisplayName = "a property")]
        [DataRow("[Alive] private readonly List<Entity<MainWorld>> _ships = []; public void Run(Entity<MainWorld> ship) { _ships.Add(ship); _ships[0].SetTag<Docked>(); }", DisplayName = "a list")]
        [DataRow("[Alive] private readonly Func<Entity<MainWorld>> _find = Find; private static Entity<MainWorld> Find() => Ecs.Spawn<MainWorld, Ship>().Commit(); public Entity<MainWorld> Run() => _find();", DisplayName = "a function that finds one")]
        [DataRow("[Alive] private readonly Dictionary<int, Func<Entity<MainWorld>>> _find = new() { [0] = () => Ecs.Spawn<MainWorld, Ship>().Commit() }; public Entity<MainWorld> Run() => _find[0]();", DisplayName = "functions that find one")]
        [DataRow("[Alive(OrNone = true)] private readonly Entity<MainWorld>[] _pads = new Entity<MainWorld>[4]; public void Run(Entity<MainWorld> ship) { _pads[0] = ship; _pads[1] = default; }", DisplayName = "an array with empty places")]
        [DataRow("private readonly record struct Berth([property: Alive] Entity<MainWorld> Craft, int Pad); private static void Run(Berth berth) => berth.Craft.SetTag<Docked>();", DisplayName = "a record's property")]
        [DataRow("private readonly record struct Berth(Entity<MainWorld> Craft, int Pad); private static Berth Run(in Link link) => new(link.Target, 1);", DisplayName = "a record without a promise")]
        [DataRow("[Query(typeof(Ship))] private static void Move<TWorld>(Entity<TWorld, Ship> ship, in Link link) where TWorld : struct, IWorld { ship.SetTag<Docked>(); if (link.Target.IsAlive) link.Target.SetTag<Docked>(); }", DisplayName = "a query")]
        [DataRow("public void Fill(Action<Entity<MainWorld>> initialize) { var open = Ecs.Spawn<MainWorld, Ship>(); initialize(open.Entity); open.Commit(); }", DisplayName = "a delegate parameter")]
        [DataRow("private interface IGate { void Pass([MaybeDead] Entity<MainWorld> ship); } private sealed class Gate : IGate { public void Pass(Entity<MainWorld> ship) { if (ship.IsAlive) ship.SetTag<Docked>(); } }", DisplayName = "an interface that promises nothing")]
        public void Analyze_MemberThatKeepsItsPromise_ReportsNothing(string member)
        {
            var result = RunMember(member);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("public Entity<MainWorld> Find(in Link link) => link.Target;", DisplayName = "a returned handle")]
        [DataRow("public async System.Threading.Tasks.Task Run(Entity<MainWorld> ship) { await System.Threading.Tasks.Task.Yield(); ship.SetTag<Docked>(); }", DisplayName = "after an await")]
        [DataRow("public IEnumerable<int> Run(Entity<MainWorld> ship) { yield return 1; ship.SetTag<Docked>(); }", DisplayName = "after a yield")]
        [DataRow("private abstract class Finder { [return: MaybeDead] public abstract Entity<MainWorld> Find(); } private static void Run(Finder finder) => finder.Find().SetTag<Docked>();", DisplayName = "a base method that promises nothing")]
        [DataRow("public Entity<MainWorld> Find() => default;", DisplayName = "a returned none")]
        [DataRow("public Entity<MainWorld> Ship { get { return _link.Target; } } private Link _link; public Entity<MainWorld> Find() => Ship;", DisplayName = "a property handed on")]
        [DataRow("public bool TryFind(in Link link, out Entity<MainWorld> found) { found = link.Target; return true; }", DisplayName = "found without a check")]
        [DataRow("public void Find(in Link link, out Entity<MainWorld> found) => found = link.Target;", DisplayName = "an out parameter")]
        [DataRow("private Entity<MainWorld> _ship; public void Run() => _ship.SetTag<Docked>();", DisplayName = "a field of a class")]
        [DataRow("private Link _link; private readonly Position _start; public Holder() => _start = _link.Target.Read<Position>();", DisplayName = "in a constructor")]
        [DataRow("private static readonly Link Default; private readonly Position _start = Default.Target.Read<Position>();", DisplayName = "in a field initializer")]
        [DataRow("[Alive] private readonly List<Entity<MainWorld>> _ships = []; public void Run(in Link link) => _ships.Add(link.Target);", DisplayName = "added to a list that promises it")]
        [DataRow("public void Run() { var all = new List<Entity<MainWorld>>(); _kept = all; Fill(); all[0].SetTag<Docked>(); } private List<Entity<MainWorld>> _kept; private void Fill() => _kept.Add(default);", DisplayName = "in a list that was kept elsewhere")]
        [DataRow("[Alive] private Func<Entity<MainWorld>> _find; public void Run() => _find = () => default;", DisplayName = "a function that finds none")]
        [DataRow("[Alive] private readonly Entity<MainWorld>[] _ships = []; public void Run(in Link link) => _ships[0] = link.Target;", DisplayName = "put into an array that promises it")]
        [DataRow("private readonly record struct Berth([property: Alive] Entity<MainWorld> Craft, int Pad); private static Berth Run(in Link link) => new(link.Target, 1);", DisplayName = "given to a record that promises it")]
        [DataRow("[Query(typeof(Ship))] private static void Move<TWorld>(in Link link) where TWorld : struct, IWorld => link.Target.SetTag<Docked>();", DisplayName = "in a query")]
        [DataRow("private interface IGate { void Pass([MaybeDead] Entity<MainWorld> ship); } private sealed class Gate : IGate { public void Pass(Entity<MainWorld> ship) => ship.SetTag<Docked>(); }", DisplayName = "an interface that promises nothing")]
        [DataRow("private interface IGate { void Close(); } private sealed class Gate : IGate { public void Close() => Ecs.Replay<MainWorld>(); } private static void Run(IGate gate, Entity<MainWorld> ship) { gate.Close(); ship.SetTag<Docked>(); }", DisplayName = "after an interface whose implementation destroys")]
        public void Analyze_MemberThatBreaksAPromise_ReportsItOnce(string member)
        {
            var result = RunMember(member);

            GeneratorAssert.NoCompilationErrors(result);
            Assert.AreEqual(MaybeDeadEntityDiagnostic, Assert.ContainsSingle(result.AnalyzerDiagnostics).Id);
        }

        [TestMethod]
        [DataRow("public sealed class Squad(Entity<MainWorld> leader) { public void Run() => leader.SetTag<Docked>(); }", true, DisplayName = "kept without a promise")]
        [DataRow("public sealed class Squad([Alive] Entity<MainWorld> leader) { public void Run() => leader.SetTag<Docked>(); }", false, DisplayName = "kept with a promise")]
        public void Analyze_PrimaryConstructorParameterUsedLater_NeedsAPromise(string type, bool isReported)
        {
            var result = GeneratorTestHost.Run(Schema + type);

            GeneratorAssert.NoCompilationErrors(result);
            Assert.HasCount(isReported ? 1 : 0, result.AnalyzerDiagnostics);
        }

        [TestMethod]
        public void Analyze_MembersOfAReferencedAssembly_FollowsItsAttributes()
        {
            var library = GeneratorTestHost.CompileReference("Library", Schema + """
                public static class Registry
                {
                    public static List<Entity<MainWorld>> Loose = [];
                    [Alive] public static List<Entity<MainWorld>> Kept = [];
                    [return: MaybeDead] public static Entity<MainWorld> Peek() => default;
                    public static void Use(Entity<MainWorld> ship) { }
                    public static void Check([MaybeDead] Entity<MainWorld> ship) { }
                }
                """);

            var result = GeneratorTestHost.Run("""
                using StarEcs;
                public static class Reader
                {
                    public static void Run()
                    {
                        Registry.Use(Registry.Kept[0]);
                        Registry.Check(Registry.Loose[0]);
                        Registry.Use(Registry.Loose[0]);
                        Registry.Use(Registry.Peek());
                    }
                }
                """, library);

            GeneratorAssert.NoCompilationErrors(result);
            Assert.HasCount(2, result.AnalyzerDiagnostics);
            foreach (var reported in new[] { "'Registry.Loose[0]'", "'Registry.Peek()'" })
                Assert.IsTrue(result.AnalyzerDiagnostics.Any(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith(reported, StringComparison.Ordinal)), reported);
        }

        [TestMethod]
        [DataRow("link.Target.SetTag<Docked>();", "'link.Target' may name an entity that is gone: nothing keeps field 'Link.Target' alive", DisplayName = "a field")]
        [DataRow("list[0].SetTag<Docked>();", "'list[0]' may name an entity that is gone: it comes from a collection", DisplayName = "a collection")]
        [DataRow("Ecs.Destroy(ship); other.SetTag<Docked>();", "'other' may name an entity that is gone: entities may have been destroyed since it was known to be alive", DisplayName = "after a destroy")]
        [DataRow("Action later = () => other.SetTag<Docked>(); later();", "'other' may name an entity that is gone: it was captured and may be used at any later time", DisplayName = "in a stored lambda")]
        [DataRow("link.Pad.SetTag<Docked>();", "'link.Pad' may be none", DisplayName = "none")]
        public void Analyze_EntityThatMayBeDead_SaysWhy(string body, string reason)
        {
            var result = RunBody(body);

            Assert.StartsWith(reason, Assert.ContainsSingle(result.AnalyzerDiagnostics).GetMessage(CultureInfo.InvariantCulture));
        }

        private const string Schema = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using StarEcs;
            public struct MainWorld : IWorld;
            [Component] public struct Position { public float X; }
            [Component] public struct Link { public Entity<MainWorld> Target; [Alive] public Entity<MainWorld> Owner; [Alive(OrNone = true)] public Entity<MainWorld> Pad; }
            [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public float Mass; }
            [Tag] public struct Docked;
            [WithComponent(typeof(Position), typeof(Link), typeof(Body)), WithTag(typeof(Docked))] public struct Ship : IArchetype;

            """;

        private static GeneratorTestResult RunBody(string body) => GeneratorTestHost.Run(Schema + $$"""
            public static class Access
            {
                public static void Run(Entity<MainWorld> other, Entity<MainWorld, Ship> ship, ref Link link, Entity<MainWorld>[] list, [Alive] Entity<MainWorld>[] crew,
                    [Alive(OrNone = true)] Entity<MainWorld>[] pads, bool flag)
                {
                    {{body}}
                }

                private static void Use(Entity<MainWorld> one) => one.SetTag<Docked>();

                private static void UseAny<TEntity>(TEntity one) where TEntity : struct, IEntity => one.SetTag<Docked>();

                private static void Check([MaybeDead] Entity<MainWorld> one) { if (one.IsAlive) one.SetTag<Docked>(); }

                private static int Count(IReadOnlyList<Entity<MainWorld>> all) => all.Count;

                private static void Fill([Alive] List<Entity<MainWorld>> all) => all.Add(Find());

                private static void Seat([Alive(OrNone = true)] Entity<MainWorld>[] places) => places[1] = Find();

                private static void Collect(List<Entity<MainWorld>> all) => all.Add(FindAny());

                private static bool IsDocked(Entity<MainWorld> one) => one.HasTag<Docked>();

                private static Entity<MainWorld> Find() => Ecs.Spawn<MainWorld, Ship>().Commit();

                [return: MaybeDead] private static Entity<MainWorld> FindAny() => default;

                private static bool TryFind(out Entity<MainWorld> found) { found = default; return false; }

                private static void Clear() => Ecs.Replay<MainWorld>();

                private static void ClearAll() { Clear(); }
            }
            """);

        private static GeneratorTestResult RunMember(string member) => GeneratorTestHost.Run(Schema + "public sealed partial class Holder { " + member + " }");
    }
}
