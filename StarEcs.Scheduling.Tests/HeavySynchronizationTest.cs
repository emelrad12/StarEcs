using System.Reflection;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

/// <summary>
/// Enforces the ban on heavy synchronization (lock-free job completion spec C12) by reading the IL of every method in the scheduling assembly: no method may
/// call into, construct or load a member of a banned type, and no field or local may have one. A <c>lock</c> statement compiles to <see cref="Monitor"/> or
/// <see cref="Lock"/> calls, so it is caught too.
/// </summary>
[TestClass]
public sealed class HeavySynchronizationTest
{
    private static readonly Type[] BannedTypes =
    [
        typeof(Monitor),
        typeof(Lock),
        typeof(Lock.Scope),
        typeof(Mutex),
        typeof(Semaphore),
        typeof(SemaphoreSlim),
        typeof(ReaderWriterLock),
        typeof(ReaderWriterLockSlim),
        typeof(SpinLock),
    ];

    private static readonly Dictionary<ushort, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(static field => (OpCode)field.GetValue(null)!)
        .ToDictionary(static code => (ushort)code.Value);

    [TestMethod]
    public void SchedulingAssembly_EveryMethodAndField_UsesNoHeavySynchronization()
    {
        var uses = FindBannedUses(typeof(Scheduler).Assembly).ToArray();

        Assert.IsEmpty(uses, string.Join(Environment.NewLine, uses));
    }

    private static IEnumerable<string> FindBannedUses(Assembly assembly)
    {
        const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in assembly.GetTypes())
        {
            foreach (var field in type.GetFields(members).Where(static field => IsBanned(field.FieldType)))
            {
                yield return $"{type.FullName}.{field.Name} is a {field.FieldType.Name}";
            }

            foreach (var method in type.GetMethods(members).Cast<MethodBase>().Concat(type.GetConstructors(members)))
            {
                foreach (var use in FindBannedUses(type, method))
                {
                    yield return $"{type.FullName}.{method.Name} {use}";
                }
            }
        }
    }

    private static IEnumerable<string> FindBannedUses(Type type, MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null)
        {
            yield break;
        }

        foreach (var local in body.LocalVariables.Where(static local => IsBanned(local.LocalType)))
        {
            yield return $"has a {local.LocalType.Name} local";
        }

        var il = body.GetILAsByteArray() ?? [];
        var typeArguments = type.IsGenericType ? type.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        var position = 0;
        while (position < il.Length)
        {
            var value = (ushort)il[position++];
            if (value == 0xFE)
            {
                value = (ushort)(0xFE00 | il[position++]);
            }

            var code = OpCodesByValue[value];
            if (code.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok)
            {
                var member = method.Module.ResolveMember(BitConverter.ToInt32(il, position), typeArguments, methodArguments);
                var owner = member as Type ?? member?.DeclaringType;
                if (owner is not null && IsBanned(owner))
                {
                    yield return $"uses {owner.Name}.{member!.Name}";
                }
            }

            position += OperandSize(code, il, position);
        }
    }

    private static bool IsBanned(Type type)
    {
        var element = type.HasElementType ? type.GetElementType()! : type;
        var definition = element.IsGenericType ? element.GetGenericTypeDefinition() : element;
        return BannedTypes.Contains(definition);
    }

    private static int OperandSize(OpCode code, byte[] il, int position) => code.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };
}
