using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Payments;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4249 — CR 106.4 / 106.6 / 601.2g: a bot answers a mana prompt under the
/// spend context the engine pays with. Cavern of Souls' coloured mana pays only
/// a creature spell of the chosen type, so it does not pay Lay of the Land
/// (Ancient Stirrings is not playable: #3941, #4156):
/// the bot names Cavern's {C} and Chromatic Star (which makes {G}) instead of
/// answering auto-pay and having the cast reversed (CR 732.1).
/// </summary>
[Trait("Category", "Guard")]
public sealed class BotPaysUnderTheSpendContextTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    [Fact]
    public async Task ABot_WithCavernAndChromaticStar_CastsLayOfTheLand_AndItResolves()
    {
        // Alice's only lands are Caverns and Wastes (Lay of the Land's basic):
        // her only {G} is a Star's, paid for
        // with a Cavern's {C}.
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Cavern of Souls", 16), ("Wastes", 4), ("Chromatic Star", 10), ("Lay of the Land", 10)),
            Deck(("Island", 40)), cardRepo: Repo);
        facade.ReplaceAliceAgent(BotSeat.Create(facade.Alice, "Default", 1));
        facade.ReplaceBobAgent(BotSeat.Create(facade.Bob, "Default", 2));
        var onStack = new List<ICard>();
        int reversed = 0, resolved = 0;
        facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (e.Card.Name != "Lay of the Land") return;
            lock (onStack)
            {
                if (e.ToZone == ZoneType.Stack) onStack.Add(e.Card);
                else if (e.FromZone == ZoneType.Stack && onStack.Remove(e.Card))
                {
                    if (e.ToZone == ZoneType.Hand) reversed++;
                    else if (e.ToZone == ZoneType.Graveyard) resolved++;
                }
            }
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 12, ct: cts.Token, rng: new GameRandom(7));
        await facade.FullGameTask!;

        reversed.Should().Be(0, "the bot does not answer auto-pay with Cavern's creature-only mana for a sorcery");
        resolved.Should().BeGreaterThan(0, "Cavern's {C} pays the Star's {1} and the Star's {G} pays Lay of the Land");
    }

    /// <summary>Every payment prompt states the spend it pays with: a
    /// request is made only from a total cost, and a total cost is made only
    /// by a factory that takes its spend (the cast's is worked out there).</summary>
    [Fact]
    public void EveryPaymentRequest_StatesItsSpend()
    {
        typeof(PaymentRequest).GetConstructors().Should().OnlyContain(
            c => c.GetParameters().Any(p => p.ParameterType == typeof(TotalCost)));
        typeof(TotalCost).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty(
            "a cost is made by ForCast or OfMana, never field by field");
        typeof(TotalCost).GetProperty(nameof(TotalCost.Spend))!.SetMethod!.IsPublic.Should().BeFalse();
        typeof(TotalCost).GetMethod(nameof(TotalCost.OfMana))!.GetParameters()
            .Single(p => p.ParameterType == typeof(Majik.Core.Mana.ManaSpendContext)).HasDefaultValue
            .Should().BeFalse("a cost that is only mana names the spend it is paid under");
    }

    /// <summary>The payment prompt is one method that takes the request: an
    /// agent that passes prompts on to another cannot pass the cost on
    /// without its spend.</summary>
    [Fact]
    public void ThePaymentPrompt_IsOneMethod_ThatTakesTheRequest()
    {
        var prompts = typeof(IPlayerAgent).GetMethods()
            .Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(PaymentRequest)
                || p.ParameterType == typeof(Majik.Core.ValueObjects.ManaCost)))
            .ToList();
        prompts.Should().ContainSingle().Which.Name.Should().Be(nameof(IPlayerAgent.ChoosePaymentAsync));
        prompts[0].GetParameters().Select(p => p.ParameterType).Should()
            .Contain(typeof(PaymentRequest)).And.NotContain(typeof(Majik.Core.ValueObjects.ManaCost));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
