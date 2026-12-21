using System.Reflection;
using System.Reflection.Emit;

namespace StarEcs.TestSupport;

/// <summary>One use found in compiled code: the method or field it is in, the type that owns the used member, and that member when there is one.</summary>
public sealed record ILUse(Type InType, string InMember, Type Owner, MemberInfo? Member, string Description)
{
    public override string ToString() => $"{InType.FullName}.{InMember} {Description}";
}

/// <summary>
/// Reads the IL of compiled methods to find what they use, so tests can ban APIs (lock-free job completion spec C12, worker-only threading spec C8): every
/// member a method calls, constructs, loads or takes a token of, and every field and local, by type. Generic types are reported by their definition and
/// arrays by their element type.
/// </summary>
public static class ILUseScanner
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<ushort, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(static field => (OpCode)field.GetValue(null)!)
        .ToDictionary(static code => (ushort)code.Value);

    /// <summary>Every use in every type of <paramref name="assembly"/>, nested and compiler-generated types included.</summary>
    public static IEnumerable<ILUse> FindUses(Assembly assembly) => assembly.GetTypes().SelectMany(FindUsesInType);

    /// <summary>Every use in <paramref name="type"/> and its nested types, which hold its lambdas and state machines.</summary>
    public static IEnumerable<ILUse> FindUses(Type type) =>
        FindUsesInType(type).Concat(type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(FindUses));

    /// <summary>The type a use counts against: an array's element type, or a generic type's definition.</summary>
    public static Type Normalize(Type type)
    {
        var element = type.HasElementType ? type.GetElementType()! : type;
        return element.IsGenericType ? element.GetGenericTypeDefinition() : element;
    }

    private static IEnumerable<ILUse> FindUsesInType(Type type)
    {
        foreach (var field in type.GetFields(Members))
        {
            yield return new ILUse(type, field.Name, Normalize(field.FieldType), null, $"is a {field.FieldType.Name}");
        }

        foreach (var method in type.GetMethods(Members).Cast<MethodBase>().Concat(type.GetConstructors(Members)))
        {
            foreach (var use in FindUsesInMethod(type, method))
            {
                yield return use;
            }
        }
    }

    private static IEnumerable<ILUse> FindUsesInMethod(Type type, MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null)
        {
            yield break;
        }

        foreach (var local in body.LocalVariables)
        {
            yield return new ILUse(type, method.Name, Normalize(local.LocalType), null, $"has a {local.LocalType.Name} local");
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
                if ((member as Type ?? member?.DeclaringType) is { } owner)
                {
                    yield return new ILUse(type, method.Name, Normalize(owner), member is Type ? null : member, $"uses {owner.Name}.{member!.Name}");
                }
            }

            position += OperandSize(code, il, position);
        }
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
