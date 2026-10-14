namespace StarEcs.Physics.Tests.Contacts;

[TestClass]
public sealed class ContactCacheTest
{
    private const float TouchingSeparation = 0.005f;

    private readonly ContactCache _cache = new();
    private readonly ContactTransitions _transitions = new();

    private static ContactKey Key(int slotA, int slotB, uint generationB = 1) => new(new(0, slotA, 1), 0, new(0, slotB, generationB), 0);

    private static ContactKey PartKey(int slotA, int partA, int slotB, int partB) => new(new(0, slotA, 1), partA, new(0, slotB, 1), partB);

    private static BodyPair Pair(int slotA, int slotB, uint generationB = 1) => new(new(0, slotA, 1), new(0, slotB, generationB));

    private static Contact Solid(ContactKey key, float separation, params ushort[] ids)
    {
        Contact contact = new() { Key = key, AllowWarmStart = true };
        ids = ids.Length == 0 ? [0] : ids;
        foreach (var id in ids)
        {
            contact.Manifold.Points[contact.Manifold.PointCount++] = new() { Separation = separation, Id = id };
        }

        return contact;
    }

    private static Contact Sensor(ContactKey key, bool overlapping) => new() { Key = key, IsSensor = true, SensorOverlap = overlapping, AllowWarmStart = true };

    private void Step(params Contact[] contacts)
    {
        _cache.EndStep();
        contacts.CopyTo(_cache.BeginStep(contacts.Length));
        _cache.Update(TouchingSeparation);
        _cache.FindTransitions(_transitions);
    }

    private ref Contact Current(ContactKey key)
    {
        Span<Contact> current = _cache.Current;
        for (var index = 0; index < current.Length; index++)
        {
            if (current[index].Key == key)
            {
                return ref current[index];
            }
        }

        throw new AssertFailedException($"No current contact for {key}.");
    }

    private ContactKey[] Begun() => _transitions.Begins.Select(index => _cache.Current[index].Key).ToArray();

    [TestMethod]
    public void Update_NewTouchingPair_EmitsBegin()
    {
        Step(Solid(Key(1, 2), -0.01f));

        CollectionAssert.AreEqual(new[] { Key(1, 2) }, Begun());
        Assert.IsEmpty(_transitions.Ends);
    }

    [TestMethod]
    public void Update_PairStillTouching_EmitsNothingAndCarriesImpulses()
    {
        Step(Solid(Key(1, 2), -0.01f, 5));
        Current(Key(1, 2)).Manifold.Points[0].NormalImpulse = 3;
        Current(Key(1, 2)).Manifold.Points[0].TangentImpulse = -1;

        Step(Solid(Key(1, 2), -0.01f, 5));

        Assert.IsEmpty(_transitions.Begins);
        Assert.IsEmpty(_transitions.Ends);
        Assert.AreEqual(3f, Current(Key(1, 2)).Manifold.Points[0].NormalImpulse);
        Assert.AreEqual(-1f, Current(Key(1, 2)).Manifold.Points[0].TangentImpulse);
    }

    [TestMethod]
    public void Update_PairSeparates_EmitsEnd()
    {
        Step(Solid(Key(1, 2), -0.01f));

        Step(Solid(Key(1, 2), 0.05f));

        CollectionAssert.AreEqual(new[] { Pair(1, 2) }, _transitions.Ends);
        Assert.IsEmpty(_transitions.Begins);
    }

    [TestMethod]
    public void Update_EntityDied_EmitsEndAndPrunes()
    {
        Step(Solid(Key(1, 2), -0.01f), Solid(Key(3, 4), -0.01f));

        Step(Solid(Key(3, 4), -0.01f));
        CollectionAssert.AreEqual(new[] { Pair(1, 2) }, _transitions.Ends);

        Step(Solid(Key(3, 4), -0.01f));
        Assert.IsEmpty(_transitions.Ends);
        Assert.AreEqual(1, _cache.Current.Length);
    }

    [TestMethod]
    public void Update_SlotReusedWithNewGeneration_TreatsAsNewPair()
    {
        Step(Solid(Key(1, 2, generationB: 1), -0.01f, 5));
        Current(Key(1, 2, generationB: 1)).Manifold.Points[0].NormalImpulse = 3;

        Step(Solid(Key(1, 2, generationB: 2), -0.01f, 5));

        CollectionAssert.AreEqual(new[] { Pair(1, 2, generationB: 1) }, _transitions.Ends);
        CollectionAssert.AreEqual(new[] { Key(1, 2, generationB: 2) }, Begun());
        Assert.AreEqual(0f, Current(Key(1, 2, generationB: 2)).Manifold.Points[0].NormalImpulse);
    }

    [TestMethod]
    public void Update_TeleportedBody_DoesNotWarmStart()
    {
        Step(Solid(Key(1, 2), -0.01f, 5));
        Current(Key(1, 2)).Manifold.Points[0].NormalImpulse = 3;
        Contact teleported = Solid(Key(1, 2), -0.01f, 5);
        teleported.AllowWarmStart = false;

        Step(teleported);

        Assert.AreEqual(0f, Current(Key(1, 2)).Manifold.Points[0].NormalImpulse);
        Assert.IsEmpty(_transitions.Begins);
    }

