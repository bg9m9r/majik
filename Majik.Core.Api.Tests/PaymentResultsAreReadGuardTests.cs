using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4492: a payment that says it was refused is never ignored (CR 601.2h,
/// 602.2b: a cost is paid in full, or the spell or ability it pays for is
/// illegal and reversed, CR 732.1). The compiled engine, API and bot are read:
/// no call to a method that pays something and returns whether it did
/// (<c>PayMana</c>, <c>PayEnergy</c>, an additional or alternative cost's
/// <c>Pay</c>, ...) throws the answer away.
/// </summary>
public sealed class PaymentResultsAreReadGuardTests(ITestOutputHelper output)
{
    /// <summary>A method that pays: Pay, PayMana, TryPayLife, PayNowAsync...
    /// (not the questions CanPay, ShouldPay, ChooseToPay, Pays).</summary>
    private static readonly Regex Pays = new(@"^(<.+>g__)?(Try)?(Pay(?!s)|Spend)", RegexOptions.Compiled);

    private static readonly Assembly[] Scanned =
    {
        typeof(Majik.Core.Players.Player).Assembly,
        typeof(GameFacade).Assembly,
        typeof(Majik.Bot.BotSeat).Assembly,
    };

    [Fact]
    public void NoCallerThrowsAwayWhetherAPaymentWasMade()
    {
        var discarded = new SortedSet<string>(StringComparer.Ordinal);
        var read = 0;
        foreach (var assembly in Scanned)
            foreach (var method in MethodsOf(assembly))
                foreach (var (callee, ignored) in PaymentCalls(method))
                {
                    if (ignored) discarded.Add($"{Describe(method)} ignores {callee.DeclaringType?.Name}.{callee.Name}");
                    else read++;
                }

        output.WriteLine($"payment calls whose answer is read: {read}; thrown away: {discarded.Count}");
        foreach (var d in discarded) output.WriteLine("IGNORED " + d);
        read.Should().BeGreaterThan(20, "the scan finds the engine's payment calls");
        discarded.Should().BeEmpty("a refused payment must stop what it was paying for (CR 601.2h, 732.1)");
    }

    private static string Describe(MethodBase m)
    {
        var type = m.DeclaringType!;
        var name = m.Name;
        while (type.IsNested && type.Name.StartsWith('<'))
        {
            name = type.Name + "." + name;
            type = type.DeclaringType!;
        }
        return $"{type.FullName}.{name}";
    }

    private static IEnumerable<MethodBase> MethodsOf(Assembly assembly)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in assembly.GetTypes())
        {
            foreach (var m in type.GetMethods(all)) yield return m;
            foreach (var c in type.GetConstructors(all)) yield return c;
        }
    }

    private static readonly Dictionary<short, OpCode> OpCodeTable = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    private static IEnumerable<(MethodBase Callee, bool Ignored)> PaymentCalls(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il) yield break;
        var instructions = Decode(il).Where(i => i.Op != OpCodes.Nop).ToList();
        for (var i = 0; i < instructions.Count; i++)
        {
            if (Called(method, instructions[i]) is not MethodInfo callee || !Pays.IsMatch(callee.Name)) continue;
            var returns = callee.ReturnType;
            if (returns == typeof(bool))
            {
                yield return (callee, Popped(instructions, i));
            }
            else if (returns == typeof(Task<bool>) || returns == typeof(ValueTask<bool>))
            {
                // Awaited: the answer is what the next GetResult returns.
                var result = Enumerable.Range(i + 1, instructions.Count - i - 1)
                    .Where(j => Called(method, instructions[j])?.Name == "GetResult")
                    .Cast<int?>().FirstOrDefault();
                yield return (callee, Popped(instructions, i) || (result is { } at && Popped(instructions, at)));
            }
        }
    }

    private static bool Popped(List<(OpCode Op, int Token)> instructions, int at) =>
        at + 1 < instructions.Count && instructions[at + 1].Op == OpCodes.Pop;

    private static MethodBase? Called(MethodBase caller, (OpCode Op, int Token) instruction)
    {
        if (instruction.Op != OpCodes.Call && instruction.Op != OpCodes.Callvirt) return null;
        return caller.Module.ResolveMethod(instruction.Token,
            caller.DeclaringType?.GetGenericArguments(),
            caller is MethodInfo { IsGenericMethod: true } g ? g.GetGenericArguments() : null);
    }

    /// <summary>The instructions of a method body, each with its 4-byte operand
    /// (a token for a call). Shared with the guards that read calls.</summary>
    internal static IEnumerable<(OpCode Op, int Token)> Decode(byte[] il)
    {
        var at = 0;
        while (at < il.Length)
        {
            short value = il[at++];
            if (value == 0xfe) value = (short)(0xfe00 | il[at++]);
            var op = OpCodeTable[value];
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
