using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class ArchetypeTableTest
{
    [TestMethod]
    public void Find_OutOfRangeArchetypeIdInMultiWorldTable_ReturnsNullInsteadOfWrappingToNextWorld()
    {
        ArchetypeTable<DummyMember, int[]>.Attach(worldId: 1, archetypeId: 0, worldCount: 2, archetypeCount: 2, [42]);

        int[]? found = ArchetypeTable<DummyMember, int[]>.Find(worldId: 0, archetypeId: 2);

        Assert.IsNull(found);
    }

    private struct DummyMember;
}
