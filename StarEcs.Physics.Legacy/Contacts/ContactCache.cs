namespace StarEcs.Physics.Legacy;

/// <summary>
/// Body-pair transitions found by one <see cref="ContactCache.Update"/>. A pair touches while any of its part contacts touches; begin entries index
/// the pair's first touching contact in the cache's current contacts.
/// </summary>
internal sealed class ContactTransitions
{
    internal List<int> Begins { get; } = [];

    internal List<BodyPair> Ends { get; } = [];

    internal List<int> SensorBegins { get; } = [];

    internal List<BodyPair> SensorEnds { get; } = [];

    internal void Clear()
    {
        Begins.Clear();
        Ends.Clear();
        SensorBegins.Clear();
        SensorEnds.Clear();
    }
}

/// <summary>
/// Double-buffered contacts sorted by key. Each step the narrowphase fills <see cref="BeginStep"/>'s buffer; <see cref="Update"/> drops
/// non-contacts, sorts the rest and carries warm-start impulses per part contact from the previous step; the solver works on
/// <see cref="Current"/> and may mark more contacts as touching; <see cref="FindTransitions"/> then finds begin/end transitions per body pair;
/// and <see cref="EndStep"/> keeps the result for the next step. Everything is O(n log n).
/// </summary>
internal sealed class ContactCache
{
    private Contact[] _current = [];
    private Contact[] _previous = [];
    private int _currentCount;
    private int _previousCount;

    internal Span<Contact> Current => _current.AsSpan(0, _currentCount);

    /// <summary>The buffer behind <see cref="Current"/>, for jobs that cannot hold spans.</summary>
    internal Contact[] CurrentBuffer => _current;

    internal Span<Contact> BeginStep(int count)
    {
        if (_current.Length < count)
        {
            _current = new Contact[Math.Max(count, 2 * _current.Length)];
        }

        _currentCount = count;
        return Current;
    }

    /// <summary>Drops candidates without points or overlap, sorts by key, marks touching contacts and carries warm-start impulses.</summary>
    internal void Update(float touchingSeparation)
    {
        var kept = 0;
        for (var index = 0; index < _currentCount; index++)
        {
            ref Contact contact = ref _current[index];
            if (contact.IsSensor ? contact.SensorOverlap : contact.Manifold.PointCount > 0)
            {
                contact.Touching = contact.IsSensor || IsTouching(contact.Manifold, touchingSeparation);
                _current[kept++] = contact;
            }
        }

        _currentCount = kept;
        Current.Sort(new KeyComparer());
        CarryImpulses(_previous.AsSpan(0, _previousCount));
    }

    /// <summary>Compares each body pair's touching state with the previous step's.</summary>
    internal void FindTransitions(ContactTransitions transitions)
    {
        transitions.Clear();
        FindTransitions(_previous.AsSpan(0, _previousCount), transitions);
    }

    internal void EndStep()
    {
        (_previous, _current) = (_current, _previous);
        _previousCount = _currentCount;
        _currentCount = 0;
    }

    private void CarryImpulses(ReadOnlySpan<Contact> previous)
    {
        var previousIndex = 0;
        for (var currentIndex = 0; currentIndex < _currentCount; currentIndex++)
        {
            ref Contact contact = ref _current[currentIndex];
            while (previousIndex < previous.Length && previous[previousIndex].Key.CompareTo(contact.Key) < 0)
            {
                previousIndex++;
            }

            if (previousIndex < previous.Length && previous[previousIndex].Key == contact.Key && contact.AllowWarmStart && !contact.IsSensor)
            {
                CarryImpulses(ref contact.Manifold, previous[previousIndex].Manifold);
            }
        }
    }

    // Merges runs of part contacts that share a body pair; a pair touches while any of its parts does.
    private void FindTransitions(ReadOnlySpan<Contact> previous, ContactTransitions transitions)
    {
        var currentIndex = 0;
        var previousIndex = 0;
        while (currentIndex < _currentCount || previousIndex < previous.Length)
        {
            var current = currentIndex < _currentCount ? ReadRun(_current.AsSpan(0, _currentCount), currentIndex) : default;
            var past = previousIndex < previous.Length ? ReadRun(previous, previousIndex) : default;
            var order = current.Length == 0 ? 1 : past.Length == 0 ? -1 : current.Pair.CompareTo(past.Pair);

            // A pair whose sensor flag flipped ends as one kind of pair and begins as the other.
            var same = order == 0 && current.IsSensor == past.IsSensor;
            if (order <= 0)
            {
                if (current.FirstTouching >= 0 && !(same && past.FirstTouching >= 0))
                {
                    (current.IsSensor ? transitions.SensorBegins : transitions.Begins).Add(currentIndex + current.FirstTouching);
                }

                currentIndex += current.Length;
            }

            if (order >= 0)
            {
                if (past.FirstTouching >= 0 && !(same && current.FirstTouching >= 0))
                {
                    (past.IsSensor ? transitions.SensorEnds : transitions.Ends).Add(past.Pair);
                }

                previousIndex += past.Length;
            }
        }
    }

    private static PairRun ReadRun(ReadOnlySpan<Contact> contacts, int start)
    {
        BodyPair pair = contacts[start].Key.Pair;
        var firstTouching = -1;
        var length = 0;
        while (start + length < contacts.Length && contacts[start + length].Key.Pair == pair)
        {
            if (firstTouching < 0 && contacts[start + length].Touching)
            {
                firstTouching = length;
            }

            length++;
        }

        return new(pair, length, firstTouching, contacts[start].IsSensor);
    }

    private static bool IsTouching(in Manifold manifold, float touchingSeparation)
    {
        for (var index = 0; index < manifold.PointCount; index++)
        {
            if (manifold.Points[index].Separation < touchingSeparation)
            {
                return true;
            }
        }

        return false;
    }

    private static void CarryImpulses(ref Manifold manifold, in Manifold previous)
    {
        for (var index = 0; index < manifold.PointCount; index++)
        {
            ref ManifoldPoint point = ref manifold.Points[index];
            for (var previousPoint = 0; previousPoint < previous.PointCount; previousPoint++)
            {
                if (previous.Points[previousPoint].Id == point.Id)
                {
                    point.NormalImpulse = previous.Points[previousPoint].NormalImpulse;
                    point.TangentImpulse = previous.Points[previousPoint].TangentImpulse;
                    break;
                }
            }
        }
    }

    private readonly record struct PairRun(BodyPair Pair, int Length, int FirstTouching, bool IsSensor);

    private readonly struct KeyComparer : IComparer<Contact>
    {
        public int Compare(Contact x, Contact y) => x.Key.CompareTo(y.Key);
    }
}
