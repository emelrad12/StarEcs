using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Vectorized queries receive pieces of their vector size: a <see cref="QueryBatch"/> and spans over the piece's components (batched queries spec C4–C7,
/// D10, D14). Each ship's position X is unique, so the X values a query reads through its masks show exactly which entities it matched. Huge queries are cut
/// into many ranges, only ever between pieces (runtime weight hints spec C7), so a piece cut in two would show as a short span or an entity read twice.
/// </summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public partial class Vectorized
    {
        [TestMethod]
        [DataRow(1, DisplayName = "vector 1")]
        [DataRow(8, DisplayName = "vector 8")]
        [DataRow(64, DisplayName = "vector 64")]
        [DataRow(256, DisplayName = "vector 256")]
        public void Query_AnyVectorSize_DeliversEveryLiveEntityOnceThroughFullLengthSpans(int vectorSize)
        {
            switch (vectorSize)
            {
                case 1:
                    VerifyPieces<OneWorld>(1, CollectOneQuery<OneWorld>);
                    break;
                case 8:
                    VerifyPieces<EightWorld>(8, CollectEightQuery<EightWorld>);
                    break;
                case 64:
                    VerifyPieces<WordWorld>(64, CollectWordQuery<WordWorld>);
                    break;
                default:
                    VerifyPieces<BlockWorld>(256, CollectBlockQuery<BlockWorld>);
                    break;
            }
        }

        [TestMethod]
        public void Query_MaskedVectorWrite_ChangesOnlyMatchedEntitiesAndLeavesDeadAndFilteredSlotsAlone()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WriteWorld>();
            var ships = new Entity<WriteWorld, GameShip>[600];
            for (var index = 0; index < ships.Length; index++)
            {
                ships[index] = global::StarEcs.Ecs.Spawn<WriteWorld, GameShip>().Commit();
                ships[index].Get<GameHealth>().Value = index;
            }

            for (var index = 0; index < ships.Length; index++)
            {
                if (index % 7 == 2) global::StarEcs.Ecs.Destroy(ships[index]);
                else if (index % 5 == 1) ships[index].SetTag<GameDocked>();
            }

            AddOneToUndockedQuery<WriteWorld>().Complete();

            GameHealth[] healths = ComponentArray<WriteWorld, GameShip, GameHealth>.Items;
            for (var index = 0; index < ships.Length; index++)
            {
                var expected = index % 7 == 2 ? 0 : index % 5 == 1 ? index : index + 1;
                Assert.AreEqual(expected, healths[index].Value, $"slot {index}");
            }

            for (var slot = ships.Length; slot < healths.Length; slot++)
            {
                Assert.AreEqual(0, healths[slot].Value, $"unused slot {slot}");
            }
        }

        /// <summary>
        /// Both filter kinds on the sub-word path: pieces of 8 mix dead slots, ships the filters reject and ships they select. The callback blends its vector
        /// writes and reports the handles <see cref="QueryBatch{TWorld, TArchetype}.IsSelected"/> picks.
        /// </summary>
        [TestMethod]
        public void Query_IfTagAndIfNotTagInPiecesOfEight_SelectsAndChangesExactlyTheMatchingShips()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FilteredWorld>();
            var ships = new Entity<FilteredWorld, GameShip>[300];
            for (var index = 0; index < ships.Length; index++)
            {
                ships[index] = global::StarEcs.Ecs.Spawn<FilteredWorld, GameShip>().Commit();
                ships[index].Get<GameHealth>().Value = index;
                if (index % 3 != 1) ships[index].SetTag<GameDocked>();
                if (index % 4 == 3) ships[index].SetTag<ModTargeted>();
            }

            for (var index = 2; index < ships.Length; index += 7)
            {
                global::StarEcs.Ecs.Destroy(ships[index]);
            }

            var selected = new ConcurrentBag<object>();
            AddOneToDockedUntargetedQuery<FilteredWorld>(selected).Complete();

            bool Matches(int index) => index % 7 != 2 && index % 3 != 1 && index % 4 != 3;
            Entity<FilteredWorld, GameShip>[] expected = [.. ships.Where((_, index) => Matches(index))];
            CollectionAssert.AreEquivalent(expected, selected.Cast<Entity<FilteredWorld, GameShip>>().ToArray());
            GameHealth[] healths = ComponentArray<FilteredWorld, GameShip, GameHealth>.Items;
            for (var index = 0; index < healths.Length; index++)
            {
                var expectedHealth = index >= ships.Length || index % 7 == 2 ? 0 : Matches(index) ? index + 1 : index;
                Assert.AreEqual(expectedHealth, healths[index].Value, $"slot {index}");
            }
        }

        [TestMethod]
        public void Query_TypedBatch_GetEntityReturnsEachMatchedEntitysTypedHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TypedWorld>();
            var ships = Enumerable.Range(0, 300).Select(_ => global::StarEcs.Ecs.Spawn<TypedWorld, GameShip>().Commit()).ToArray();
            global::StarEcs.Ecs.Destroy(ships[10]);
            var replacement = global::StarEcs.Ecs.Spawn<TypedWorld, GameShip>().Commit();
            var entities = new ConcurrentBag<object>();

            CollectTypedEntitiesQuery<TypedWorld>(entities).Complete();

            Entity<TypedWorld, GameShip>[] expected = [.. ships.Where((_, index) => index != 10), replacement];
            CollectionAssert.AreEquivalent(expected, entities.Cast<Entity<TypedWorld, GameShip>>().ToArray());
        }

        [TestMethod]
        public void Query_WorldBatchOverTwoArchetypes_GetEntityReturnsEachMatchedEntitysWorldHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CrossWorld>();
            var ships = Enumerable.Range(0, 70).Select(_ => (Entity<CrossWorld>)global::StarEcs.Ecs.Spawn<CrossWorld, GameShip>().Commit());
            var walls = Enumerable.Range(0, 40).Select(_ => (Entity<CrossWorld>)global::StarEcs.Ecs.Spawn<CrossWorld, GameWall>().Commit());
            Entity<CrossWorld>[] expected = [.. ships, .. walls];
            var entities = new ConcurrentBag<object>();

            CollectWorldEntitiesQuery<CrossWorld>(entities).Complete();

            CollectionAssert.AreEquivalent(expected, entities.Cast<Entity<CrossWorld>>().ToArray());
        }

        [TestMethod]
        public void Query_ArgumentFreeVectorized_ReadsEveryArchetypeWithTheComponent()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MatchingWorld>();
            for (var index = 0; index < 50; index++)
            {
                global::StarEcs.Ecs.Spawn<MatchingWorld, GameShip>().Commit().Get<LibraryPosition>().X = 1;
                global::StarEcs.Ecs.Spawn<MatchingWorld, GameWall>().Commit().Get<LibraryPosition>().X = 100;
            }

            var totals = new int[1];
            SumPositionsQuery<MatchingWorld>(totals).Complete();

            Assert.AreEqual(50 * 101, totals[0]);
        }

        private static void VerifyPieces<TWorld>(int vectorSize, Func<ConcurrentBag<int>, int[], JobHandle> query) where TWorld : struct, IWorld
        {
            foreach (var count in new[] { 1, 9, 64, 255, 256, 257, 1000 })
            {
                using var world = global::StarEcs.Ecs.CreateWorld<TWorld>();
                var kept = new List<int>();
                for (var index = 0; index < count; index++)
                {
                    var ship = global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
                    ship.Get<LibraryPosition>().X = index + 1;
                    if (index % 5 == 3) global::StarEcs.Ecs.Destroy(ship);
                    else kept.Add(index + 1);
                }

                var visited = new ConcurrentBag<int>();
                var wrongLengths = new int[1];
                query(visited, wrongLengths).Complete();

                CollectionAssert.AreEqual(kept, visited.Order().ToArray(), $"{count} entities");
                Assert.AreEqual(0, wrongLengths[0], $"pieces not {vectorSize} long for {count} entities");
            }
        }

        /// <summary>Adds each matched entity's X, and counts pieces whose spans are not <paramref name="vectorSize"/> long.</summary>
        private static void Collect(QueryBatch batch, ReadOnlySpan<LibraryPosition> positions, int vectorSize, ConcurrentBag<int> visited, int[] wrongLengths)
        {
            if (batch.Length != vectorSize || positions.Length != vectorSize)
            {
                Interlocked.Increment(ref wrongLengths[0]);
            }

            for (var index = 0; index < batch.Length; index++)
            {
                if ((batch.Mask[index >> 6] & (1UL << index)) != 0)
                {
                    visited.Add(positions[index].X);
                }
            }
        }

        [VectorizedQuery(typeof(GameShip), VectorSize = 1, Weight = JobWeightHint.Huge)]
        private static void CollectOne<TWorld>(QueryBatch batch, ReadOnlySpan<LibraryPosition> positions, ConcurrentBag<int> visited, int[] wrongLengths)
            where TWorld : struct, IWorld => Collect(batch, positions, 1, visited, wrongLengths);

        [VectorizedQuery(typeof(GameShip), VectorSize = 8, Weight = JobWeightHint.Huge)]
        private static void CollectEight<TWorld>(QueryBatch batch, ReadOnlySpan<LibraryPosition> positions, ConcurrentBag<int> visited, int[] wrongLengths)
            where TWorld : struct, IWorld => Collect(batch, positions, 8, visited, wrongLengths);

        [VectorizedQuery(typeof(GameShip), VectorSize = 64, Weight = JobWeightHint.Huge)]
        private static void CollectWord<TWorld>(QueryBatch batch, ReadOnlySpan<LibraryPosition> positions, ConcurrentBag<int> visited, int[] wrongLengths)
            where TWorld : struct, IWorld => Collect(batch, positions, 64, visited, wrongLengths);

        [VectorizedQuery(typeof(GameShip), VectorSize = 256, Weight = JobWeightHint.Huge)]
        private static void CollectBlock<TWorld>(QueryBatch batch, ReadOnlySpan<LibraryPosition> positions, ConcurrentBag<int> visited, int[] wrongLengths)
            where TWorld : struct, IWorld => Collect(batch, positions, 256, visited, wrongLengths);

        /// <summary>Adds one to every matched health with whole vectors, blending where a vector is only partly matched (C7).</summary>
        [VectorizedQuery(typeof(GameShip), VectorSize = 64), IfNotTag(typeof(GameDocked))]
        private static void AddOneToUndocked<TWorld>(QueryBatch<TWorld, GameShip> batch, Span<GameHealth> healths) where TWorld : struct, IWorld
        {
            Span<int> values = MemoryMarshal.Cast<GameHealth, int>(healths);
            for (var index = 0; index < batch.Length; index += Vector256<int>.Count)
            {
                var original = Vector256.Create<int>(values.Slice(index, Vector256<int>.Count));
                var updated = original + Vector256<int>.One;
                var result = batch.IsFull ? updated : Vector256.ConditionalSelect(batch.LaneMask<int>(index), updated, original);
                result.CopyTo(values.Slice(index, Vector256<int>.Count));
            }
        }

        [VectorizedQuery(typeof(GameShip), VectorSize = 8), IfTag(typeof(GameDocked)), IfNotTag(typeof(ModTargeted))]
        private static void AddOneToDockedUntargeted<TWorld>(QueryBatch<TWorld, GameShip> batch, Span<GameHealth> healths, ConcurrentBag<object> selected)
            where TWorld : struct, IWorld
        {
            Span<int> values = MemoryMarshal.Cast<GameHealth, int>(healths);
            var original = Vector256.Create<int>(values);
            var updated = original + Vector256<int>.One;
            (batch.IsFull ? updated : Vector256.ConditionalSelect(batch.LaneMask<int>(0), updated, original)).CopyTo(values);
            for (var index = 0; index < batch.Length; index++)
            {
                if (batch.IsSelected(index))
                {
                    selected.Add(batch.GetEntity(index));
                }
            }
        }

        [VectorizedQuery(typeof(GameShip), VectorSize = 8)]
        private static void CollectTypedEntities<TWorld>(QueryBatch<TWorld, GameShip> batch, ReadOnlySpan<GameHealth> healths, ConcurrentBag<object> entities)
            where TWorld : struct, IWorld
        {
            for (var index = 0; index < batch.Length; index++)
            {
                if ((batch.Mask[0] & (1UL << index)) != 0)
                {
                    entities.Add(batch.GetEntity(index));
                }
            }
        }

        [VectorizedQuery(typeof(GameShip), typeof(GameWall), VectorSize = 32)]
        private static void CollectWorldEntities<TWorld>(QueryBatch<TWorld> batch, ReadOnlySpan<LibraryPosition> positions, ConcurrentBag<object> entities)
            where TWorld : struct, IWorld
        {
            for (var index = 0; index < batch.Length; index++)
            {
                if ((batch.Mask[0] & (1UL << index)) != 0)
                {
                    entities.Add(batch.GetEntity(index));
                }
            }
        }

        [VectorizedQuery(VectorSize = 16)]
        private static void SumPositions<TWorld>(QueryBatch batch, ReadOnlySpan<LibraryPosition> positions, int[] totals) where TWorld : struct, IWorld
        {
            var sum = 0;
            for (var index = 0; index < batch.Length; index++)
            {
                if ((batch.Mask[0] & (1UL << index)) != 0)
                {
                    sum += positions[index].X;
                }
            }

            Interlocked.Add(ref totals[0], sum);
        }

        private readonly struct OneWorld : IWorld;

        private readonly struct EightWorld : IWorld;

        private readonly struct WordWorld : IWorld;

        private readonly struct BlockWorld : IWorld;

        private readonly struct WriteWorld : IWorld;

        private readonly struct TypedWorld : IWorld;

        private readonly struct CrossWorld : IWorld;

        private readonly struct MatchingWorld : IWorld;

        private readonly struct FilteredWorld : IWorld;
    }
}
