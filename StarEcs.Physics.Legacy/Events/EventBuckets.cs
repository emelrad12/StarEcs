namespace StarEcs.Physics.Legacy;

/// <summary>
/// One step's events of one kind, grouped by the registration indices of their first and second entity with a counting sort, so a dispatch for
/// one archetype pair visits only that pair's events.
/// </summary>
internal sealed class EventBuckets<TRecord> where TRecord : struct, IPairRecord
{
    private int[] _starts = [0, 0];
    private int _registrations;

    internal TRecord[] Records { get; private set; } = [];

    internal void Fill(List<TRecord> records, int registrations)
    {
        _registrations = registrations;
        var buckets = registrations * registrations;
        if (_starts.Length < buckets + 1)
        {
            _starts = new int[buckets + 1];
        }

        Array.Clear(_starts, 0, buckets + 1);
        foreach (TRecord record in records)
        {
            _starts[Bucket(record) + 1]++;
        }

        for (var bucket = 0; bucket < buckets; bucket++)
        {
            _starts[bucket + 1] += _starts[bucket];
        }

        if (Records.Length < records.Count)
        {
            Records = new TRecord[Math.Max(records.Count, 2 * Records.Length)];
        }

        Span<int> cursors = buckets <= 256 ? stackalloc int[buckets] : new int[buckets];
        _starts.AsSpan(0, buckets).CopyTo(cursors);
        foreach (TRecord record in records)
        {
            Records[cursors[Bucket(record)]++] = record;
        }
    }

    internal void Clear() => Array.Clear(_starts);

    internal (int Start, int Count) Get(int first, int second)
    {
        if (first >= _registrations || second >= _registrations)
        {
            return (0, 0);
        }

        var bucket = first * _registrations + second;
        return (_starts[bucket], _starts[bucket + 1] - _starts[bucket]);
    }

    private int Bucket(in TRecord record) => record.Pair.A.Registration * _registrations + record.Pair.B.Registration;
}
