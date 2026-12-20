using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary><see cref="Column{T}"/> and <see cref="ReadOnlyColumn{T}"/> over one piece (columnar components spec C4, D7, D8, R8).</summary>
[TestClass]
public class ColumnTest
{
    [TestClass]
    public class Load
    {
        private readonly double[] _values = [10, 11, 12, 13, 14, 15, 16, 17];

        [TestMethod]
        [DataRow(0, DisplayName = "first vector")]
        [DataRow(4, DisplayName = "second vector")]
        public void Load_LaneAlignedIndexInsideThePiece_ReturnsTheElements(int index)
        {
            var column = Pieces.Column<double>(_values, [ulong.MaxValue], isFull: true);

            Assert.AreEqual(Vector256.Create(_values.AsSpan(index, 4)), column.Load(index));
            Assert.AreEqual(Vector256.Create(_values.AsSpan(index, 4)), Pieces.ReadOnlyColumn<double>(_values).Load(index));
        }

        [TestMethod]
        [DataRow(-4, DisplayName = "negative")]
        [DataRow(2, DisplayName = "not a lane multiple")]
        [DataRow(8, DisplayName = "past the piece")]
        public void Load_IndexBreakingTheRule_ThrowsArgumentOutOfRange(int index)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.Column<double>(_values, [ulong.MaxValue], isFull: true).Load(index));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.ReadOnlyColumn<double>(_values).Load(index));
        }

        [TestMethod]
        public void Load_VectorRunningPastAShortPiece_ThrowsArgumentOutOfRange()
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.Column<double>(_values.AsSpan(0, 6), [ulong.MaxValue], isFull: false).Load(4));
        }

        [TestMethod]
        public void Load_PieceShorterThanAVector_ThrowsArgumentOutOfRange()
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.Column<double>(_values.AsSpan(0, 2), [ulong.MaxValue], isFull: true).Load(0));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.ReadOnlyColumn<double>(_values.AsSpan(0, 2)).Load(0));
        }

        [TestMethod]
        public void Load_TypeVector256DoesNotSupport_ThrowsNotSupported()
        {
            Assert.ThrowsExactly<NotSupportedException>(() => Pieces.Column<char>(new char[16], [ulong.MaxValue], isFull: true).Load(0));
        }
    }

    /// <summary>Every type <c>Vector256</c> supports (D8): a partial piece of two vectors whose odd lanes matched.</summary>
    [TestClass]
    public class EachType
    {
        [TestMethod]
        public void LoadAndStore_EachVector256Type_MovesWholeVectorsAndKeepsUnmatchedLanes()
        {
            Verify<byte>();
            Verify<sbyte>();
            Verify<short>();
            Verify<ushort>();
            Verify<int>();
            Verify<uint>();
            Verify<long>();
            Verify<ulong>();
            Verify<float>();
            Verify<double>();
            Verify<nint>();
            Verify<nuint>();
        }

        private static void Verify<T>() where T : unmanaged, System.Numerics.INumber<T>
        {
            var lanes = Vector256<T>.Count;
            var values = Enumerable.Range(0, 2 * lanes).Select(static value => T.CreateTruncating(value)).ToArray();
            var column = Pieces.Column<T>(values, [0xAAAA_AAAA_AAAA_AAAA], isFull: false);

            var loaded = column.Load(lanes);
            column.Store(lanes, loaded + Vector256<T>.One);

            Assert.AreEqual(Vector256.Create(T.CreateTruncating(lanes)) + Vector256<T>.Indices, loaded, typeof(T).Name);
            for (var index = 0; index < values.Length; index++)
            {
                var matched = index >= lanes && index % 2 == 1;
                Assert.AreEqual(T.CreateTruncating(index + (matched ? 1 : 0)), values[index], $"{typeof(T).Name} element {index}");
            }
        }
    }

    [TestClass]
    public class Store
    {
        private readonly double[] _values = [10, 11, 12, 13, 14, 15, 16, 17];

        [TestMethod]
        public void Store_PartialPiece_WritesOnlyTheMatchedLanes()
        {
            // Lanes 1 and 6 matched: bits 1 and 6.
            var column = Pieces.Column<double>(_values, [0b0100_0010], isFull: false);

            column.Store(0, Vector256.Create(-1.0));
            column.Store(4, Vector256.Create(-1.0));

            CollectionAssert.AreEqual(new double[] { 10, -1, 12, 13, 14, 15, -1, 17 }, _values);
        }

        [TestMethod]
        public void Store_FullPiece_WritesEveryLane()
        {
            var column = Pieces.Column<double>(_values, [byte.MaxValue], isFull: true);

            column.Store(4, Vector256.Create(-1.0));

            CollectionAssert.AreEqual(new double[] { 10, 11, 12, 13, -1, -1, -1, -1 }, _values);
        }

        [TestMethod]
        public void StoreUnmasked_PartialPiece_WritesEveryLane()
        {
            var column = Pieces.Column<double>(_values, [0], isFull: false);

            column.StoreUnmasked(0, Vector256.Create(-1.0));

            CollectionAssert.AreEqual(new double[] { -1, -1, -1, -1, 14, 15, 16, 17 }, _values);
        }

        [TestMethod]
        public void Store_ByteLanesOfAPartialPiece_WritesOnlyTheMatchedLanes()
        {
            var bytes = new byte[32];
            var column = Pieces.Column<byte>(bytes, [0x8000_0001], isFull: false);

            column.Store(0, Vector256.Create((byte)9));

            CollectionAssert.AreEqual(Enumerable.Range(0, 32).Select(static lane => lane is 0 or 31 ? (byte)9 : (byte)0).ToArray(), bytes);
        }

        [TestMethod]
        [DataRow(1, DisplayName = "not a lane multiple")]
        [DataRow(8, DisplayName = "past the piece")]
        public void Store_IndexBreakingTheRule_ThrowsArgumentOutOfRange(int index)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.Column<double>(_values, [ulong.MaxValue], isFull: true).Store(index, default));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Pieces.Column<double>(_values, [ulong.MaxValue], isFull: true).StoreUnmasked(index, default));
        }
    }
}

/// <summary>Columns over test arrays, built as a generated <c>Columns</c> view builds them: the piece's lanes over each column's start.</summary>
file static class Pieces
{
    public static Column<T> Column<T>(Span<T> values, ulong[] mask, bool isFull) => new PieceLanes(mask, values.Length, isFull).Over(ref MemoryMarshal.GetReference(values));

    public static ReadOnlyColumn<T> ReadOnlyColumn<T>(Span<T> values) => new PieceLanes([], values.Length, isFull: true).OverReadOnly(in MemoryMarshal.GetReference(values));
}
