using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Payments;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4492: a payment that says it was refused is never ignored (CR 601.2h,
/// 602.2b: a cost is paid in full, or the spell or ability it pays for is
/// illegal and reversed, CR 732.1). The compiled engine, API and bot are read:
/// no call to a method that pays something and returns whether it did
/// (<c>PayMana</c>, <c>PayEnergy</c>, an additional or alternative cost's
/// <c>Pay</c>, ...) throws the answer away; nor does a caller of
/// <see cref="Majik.Core.Payments.Payment"/> throw away its receipt (#4600).
/// </summary>
[Trait("Category", "Guard")]
public sealed class PaymentResultsAreReadGuardTests(ITestOutputHelper output)
{
    /// <summary>A method that pays: Pay, PayMana, TryPayLife, PayFromPool...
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

    private static IEnumerable<(MethodBase Callee, bool Ignored)> PaymentCalls(MethodBase method)
    {
        var instructions = Majik.TestSupport.CompiledCode.Instructions(method).Where(i => i.Op != OpCodes.Nop).ToList();
        for (var i = 0; i < instructions.Count; i++)
        {
            if (Called(method, instructions[i]) is not MethodInfo callee) continue;
            var returns = callee.ReturnType;
            if (returns == typeof(PaymentReceipt))
            {
                yield return (callee, Popped(instructions, i));
                continue;
            }
            var receiptLater = returns == typeof(Task<PaymentReceipt>);
            if (!receiptLater && !Pays.IsMatch(callee.Name)) continue;
            if (returns == typeof(bool))
            {
                yield return (callee, Popped(instructions, i));
            }
            else if (receiptLater || returns == typeof(Task<bool>) || returns == typeof(ValueTask<bool>))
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
}
