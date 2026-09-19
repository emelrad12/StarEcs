using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.Storage;

[TestClass]
public sealed class MutationBufferCommandLayoutTests
{
    [TestMethod]
    public void Mutation_command_is_one_fixed_unmanaged_value_with_only_the_required_fields()
    {
        Assert.IsTrue(typeof(MutationCommand).IsValueType);
        Assert.IsTrue(typeof(MutationCommand).IsSealed);
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<MutationCommand>());

        var fields = typeof(MutationCommand).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .OrderBy(static field => field.MetadataToken)
            .Select(static field => (field.Name, field.FieldType))
            .ToArray();

        CollectionAssert.AreEqual(
            new[]
            {
                (nameof(MutationCommand.Operation), typeof(MutationOperation)),
                (nameof(MutationCommand.ArchetypeKey), typeof(ulong)),
                (nameof(MutationCommand.Slot), typeof(int)),
                (nameof(MutationCommand.Generation), typeof(uint)),
                (nameof(MutationCommand.PendingId), typeof(long)),
            },
            fields);
    }
}
