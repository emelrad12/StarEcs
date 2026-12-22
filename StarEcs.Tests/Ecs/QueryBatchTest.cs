using System.Runtime.Intrinsics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;

namespace StarEcs.Tests.Ecs;

/// <summary>The piece of a batch a vectorized callback receives: its mask, place and lane masks.</summary>
public class QueryBatchTest
{
    [TestClass]
    public class LaneMask
    {
        [TestMethod]
        public void LaneMask_PieceShorterThanVector256Count_ThrowsArgumentOutOfRangeException() =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new QueryBatch([0b1111UL], firstSlot: 0, length: 4, isFull: false).LaneMask<float>(0));

        private static readonly ulong[] Words = [0x8000_0001_F0F0_A5A5UL, 0x0123_4567_89AB_CDEFUL];

        [TestMethod]
        [DataRow(0)]
        [DataRow(8)]
        [DataRow(56)]
        [DataRow(64)]
        [DataRow(120)]
        public void LaneMask_FourByteLanes_AreAllOnesExactlyWhereTheirEntityMatched(int index)
        {
            var batch = new QueryBatch(Words, 0, 128, isFull: false);

            AssertLanes(batch.LaneMask<float>(index).AsUInt32(), index);
            AssertLanes(batch.LaneMask<int>(index).AsUInt32(), index);
            AssertLanes(batch.LaneMask<uint>(index), index);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(4)]
        [DataRow(60)]
        [DataRow(124)]
        public void LaneMask_EightByteLanes_AreAllOnesExactlyWhereTheirEntityMatched(int index)
        {
            var batch = new QueryBatch(Words, 0, 128, isFull: false);

            AssertLanes(batch.LaneMask<double>(index).AsUInt64(), index);
            AssertLanes(batch.LaneMask<long>(index).AsUInt64(), index);
            AssertLanes(batch.LaneMask<ulong>(index), index);
        }

        [TestMethod]
        public void LaneMask_PieceSmallerThanAWord_ReadsTheLowBitsOfItsOneWord()
        {
            ulong[] word = [0b1010_0110UL];
            var batch = new QueryBatch(word, 8, 8, isFull: false);

            CollectionAssert.AreEqual(new[] { 0u, ~0u, ~0u, 0u, 0u, ~0u, 0u, ~0u }, ToArray(batch.LaneMask<uint>(0)));
        }

