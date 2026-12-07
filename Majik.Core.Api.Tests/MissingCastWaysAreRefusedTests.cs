using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4825 — owner decision, 2026-12-07: a card with a printed way to cast
/// that the engine never offers (<see cref="UnimplementedCards.CastWays"/>:
/// warp, dash, sneak and the others) or a printed flashback cost it cannot
/// pay (CR 702.34a) is refused, like every partly working card. It is no
/// longer playable for its mana cost with a notice (the older #4156 reading).
/// </summary>
public class MissingCastWaysAreRefusedTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>
    /// In a real game, with mana for its mana cost in the pool, the cast of a
    /// card of each mechanism is refused: nothing goes on the stack, no spell
    /// is cast and the card stays in the hand. Lightning Bolt, cast next from
    /// the same pool, is not refused.
    /// </summary>
    [Theory]
    [InlineData("Pinnacle Emissary", "Warp", 4162)]
    [InlineData("Ragavan, Nimble Pilferer", "Dash", 4163)]
    [InlineData("Leonardo, Cutting Edge", "Sneak", 4447)]
    public async Task ACardWhoseWayToCastIsNeverOffered_IsRefused_InARealGame(string name, string way, int item)
    {
        var game = new TestGame();
        var alice = game.Alice;
        var card = game.Place(alice, name, ZoneType.Hand);
        var bolt = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        foreach (var colour in new[] { "WWW", "UUU", "BBB", "RRR", "GGG" }) game.AddMana(alice, colour);
        var cast = game.Record<SpellCastEvent>();

        (await game.CastAsync(alice, card)).Should().BeFalse($"{way} is never offered, so {name} is refused");

        game.Services.Stack.Count.Should().Be(0, "a refused cast puts nothing on the stack");
        cast.Should().BeEmpty("a refused cast is not a cast");
        card.Zone.Should().Be(ZoneType.Hand);
        CardImplementation.IsPlayable(card, out var reason).Should().BeFalse();
        reason.Should().Contain(name).And.Contain(way).And.Contain($"#{item}");
        CardPlayability.Of(card).Should().Be(new CardPlayability.Verdict(false, reason), "the snapshot a client shows gives the same reason");

        (await game.CastAsync(alice, bolt, game.Bob)).Should().BeTrue("the control spell is cast from the same pool");
        cast.Should().ContainSingle().Which.Spell.Card.Should().BeSameAs(bolt);
    }

    /// <summary>
    /// CR 702.34a — a card whose printed flashback cost has a part the engine
    /// cannot pay is refused; the same card with a flashback cost it can pay
    /// is cast. No card in the pool has an unpayable flashback cost as its
    /// only defect (each is refused for another reason too), so the printed
    /// flashback is put on a Lightning Bolt as card building records it
    /// (<c>PrintedCastOptions</c>).
    /// </summary>
    [Fact]
    public async Task ACardWhoseFlashbackCostCannotBePaid_IsRefused_InARealGame()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var unpayable = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        unpayable.SetPrintedFlashback(FlashbackOracleParser.TryParse("Flashback—{1}{U}, Pay 3 life."));
        var payable = game.Place(alice, "Lightning Bolt", ZoneType.Hand);
        payable.SetPrintedFlashback(FlashbackOracleParser.TryParse("Flashback {2}{R}"));
        unpayable.PrintedFlashback!.UnsupportedCost.Should().Be("Pay 3 life");
        payable.PrintedFlashback!.UnsupportedCost.Should().BeNull();
        game.AddMana(alice, "RR");
        var cast = game.Record<SpellCastEvent>();

        (await game.CastAsync(alice, unpayable, game.Bob)).Should().BeFalse("its flashback is never offered, so the card is refused");

        game.Services.Stack.Count.Should().Be(0, "a refused cast puts nothing on the stack");
        cast.Should().BeEmpty("a refused cast is not a cast");
        unpayable.Zone.Should().Be(ZoneType.Hand);
        CardImplementation.IsPlayable(unpayable, out var reason).Should().BeFalse();
        reason.Should().Contain("flashback").And.Contain("Pay 3 life").And.Contain($"#{CardImplementation.FlashbackCostNotPayable}");
        CardPlayability.Of(unpayable).Should().Be(new CardPlayability.Verdict(false, reason));

        (await game.CastAsync(alice, payable, game.Bob)).Should().BeTrue("a flashback cost the engine can pay does not refuse the card");
        cast.Should().ContainSingle().Which.Spell.Card.Should().BeSameAs(payable);
    }

    /// <summary>
    /// Guard: the card pool's implemented flag is read by name, and the
    /// flashback rule needs the built card. So every instant or sorcery in
    /// the pool whose printed flashback cost has a part the engine cannot
    /// pay must also be refused by name, or a deck list would show as
    /// implemented a card that no game lets its owner cast. The next such
    /// card fails here until it is listed (or its cost is payable).
    /// </summary>
    [Fact]
    public void EveryPoolCardWithAFlashbackCostTheEngineCannotPay_IsNotImplementedInTheCardPool()
    {
        var reminder = new System.Text.RegularExpressions.Regex(@"\s*\([^)]*\)");
        var unpayable = Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.TypeLine is { } type && (type.Contains("Instant", StringComparison.Ordinal) || type.Contains("Sorcery", StringComparison.Ordinal)))
            .Where(c => (c.OracleText ?? "").Split('\n').Any(line =>
                line.StartsWith("Flashback", StringComparison.Ordinal)
                && FlashbackOracleParser.TryParse(reminder.Replace(line, "")) is { UnsupportedCost: not null }))
            .Select(c => c.Name)
            .ToList();

        unpayable.Should().Contain("Deep Analysis", "the pool has such cards (flashback—{1}{U}, pay 3 life)");
        unpayable.Where(Repo.IsImplemented).Should().BeEmpty(
            "a card whose flashback is never offered is refused in a game, so the card pool must not report it as implemented");
    }

    /// <summary>
    /// Guard: every listed card is refused by name (so the card pool reports
    /// it as not implemented) and as a game builds it (deck validation), and
    /// its reason names the mechanism's item. A card cannot be listed and
    /// playable.
    /// </summary>
    [Fact]
    public void EveryListedCard_IsRefusedByName_InTheCardPool_AndByDeckValidation()
    {
        UnimplementedCards.CastWays.Should().NotBeEmpty();
        var inPool = UnimplementedCards.CastWays.Keys.Where(n => Repo.GetByName(n) is not null).ToList();
        inPool.Should().BeEquivalentTo(UnimplementedCards.CastWays.Keys, "every listed card is in the card pool");
        var byDeckValidation = CardPlayability.NotPlayableIn(inPool, Repo).Select(r => r.Name).ToList();

        foreach (var (name, way) in UnimplementedCards.CastWays)
        {
            CardImplementation.IsPlayable(name, out var reason).Should().BeFalse(name);
            reason.Should().Contain(name).And.Contain($"#{way.Issue}", name);
            Repo.IsImplemented(name).Should().BeFalse(name);
            byDeckValidation.Should().Contain(name);
        }
    }

    /// <summary>
    /// Shrink-only: the list only falls, or stays level, against its length on
    /// main (#4869: no number is checked in). An entry leaves when its way to
    /// cast works in a real game; a new entry needs the owner (a card playable
    /// today is not added to a refusal list without the owner's decision) and a
    /// row in <c>ratchet-growth.tsv</c>.
    /// </summary>
    [Fact]
    public void TheList_OnlyShrinks()
    {
        const string source = "Majik.Core/CardData/UnimplementedCards.cs";
        static int Entries(Ratchet.ITree tree)
        {
            var text = tree.Read(source) ?? string.Empty;
            var start = text.IndexOf(" CastWays = ", StringComparison.Ordinal);
            if (start < 0) return 0;
            var list = text[start..text.IndexOf("};", start, StringComparison.Ordinal)];
            return System.Text.RegularExpressions.Regex.Matches(list, @"^\s*\[""", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
        }

        Entries(Ratchet.Working).Should().Be(UnimplementedCards.CastWays.Count,
            "the count read from the source is the list's length");
        var rises = Ratchet.Rises("unimplemented-cast-ways", tree => new Dictionary<string, int> { ["entries"] = Entries(tree) });
        rises.Should().BeEmpty("a card with a way to cast that is never offered is not added without the owner's decision");
    }
}
