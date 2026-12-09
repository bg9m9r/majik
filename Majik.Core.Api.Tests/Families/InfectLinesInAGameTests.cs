using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the family of the printed line that is wholly "Infect" on a
/// creature card (CR 702.90). Every card with a definition that prints the
/// line is played in real games. Attacking unblocked, its combat damage
/// gives the defending player that many poison counters and takes no life
/// (CR 702.90b, 120.3b): that is what tells it from wither, whose damage to
/// a player is loss of life. In combat with a creature, its damage is that
/// many -1/-1 counters on the creature and no damage is marked (CR 702.90c,
/// 120.3d). A creature without infect in the same two combats takes life
/// and marks damage. The mechanism is proved once
/// (<c>KeywordEnforcement.Combat</c>, Glistener Elf); the citation is
/// <c>family:infect(this)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class InfectLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet in these games, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("infect", Read, NotYet);

    /// <summary>"this" for a line that is wholly "Infect" on a creature card
    /// with one face; else null.</summary>
    public static string? Read(CardEntity row, string text) =>
        KeywordLines.HasOneFace(row) && KeywordLines.IsA(row, "Creature") && KeywordLines.Bare(text) == "Infect" ? "this" : null;

    public static TheoryData<string> Cards() => Family.Cards();

    /// <summary>The creature without infect that the same combats are played
    /// with: it takes life and marks damage.</summary>
    private const string Without = "Grizzly Bears";

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryInfectLine_DealsItsDamageAsPoisonCountersAndAsMinusCounters(string name)
    {
        Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once");
        var canBeBlocked = !(EmbeddedCardRepository.Shared.GetByName(name)!.OracleText ?? "").Contains("can't be blocked", StringComparison.Ordinal);

        // To a player: poison counters, and no loss of life (CR 702.90b).
        foreach (var attacker in new[] { name, Without })
        {
            using var game = NewGame();
            var card = (Permanent)game.Place(game.Alice, attacker);
            var fought = await KeywordLines.Fight(game, game.Alice, [card]);
            var dealt = fought.DealtBy(card, game.Bob);
            dealt.Should().BePositive($"{attacker} attacks unblocked and deals combat damage");
            if (attacker == name)
            {
                game.Bob.PoisonCounters.Should().Be(dealt, $"{name} has infect: its damage to a player is that many poison counters (CR 702.90b)");
                game.Bob.LifeTotal.Should().Be(20, "damage from a source with infect causes no loss of life (CR 120.3b)");
            }
            else
            {
                game.Bob.PoisonCounters.Should().Be(0);
                game.Bob.LifeTotal.Should().Be(20 - dealt, $"{Without} has no infect: its damage is loss of life (CR 120.3a)");
            }
            game.Alice.PoisonCounters.Should().Be(0);
        }

        // To a creature: -1/-1 counters, and no marked damage (CR 702.90c). The
        // creature it fights has toughness 6, so it is on the battlefield afterwards.
        foreach (var fighter in new[] { name, Without })
        {
            using var game = NewGame();
            var card = (Permanent)game.Place(game.Alice, fighter);
            Permanent other;
            KeywordLines.Fought fought;
            int marked = 0;
            if (canBeBlocked)
            {
                other = (Permanent)game.Place(game.Bob, "Hover Barrier");
                game.Services.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.CombatDamageDealtEvent>(_ => marked = Math.Max(marked, other.MarkedDamage));
                fought = await KeywordLines.Fight(game, game.Alice, [card], (other, card));
                fought.Blocked(other, card).Should().BeTrue($"Hover Barrier blocks {fighter}");
            }
            else
            {
                // It can't be blocked: it blocks.
                other = (Permanent)game.Place(game.Bob, "Scaled Wurm");
                game.Services.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.CombatDamageDealtEvent>(_ => marked = Math.Max(marked, other.MarkedDamage));
                fought = await KeywordLines.Fight(game, game.Bob, [other], (card, other));
                fought.Blocked(card, other).Should().BeTrue($"{fighter} blocks Scaled Wurm");
            }
            var dealt = fought.DealtBy(card, other);
            dealt.Should().BePositive($"{fighter} deals combat damage to {other.Name}");
            other.Zone.Should().Be(ZoneType.Battlefield);
            if (fighter == name)
            {
                other.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(dealt,
                    $"{name} has infect: its damage to a creature is that many -1/-1 counters (CR 702.90c)");
                marked.Should().Be(0, "damage from a source with infect is not marked on the creature (CR 120.3d)");
            }
            else
            {
                other.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0);
                marked.Should().Be(dealt, $"{Without} has no infect: its damage is marked on the creature (CR 120.3e)");
            }
            (game.Alice.PoisonCounters, game.Bob.PoisonCounters).Should().Be((0, 0));
        }
    }

    private static TestGame NewGame() => new(alice: new(Deck: KeywordLines.Library), bob: new(Deck: KeywordLines.Library));
}