        [TestMethod]
        [DataRow(3, DisplayName = "not a multiple of the lane count")]
        [DataRow(128, DisplayName = "past the piece")]
        [DataRow(-8, DisplayName = "negative")]
        public void LaneMask_IndexNotALaneGroupInsideThePiece_ThrowsArgumentOutOfRange(int index) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new QueryBatch(Words, 0, 128, isFull: false).LaneMask<float>(index));

        [TestMethod]
        [DataRow(0)]
        [DataRow(32)]
        [DataRow(64)]
        [DataRow(96)]
        public void LaneMask_OneByteLanes_AreAllOnesExactlyWhereTheirEntityMatched(int index)
        {
            var batch = new QueryBatch(Words, 0, 128, isFull: false);

            AssertLanes(batch.LaneMask<byte>(index), index);
            AssertLanes(batch.LaneMask<sbyte>(index).AsByte(), index);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(16)]
        [DataRow(48)]
        [DataRow(64)]
        [DataRow(112)]
        public void LaneMask_TwoByteLanes_AreAllOnesExactlyWhereTheirEntityMatched(int index)
        {
            var batch = new QueryBatch(Words, 0, 128, isFull: false);

            AssertLanes(batch.LaneMask<ushort>(index), index);
            AssertLanes(batch.LaneMask<short>(index).AsUInt16(), index);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(60)]
        public void LaneMask_NativeIntegerLanes_AreAllOnesExactlyWhereTheirEntityMatched(int index)
        {
            var batch = new QueryBatch(Words, 0, 128, isFull: false);

            AssertLanes(batch.LaneMask<nint>(index).As<nint, ulong>(), index);
            AssertLanes(batch.LaneMask<nuint>(index).As<nuint, ulong>(), index);
        }

        [TestMethod]
        public void LaneMask_TypeVector256DoesNotSupport_ThrowsNotSupported()
        {
            Assert.ThrowsExactly<NotSupportedException>(() => new QueryBatch(Words, 0, 128, isFull: false).LaneMask<char>(0));
            Assert.ThrowsExactly<NotSupportedException>(() => new QueryBatch(Words, 0, 128, isFull: false).LaneMask<Half>(0));
        }

        private static void AssertLanes<T>(Vector256<T> lanes, int index) where T : unmanaged, IEquatable<T>
        {
            var count = Vector256<T>.Count;
            for (var lane = 0; lane < count; lane++)
            {
                var entity = index + lane;
                var matched = (Words[entity >> 6] & (1UL << entity)) != 0;
                var allOnes = Vector256<T>.AllBitsSet.GetElement(0);
                Assert.AreEqual(matched ? allOnes : default, lanes.GetElement(lane), $"lane {lane} of {typeof(T).Name} at {index}");
            }
        }

        private static uint[] ToArray(Vector256<uint> vector)
        {
            var values = new uint[Vector256<uint>.Count];
            vector.CopyTo(values);
            return values;
        }
    }

    [TestClass]
    public class IsSelected
    {
        private static readonly ulong[] Words = [0x8000_0001_F0F0_A5A5UL, 0x0123_4567_89AB_CDEFUL];

        [TestMethod]
        public void IsSelected_EveryIndexOfTheBatch_IsTrueExactlyWhereItsMaskBitIsSet()
        {
            var batch = new QueryBatch(Words, 0, 128, isFull: false);

            for (var index = 0; index < 128; index++)
            {
                Assert.AreEqual((Words[index >> 6] & (1UL << index)) != 0, batch.IsSelected(index), $"index {index}");
            }
        }

        [TestMethod]
        public void IsSelected_PieceSmallerThanAWord_ReadsTheLowBitsOfItsOneWord()
        {
            ulong[] word = [0b1010_0110UL];
            var batch = new QueryBatch(word, 8, 8, isFull: false);

            var selected = new bool[8];
            for (var index = 0; index < selected.Length; index++)
            {
                selected[index] = batch.IsSelected(index);
            }

            CollectionAssert.AreEqual(new[] { false, true, true, false, false, true, false, true }, selected);
        }

        [TestMethod]
        [DataRow(-1, 128, DisplayName = "negative")]
        [DataRow(128, 128, DisplayName = "past the batch")]
        [DataRow(8, 8, DisplayName = "past a sub-word piece whose word has more bits")]
        public void IsSelected_IndexOutsideTheBatch_ThrowsArgumentOutOfRange(int index, int length)
        {
            ulong[] words = length == 8 ? [ulong.MaxValue] : Words;

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new QueryBatch(words, 0, length, isFull: false).IsSelected(index));
        }
    }

    [TestClass]
    public class Properties
    {
        [TestMethod]
        public void QueryBatch_Constructed_ExposesItsMaskPlaceLengthAndFullness()
        {
            ulong[] words = [ulong.MaxValue, ulong.MaxValue];

            var batch = new QueryBatch(words, 128, 128, isFull: true);

            Assert.AreEqual(128, batch.FirstSlot);
            Assert.AreEqual(128, batch.Length);
            Assert.IsTrue(batch.IsFull);
            CollectionAssert.AreEqual(words, batch.Mask.ToArray());
        }
    }

    [TestClass]
    public class GetEntity
    {
        [TestMethod]
        public void GetEntity_UnmatchedDeadSlotAtNonZeroIndex_EqualsDefaultHandle()
        {
            var batch = global::StarEcs.GeneratedQuery.CreateBatch<BatchDeadSlotWorld, GameShip>(new QueryBatch([0b01UL], firstSlot: 0, length: 2, isFull: false), [1u, 0u]);

            var deadHandle = batch.GetEntity(1);

            Assert.IsTrue(deadHandle.IsNone);
            Assert.AreEqual(default(Entity<BatchDeadSlotWorld, GameShip>), deadHandle);
        }

        private readonly struct BatchDeadSlotWorld : IWorld;
    }
}
