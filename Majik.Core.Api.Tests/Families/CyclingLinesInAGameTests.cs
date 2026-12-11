using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the family of the printed line that is wholly "Cycling [cost]"
/// (CR 702.29a: "[Cost], Discard this card: Draw a card."), the cost being
/// mana or "Pay N life". Every card with a definition that prints the line
/// is played in real games: from its owner's hand the cost is paid, the card
/// is discarded as part of that cost and its owner has cycled it (CR
/// 702.29c), the ability uses the stack, and it draws the top card of the
/// library as it resolves. Each colour of a hybrid cost pays. It is refused
/// with the cost unpaid, and from a graveyard or the battlefield (the
/// ability works only from the hand). What tells it from a card's own
/// timing and from an Equipment's equip: it is activated on an opponent's
/// turn, by a land or a sorcery card as well (CR 602.2, 117.1b). The
/// mechanism is proved once (<c>KeywordEnforcement.CyclingAbility</c>); the
/// citation is <c>family:cycling({1}{U})</c>. A card in a hand is only ever
/// activated by its owner (CR 108.4a, 602.2), so there is no case of a
/// controller who does not own it (#5026). A card that also has madness is
/// discarded into exile (CR 702.35a); what becomes of it there is its
/// madness line's proof.
/// <para>Typecycling ("Islandcycling {1}", CR 702.29e) is not read: it
/// searches instead of drawing, and its enforcement row is #4990's.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
[PlaysFamily("cycling")]
public sealed class CyclingLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet in these games, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly WholeLineFamily Family = FamilyRegistry.LineFamily("cycling");

    private static readonly Lazy<HashSet<string>> WithDefinitions = new(() => FamilyCards.Rows().Select(r => r.Name).ToHashSet(StringComparer.Ordinal));

    // The proof plays the line of every card with a definition, and of every other card whose keyword lines are played
    // (ZoneKeywordLinesInAGameTests): the game does not depend on how the card is built.
    public static bool Selects(CardEntity card) => WithDefinitions.Value.Contains(card.Name) || ZoneKeywordLinesInAGameTests.Selects(card);

    // Not asked of the cards with definitions: the set of those cards is built from what the families play.
    public static bool Plays(CardEntity card, PrintedLine line) => ZoneKeywordLinesInAGameTests.Plays(card, line);

    public static TheoryData<string> Cards() => Family.Cards();

    private static readonly string[] Library = ["Memnite", "Forest", "Island"];

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryCyclingLine_IsPaidFromTheHand_DiscardsTheCard_AndDrawsOne(string name)
    {
        var row = EmbeddedCardRepository.Shared.GetByName(name)!;
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var life = line.Parameters.StartsWith("pay ", StringComparison.Ordinal)
            ? int.Parse(line.Parameters.Split(' ')[1], CultureInfo.InvariantCulture)
            : 0;
        var ways = life > 0 ? [""] : KeywordLines.WaysToPay(line.Parameters).Select(w => w.Replace("X", "", StringComparison.Ordinal)).ToList();
        // An X in the cost is paid with two more mana, X being 2.
        var hasX = line.Parameters.Contains("{X}", StringComparison.Ordinal);
        var extra = hasX ? "2" : "";
        var madness = (row.OracleText ?? "").Split('\n').Any(l => l.StartsWith("Madness ", StringComparison.Ordinal));

        // In its owner's main phase and on an opponent's turn, with each way of paying the cost.
        foreach (var mana in ways)
        {
            foreach (var onAnOpponentsTurn in new[] { false, true })
            {
                using var game = NewGame();
                if (onAnOpponentsTurn) game.SetTurn(game.Bob, StepStateType.Upkeep, turn: 2);
                var card = game.Place(game.Alice, name, ZoneType.Hand);
                var top = game.Alice.Zones.Library.GetCards().First();
                KeywordLines.Give(game, game.Alice, mana + extra);
                if (hasX) game.Script(game.Alice).QueueX(2);
                // A card's own "when you cycle this card, you may" is another line's: declined.
                game.Script(game.Alice).QueueYesNo(false);
                var cycled = game.Record<CardCycledEvent>();
                var discarded = game.Record<DiscardedEvent>();
                var drawn = game.Record<CardDrawnEvent>();
                var when = onAnOpponentsTurn ? "in an opponent's upkeep" : "in its owner's main phase";

                (await game.ActivateAsync(game.Alice, Cycling(card))).Should().BeTrue(
                    $"{name} is cycled from the hand {when}: cycling is activated whenever its owner has priority (CR 702.29a, 602.2)");

                // CR 602.2b — the whole cost is paid as the ability is activated.
                card.Zone.Should().Be(madness ? ZoneType.Exile : ZoneType.Graveyard,
                    madness ? "discarded as a cost, a card with madness goes into exile (CR 702.35a)" : "the card is discarded as a cost (CR 702.29a)");
                discarded.Should().ContainSingle(d => ReferenceEquals(d.Card, card) && d.Player == game.Alice);
                cycled.Should().ContainSingle($"paying the cost is cycling {name} (CR 702.29c)")
                    .Which.Should().Match<CardCycledEvent>(c => ReferenceEquals(c.Card, card) && c.Player == game.Alice);
                game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{line.Parameters} is paid");
                game.Alice.LifeTotal.Should().Be(20 - life);
                game.Services.Stack.GetAll().Should().NotBeEmpty("the ability uses the stack (CR 602.2a)");
                drawn.Should().BeEmpty("nothing is drawn until the ability resolves");

                await game.ResolveAsync();

                drawn.Should().ContainSingle($"{name}'s cycling draws a card (CR 702.29a)")
                    .Which.Should().Match<CardDrawnEvent>(d => ReferenceEquals(d.Card, top) && d.Player == game.Alice);
                game.Alice.Zones.Hand.GetCards().Should().Equal(top);
                game.Alice.Zones.Library.GetCards().Should().HaveCount(Library.Length - 1);
                game.Bob.Zones.Hand.GetCards().Should().BeEmpty("only the player who cycled draws");
                card.Zone.Should().Be(madness ? ZoneType.Exile : ZoneType.Graveyard);
                game.Bob.LifeTotal.Should().Be(20);
            }
        }

        // The cost not paid: nothing is discarded and nothing is drawn (CR 602.2b, 118.3).
        using (var game = life > 0 ? new TestGame(alice: new(Life: life - 1, Deck: Library), bob: new(Deck: Library)) : NewGame())
        {
            var card = game.Place(game.Alice, name, ZoneType.Hand);
            if (life == 0) KeywordLines.Give(game, game.Alice, KeywordLines.OneShort(ways[0])! + extra);
            if (hasX) game.Script(game.Alice).QueueX(2);
            var drawn = game.Record<CardDrawnEvent>();
            (await game.ActivateAsync(game.Alice, Cycling(card))).Should().BeFalse(
                life > 0 ? $"a player with {life - 1} life cannot pay {life} life (CR 119.4)" : $"{name}'s cycling cost is one mana short");
            await game.ResolveAsync();
            card.Zone.Should().Be(ZoneType.Hand);
            drawn.Should().BeEmpty();
        }

        // Cycling works only from the hand (CR 702.29a, 113.6).
        var elsewhere = new List<ZoneType> { ZoneType.Graveyard };
        if (!LineText.IsA(row, "Instant") && !LineText.IsA(row, "Sorcery")) elsewhere.Add(ZoneType.Battlefield);
        foreach (var zone in elsewhere)
        {
            using var game = NewGame();
            var card = game.Place(game.Alice, name, zone);
            // Start a printed 0/0 with a counter so it stays on the battlefield with its printed abilities (CR 704.5f).
            if (zone == ZoneType.Battlefield && card is Creature creature && row.Toughness == "0")
            {
                using var scope = game.Game.EnterScope();
                CountersService.Add(creature, CounterType.PlusOnePlusOne, 1);
            }
            card.Zone.Should().Be(zone);
            KeywordLines.Give(game, game.Alice, ways[0] + extra);
            if (hasX) game.Script(game.Alice).QueueX(2);
            var cycled = game.Record<CardCycledEvent>();
            var drawn = game.Record<CardDrawnEvent>();
            (await game.ActivateAsync(game.Alice, Cycling(card))).Should().BeFalse(
                $"{name} in its owner's {zone} is not cycled: the ability works only from the hand (CR 702.29a)");
            await game.ResolveAsync();
            card.Zone.Should().Be(zone);
            cycled.Should().BeEmpty();
            drawn.Should().BeEmpty();
            game.Alice.LifeTotal.Should().Be(20);
        }
    }

    private static TestGame NewGame() => new(alice: new(Deck: Library), bob: new(Deck: Library));

    /// <summary>The card's one cycling ability: the activated ability whose
    /// cost discards the card for cycling.</summary>
    private static ActivatedAbility Cycling(ICard card) =>
        card.Abilities.OfType<ActivatedAbility>().Where(a => a.Costs.OfType<DiscardSelfCost>().Any(c => c.Cycling))
            .Should().ContainSingle($"{card.Name} has one cycling ability").Subject;
}