    [TestMethod]
    public void Update_FeatureIdChanged_DoesNotWarmStartThatPoint()
    {
        Step(Solid(Key(1, 2), -0.01f, 1, 2));
        Current(Key(1, 2)).Manifold.Points[0].NormalImpulse = 3;
        Current(Key(1, 2)).Manifold.Points[1].NormalImpulse = 4;

        Step(Solid(Key(1, 2), -0.01f, 7, 1));

        Assert.AreEqual(0f, Current(Key(1, 2)).Manifold.Points[0].NormalImpulse);
        Assert.AreEqual(3f, Current(Key(1, 2)).Manifold.Points[1].NormalImpulse);
    }

    [TestMethod]
    public void Update_SpeculativeOnlyPair_EmitsNoBeginUntilTouching()
    {
        Step(Solid(Key(1, 2), 0.05f));
        Assert.IsEmpty(_transitions.Begins);
        Assert.IsFalse(Current(Key(1, 2)).Touching);

        Step(Solid(Key(1, 2), -0.01f));
        CollectionAssert.AreEqual(new[] { Key(1, 2) }, Begun());
    }

    [TestMethod]
    public void Update_CandidateWithoutPointsOrOverlap_IsDropped()
    {
        Step(new Contact { Key = Key(1, 2), AllowWarmStart = true }, Sensor(Key(3, 4), overlapping: false));

        Assert.AreEqual(0, _cache.Current.Length);
    }

    [TestMethod]
    public void Update_SensorOverlapStartsAndStops_EmitsSensorBeginAndEnd()
    {
        Step(Sensor(Key(1, 2), overlapping: true));
        CollectionAssert.AreEqual(new[] { Key(1, 2) }, _transitions.SensorBegins.Select(index => _cache.Current[index].Key).ToArray());
        Assert.IsEmpty(_transitions.Begins);

        Step();
        CollectionAssert.AreEqual(new[] { Pair(1, 2) }, _transitions.SensorEnds);
        Assert.IsEmpty(_transitions.Ends);
    }

    [TestMethod]
    public void FindTransitions_SpeculativePairMarkedTouchingAfterSolve_EmitsBegin()
    {
        _cache.EndStep();
        _cache.BeginStep(1)[0] = Solid(Key(1, 2), 0.05f);
        _cache.Update(TouchingSeparation);
        Assert.IsFalse(Current(Key(1, 2)).Touching);

        // The solver had to push this speculative pair apart, so the world reports it as touching.
        Current(Key(1, 2)).Touching = true;
        _cache.FindTransitions(_transitions);

        CollectionAssert.AreEqual(new[] { Key(1, 2) }, Begun());
    }

    [TestMethod]
    public void Update_TwoPartsOfOnePairTouch_EmitsOneBegin()
    {
        // Part 1 of body 1 also touches body 3, which sorts between the two parts' contacts with body 2 if keys order parts first.
        Step(Solid(PartKey(1, 0, 2, 0), -0.01f), Solid(PartKey(1, 1, 2, 0), -0.01f), Solid(PartKey(1, 1, 3, 0), -0.01f));

        Assert.HasCount(2, _transitions.Begins);
        CollectionAssert.AreEquivalent(new[] { Pair(1, 2), Pair(1, 3) }, _transitions.Begins.Select(index => new BodyPair(_cache.Current[index].Key.A, _cache.Current[index].Key.B)).ToArray());
    }

    [TestMethod]
    public void Update_OnePartStopsWhileAnotherTouches_EmitsNoEnd()
    {
        Step(Solid(PartKey(1, 0, 2, 0), -0.01f), Solid(PartKey(1, 1, 2, 0), -0.01f));

        Step(Solid(PartKey(1, 1, 2, 0), -0.01f));

        Assert.IsEmpty(_transitions.Ends);
        Assert.IsEmpty(_transitions.Begins);
    }

    [TestMethod]
    public void Update_LastTouchingPartStops_EmitsOneEnd()
    {
        Step(Solid(PartKey(1, 0, 2, 0), -0.01f), Solid(PartKey(1, 1, 2, 0), -0.01f));

        Step(Solid(PartKey(1, 0, 2, 0), 0.05f));

        CollectionAssert.AreEqual(new[] { Pair(1, 2) }, _transitions.Ends);
    }

    [TestMethod]
    public void Update_UnsortedInput_MatchesPreviousContacts()
    {
        Step(Solid(Key(5, 6), -0.01f), Solid(Key(1, 2), -0.01f), Solid(Key(3, 4), -0.01f));
        Current(Key(1, 2)).Manifold.Points[0].NormalImpulse = 1;
        Current(Key(3, 4)).Manifold.Points[0].NormalImpulse = 2;
        Current(Key(5, 6)).Manifold.Points[0].NormalImpulse = 3;

        Step(Solid(Key(3, 4), -0.01f), Solid(Key(5, 6), -0.01f), Solid(Key(1, 2), -0.01f));

        Assert.IsEmpty(_transitions.Begins);
        Assert.AreEqual(1f, Current(Key(1, 2)).Manifold.Points[0].NormalImpulse);
        Assert.AreEqual(2f, Current(Key(3, 4)).Manifold.Points[0].NormalImpulse);
        Assert.AreEqual(3f, Current(Key(5, 6)).Manifold.Points[0].NormalImpulse);
    }
}
