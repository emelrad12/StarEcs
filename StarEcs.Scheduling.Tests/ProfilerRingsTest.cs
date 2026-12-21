using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public class ProfilerRingsTest
{
    private static ProfileEvent Event(long start) => new(start, start + 1, 1, ProfileEventKind.Range, 0);

    private static ProfileMarker Marker(long value) => new(value, value, 1, ProfileMarkerKind.TickStart);

    [TestClass]
    public sealed class ProfilerEventRingTest
    {
        [TestMethod]
        [DataRow(0)]
        [DataRow(1)]
        [DataRow(3)]
        [DataRow(100)]
        public void Constructor_CapacityNotAPowerOfTwoAboveOne_Throws(int capacity) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ProfilerEventRing(capacity));

        [TestMethod]
        public void Read_FromZero_ReturnsWrittenEventsInOrder()
        {
            var ring = new ProfilerEventRing(8);
            for (var start = 0; start < 5; start++) ring.Write(Event(start));

            var events = ring.Read(0, out var next, out var lost);

            CollectionAssert.AreEqual(new long[] { 0, 1, 2, 3, 4 }, events.Select(static profileEvent => profileEvent.Start).ToArray());
            Assert.AreEqual(5, next);
            Assert.AreEqual(0, lost);
        }

        [TestMethod]
        public void Read_WriterLappedTheReader_KeepsOnlySlotsTheWriterCannotBeWritingAndCountsTheRestLost()
        {
            var ring = new ProfilerEventRing(4);
            for (var start = 0; start < 10; start++) ring.Write(Event(start));

            var events = ring.Read(0, out var next, out var lost);

            CollectionAssert.AreEqual(new long[] { 7, 8, 9 }, events.Select(static profileEvent => profileEvent.Start).ToArray());
            Assert.AreEqual(10, next);
            Assert.AreEqual(7, lost);
        }

        [TestMethod]
        public void Read_FromAnEarlierNext_ReturnsOnlyNewerEvents()
        {
            var ring = new ProfilerEventRing(8);
            for (var start = 0; start < 3; start++) ring.Write(Event(start));
            ring.Read(0, out var cursor, out _);
            for (var start = 3; start < 5; start++) ring.Write(Event(start));

            var events = ring.Read(cursor, out var next, out var lost);

            CollectionAssert.AreEqual(new long[] { 3, 4 }, events.Select(static profileEvent => profileEvent.Start).ToArray());
            Assert.AreEqual(5, next);
            Assert.AreEqual(0, lost);
        }
    }

    [TestClass]
    public sealed class ProfilerMarkerBufferTest
    {
        [TestMethod]
        public void Read_OverwritingBufferLappedTheReader_ReturnsTheNewestCapacityMarkersAndCountsTheRestLost()
        {
            var buffer = new ProfilerMarkerBuffer(4, overwrite: true);
            for (var value = 0; value < 10; value++) Assert.IsTrue(buffer.TryWrite(Marker(value)));

            var markers = buffer.Read(0, out var next, out var lost);

            CollectionAssert.AreEqual(new long[] { 6, 7, 8, 9 }, markers.Select(static marker => marker.Value).ToArray());
            Assert.AreEqual(10, next);
            Assert.AreEqual(6, lost);
        }

        [TestMethod]
        public void TryWrite_CaptureBufferFull_ReturnsFalseAndKeepsTheFirstMarkers()
        {
            var buffer = new ProfilerMarkerBuffer(4, overwrite: false);
            for (var value = 0; value < 4; value++) Assert.IsTrue(buffer.TryWrite(Marker(value)));

            Assert.IsFalse(buffer.TryWrite(Marker(4)));
            CollectionAssert.AreEqual(new long[] { 0, 1, 2, 3 }, buffer.Read(0, out _, out _).Select(static marker => marker.Value).ToArray());
        }

        [TestMethod]
        public void Read_FromAnEarlierNext_ReturnsOnlyNewerMarkers()
        {
            var buffer = new ProfilerMarkerBuffer(8, overwrite: true);
            buffer.TryWrite(Marker(0));
            buffer.Read(0, out var cursor, out _);
            buffer.TryWrite(Marker(1));

            var markers = buffer.Read(cursor, out var next, out var lost);

            CollectionAssert.AreEqual(new long[] { 1 }, markers.Select(static marker => marker.Value).ToArray());
            Assert.AreEqual(2, next);
            Assert.AreEqual(0, lost);
        }
    }

    [TestClass]
    public sealed class ProfilerCaptureBufferTest
    {
        [TestMethod]
        public void TryAdd_Full_ReturnsFalse()
        {
            var buffer = new ProfilerCaptureBuffer(2);

            Assert.IsTrue(buffer.TryAdd(Event(0)));
            Assert.IsTrue(buffer.TryAdd(Event(1)));
            Assert.IsFalse(buffer.TryAdd(Event(2)));
        }

        [TestMethod]
        public void Snapshot_EventsWrittenByEndTime_ReturnsThoseStartingSinceTheGivenTimeSortedByStart()
        {
            var buffer = new ProfilerCaptureBuffer(8);
            buffer.TryAdd(Event(5));
            buffer.TryAdd(Event(1));
            buffer.TryAdd(Event(3));
            buffer.TryAdd(Event(4));

            var events = buffer.Snapshot(3);

            CollectionAssert.AreEqual(new long[] { 3, 4, 5 }, events.Select(static profileEvent => profileEvent.Start).ToArray());
        }
    }
}
