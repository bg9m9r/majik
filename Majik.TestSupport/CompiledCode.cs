using System.Reflection;
using System.Reflection.Emit;

namespace Majik.TestSupport;

/// <summary>
/// The compiled code of a method, instruction by instruction, for the guards
/// that read what the engine calls. A method body is never searched byte by
/// byte: a byte inside another instruction's operand that has the value of a
/// call would be taken for one, and resolve to whatever member has that number
/// (it changes with every member added to the assembly).
/// </summary>
public static class CompiledCode
{
    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>
    /// The instructions of <paramref name="method"/> in order; none for a
    /// method with no body. <c>Token</c> is the four-byte operand (a method,
    /// field, type or string token, a branch offset, a number), 0 for an
    /// instruction with an operand of any other size.
    /// </summary>
    public static IEnumerable<(OpCode Op, int Token)> Instructions(MethodBase method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il) yield break;
        var at = 0;
        while (at < il.Length)
        {
            short value = il[at++];
            if (value == 0xfe) value = unchecked((short)(0xfe00 | il[at++]));
            var op = OpCodesByValue[value];
            var token = 0;
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: at += 1; break;
                case OperandType.InlineVar: at += 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: at += 8; break;
                case OperandType.InlineSwitch: at += 4 + 4 * BitConverter.ToInt32(il, at); break;
                default: token = BitConverter.ToInt32(il, at); at += 4; break;
            }

            yield return (op, token);
        }
    }
}
