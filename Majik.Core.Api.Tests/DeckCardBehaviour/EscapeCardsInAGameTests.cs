using Majik.Core.Game.Offering;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4860 — the class, not the card: every card of the pool that prints
/// "Escape—[cost], Exile N other cards from your graveyard" (CR 702.138) is
/// escaped in a real game through wire commands. The option is on the prompt
/// with the printed cost, exactly N other cards are exiled, a permanent
/// reaches the battlefield and "escapes with" counters are on it
/// (CR 702.138c). A card the engine refuses, or whose escape wording is not
/// the standard one, is on <see cref="NotEscaped"/> with why.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EscapeCardsInAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static readonly Regex EscapeLine = new(
        @"Escape—(?<cost>(?:\{[^}]+\})+), Exile (?<n>\w+) other cards from your graveyard\.", RegexOptions.Compiled);

    private static readonly Regex EscapesWith = new(
        @"escapes with (?<n>an?|two|three|twelve) \+1/\+1 counters? on it", RegexOptions.Compiled);

    private static int Number(string word) => word switch
    {
        "a" or "an" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5, "six" => 6,
        "seven" => 7, "eight" => 8, "twelve" => 12,
        _ => throw new InvalidOperationException($"a number this sweep does not read: {word}"),
    };

    /// <summary>Cards whose escape cost is not the standard wording: not offered,
    /// and refused in <see cref="UnimplementedCards.Lines"/> with the item.</summary>
    private static readonly IReadOnlySet<string> NotEscaped = new HashSet<string> { "Lunar Hatchling", "Nethergoyf" };

    private static IEnumerable<CardEntity> EscapeCards() =>
        Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => (c.OracleText ?? "").Contains("Escape—", StringComparison.Ordinal))
            .OrderBy(c => c.Name, StringComparer.Ordinal);

    public static TheoryData<string> Standard()
    {
        var data = new TheoryData<string>();
        foreach (var c in EscapeCards())
            if (CardImplementation.IsImplementedInFull(c.Name, out _) && !NotEscaped.Contains(c.Name)) data.Add(c.Name);
        return data;
    }

    [Fact]
    public void EveryEscapeCardOfThePool_HasTheStandardCost_OrIsRefused()
    {
        var cards = EscapeCards().ToList();
        cards.Should().NotBeEmpty();
        cards.Where(c => !NotEscaped.Contains(c.Name)).Should().OnlyContain(c => EscapeLine.IsMatch(c.OracleText!),
            "an escape cost this sweep does not read is listed");
        NotEscaped.Should().OnlyContain(n => cards.Any(c => c.Name == n) && UnimplementedCards.Lines.ContainsKey(n),
            "a card whose escape is not offered says so (UnimplementedCards.Lines)");
        NotEscaped.Should().OnlyContain(n => !EscapeLine.IsMatch(Repo.GetByName(n)!.OracleText!),
            "a card with the standard cost is escaped, not listed");
    }

    [Theory]
    [MemberData(nameof(Standard))]
    public async Task Escapes_ForItsPrintedCost_ExilingThatManyOtherCards(string name)
    {
        var entity = Repo.GetByName(name)!;
        var line = EscapeLine.Match(entity.OracleText!);
        var cost = line.Groups["cost"].Value;
        var count = Number(line.Groups["n"].Value);
        var lands = new[] { "Plains", "Island", "Swamp", "Mountain", "Forest" }.SelectMany(l => Enumerable.Repeat(l, 4));
        var t = LiveTable.Create(
            new Seat(Battlefield: lands.Append("Grizzly Bears").ToArray(),
                Graveyard: Enumerable.Repeat("Opt", count + 2).Prepend(name).ToArray()),
            new Seat(Battlefield: new[] { "Craw Wurm" }, Graveyard: new[] { "Memnite" }));
        var card = t.In(t.Alice, ZoneType.Graveyard, name);
        var bobsCreature = t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        // Refused for another reason (an Aura, #4191): no way to cast it is offered.
        bool refused;
        using (t.Facade.Game.EnterScope()) refused = !CardImplementation.IsFacePlayable(card, backFace: false, out _);
        t.ChoiceTake = count;
        CastOptionDto? option = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            option = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == CastOptions.EscapeKind);
            if (option is null) return null;
            sent = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        });

        t.Problems.Should().BeEmpty();
        if (refused)
        {
            option.Should().BeNull("a card the engine refuses is not offered by any way to cast it");
            return;
        }
        option.Should().NotBeNull("escape is offered from the graveyard (CR 702.138a)");
        option!.ManaCost.Should().Be(cost);
        option.Zone.Should().Be("Graveyard");
        t.Alice.Zones.Exile.GetCards().Count(c => c.Name == "Opt").Should().Be(count, "exactly the printed number of other cards");
        card.Zone.Should().NotBe(ZoneType.Stack, "the spell resolved");
        if (card is Permanent permanent)
        {
            permanent.Zone.Should().Be(ZoneType.Battlefield, "it escaped");
            var counters = EscapesWith.Match(entity.OracleText!);
            if (counters.Success)
                permanent.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(Number(counters.Groups["n"].Value),
                    "it escapes with those counters (CR 702.138c)");
        }
        // "When it enters this way, each opponent sacrifices a non-Gorgon creature of their choice."
        if (name == "Pharika's Spawn")
            bobsCreature.Zone.Should().Be(ZoneType.Graveyard, "it entered escaped");
        // "escapes with your choice of a +1/+1 counter or a flying counter on it."
        if (name == "Tizerus Charger")
            ((Permanent)card).Counters.HasAny.Should().BeTrue("it escapes with one of the two counters");
    }
}
