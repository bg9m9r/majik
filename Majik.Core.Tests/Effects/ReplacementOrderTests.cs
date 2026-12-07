using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4425 — CR 616.1: <see cref="ReplacementBus.Orders{TIntent}"/> lists every
/// order the affected player could apply the replacements in, and
/// <see cref="ReplacementBus.ApplyInOrder{TIntent}"/> applies the chosen one.
/// </summary>
public class ReplacementOrderTests
{
    private readonly TestGame _game = new();

    private (ReplacementBus Bus, IReplacementEffect<CounterAddIntent> PlusOne, IReplacementEffect<CounterAddIntent> Double, CounterAddIntent Intent) Setup()
    {
        var bus = _game.Services.Replacements;
        var plusOne = new LambdaReplacement<CounterAddIntent>((i, _) => i.Amount > 0, (i, _) => i with { Amount = i.Amount + 1 });
        var twice = new LambdaReplacement<CounterAddIntent>((i, _) => i.Amount > 0, (i, _) => i with { Amount = i.Amount * 2 });
        bus.Register(plusOne);
        bus.Register(twice);
        var bear = new Creature("Bear", "{1}{G}", 2, 2);
        bear.SetOwner(_game.Alice);
        return (bus, plusOne, twice, new CounterAddIntent(bear, CounterType.PlusOnePlusOne, 1));
    }

    [Fact]
    public void Orders_ListsEachOrder_WithItsResult()
    {
        var (bus, plusOne, twice, intent) = Setup();

        var orders = bus.Orders(intent);

        orders.Should().HaveCount(2);
        orders.Single(o => o.Effects[0] == plusOne).Result!.Amount.Should().Be(4, "(1 + 1) * 2");
        orders.Single(o => o.Effects[0] == twice).Result!.Amount.Should().Be(3, "1 * 2 + 1");
    }

    [Fact]
    public void ApplyInOrder_AppliesTheChosenOrder()
    {
        var (bus, plusOne, twice, intent) = Setup();

        bus.ApplyInOrder(intent, [twice, plusOne])!.Amount.Should().Be(3);
        bus.ApplyInOrder(intent, [plusOne, twice])!.Amount.Should().Be(4);
        bus.Apply(intent)!.Amount.Should().Be(4, "with no order, registration order (unchanged)");
    }
}
