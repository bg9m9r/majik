using FluentAssertions;
using Majik.Bot.Decks.Commander;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// majik.project#124 — the bot's two built-in Commander decks: each is a
/// legal Commander deck (CR 903.5), every card of it is one a player's game
/// plays (#4884), and a Commander game is built from it.
/// </summary>
public class BotCommanderDeckCatalogTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    public static TheoryData<string> Decks() => new(BotCommanderDeckCatalog.All.Select(d => d.Name));

    [Fact]
    public void TheCatalog_HasTheTwoDecks_OfDifferentColourIdentities()
    {
        BotCommanderDeckCatalog.All.Select(d => d.Name).Should().Equal("AureliaAggro", "TasigurValue");
        BotCommanderDeckCatalog.Get("AureliaAggro").Commanders.Should().Equal("Aurelia, the Warleader");
        BotCommanderDeckCatalog.Get("TasigurValue").Commanders.Should().Equal("Tasigur, the Golden Fang");
        var identities = BotCommanderDeckCatalog.All
            .Select(d => d.Commanders.Aggregate(ColorSet.Colorless, (set, c) => set | Repo.GetByName(c)!.Identity)).ToList();
        identities.Should().OnlyHaveUniqueItems();
        (identities[0] & identities[1]).Should().Be(ColorSet.Colorless, "the two decks share no colour: between them they cover all five");
        (identities[0] | identities[1]).Should().Be(ColorSet.White | ColorSet.Blue | ColorSet.Black | ColorSet.Red | ColorSet.Green);
    }

    /// <summary>CR 903.5 — 100 cards with the commander, one copy of each
    /// card but basic lands, every card within the commander's colour
    /// identity and legal in the format.</summary>
    [Theory]
    [MemberData(nameof(Decks))]
    public void TheDeck_IsALegalCommanderDeck(string name)
    {
        var deck = BotCommanderDeckCatalog.Get(name);
        (deck.Commanders.Count + deck.Cards.Count).Should().Be(100, "CR 903.5a");
        deck.List.Sum(e => e.Count).Should().Be(100);
        DeckValidator.Check(deck.List, [], GameFormat.Commander, Repo).Select(p => p.Message).Should().BeEmpty();
    }

    /// <summary>#4884 — a player's game plays every card of the deck: each
    /// printed line of each card is proved in a real game, so the deck is one
    /// a player can be offered.</summary>
    [Theory]
    [MemberData(nameof(Decks))]
    public void EveryCardOfTheDeck_IsOneAPlayersGamePlays(string name)
    {
        var deck = BotCommanderDeckCatalog.Get(name);
        deck.Problems(Repo).Select(p => p.Message).Should().BeEmpty();
        deck.DistinctCards.Select(c => CardImplementation.NotProved(c)?.Reason).Where(r => r is not null).Should().BeEmpty();
        BotCommanderDeckCatalog.Available.Should().Contain(deck);
    }

    /// <summary>#4817 — Commander seats more than two (CR 903.2): asked for
    /// such a table, the deck names exactly its cards with a line that names
    /// opponents and has no three-seat proof.</summary>
    [Theory]
    [MemberData(nameof(Decks))]
    public void AtATableOfFour_TheDeckNamesItsCardsNotProvedAtThreeSeats(string name)
    {
        var deck = BotCommanderDeckCatalog.Get(name);
        deck.Problems(Repo, seats: 4).Select(p => p.CardName).Should().BeEquivalentTo(
            deck.DistinctCards.Where(c => ThreeSeatProofs.RefusalOf(c) is not null));
    }

    /// <summary>CR 903.6, 903.7 — a Commander game built from the deck: the
    /// commander face up in the command zone, the other 99 cards in the
    /// library, 40 life.</summary>
    [Theory]
    [MemberData(nameof(Decks))]
    public void ACommanderGame_IsBuiltFromTheDeck(string name)
    {
        var deck = BotCommanderDeckCatalog.Get(name);
        var other = BotCommanderDeckCatalog.All.First(d => d.Name != name);
        using var game = new TestGame(
            format: GameFormat.Commander,
            alice: new(Deck: [.. deck.Cards], Commanders: [.. deck.Commanders]),
            bob: new(Deck: [.. other.Cards], Commanders: [.. other.Commanders]),
            playersGame: true);

        game.Alice.LifeTotal.Should().Be(40, "CR 903.7");
        game.CommandersOf(game.Alice).Select(c => c.Name).Should().Equal(deck.Commanders);
        game.CommandersOf(game.Alice).Should().OnlyContain(c => c.Zone == ZoneType.Command, "CR 903.6");
        game.CommandersOf(game.Alice).Should().OnlyContain(c => game.Game.Commanders.IsCommander(c));
        game.Game.Commanders.Of(game.Alice).Should().HaveCount(deck.Commanders.Count);
        game.Alice.Zones.Library.GetCards().Select(c => c.Name).Should().BeEquivalentTo(deck.Cards);
        game.Alice.Zones.Library.GetCards().Should().HaveCount(99);
    }
}
