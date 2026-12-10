using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4677 — legality is per format: a game has a format (Modern unless it says
/// otherwise) and a deck is checked against that format's legality. Malevolent
/// Rumble is banned in Modern and legal in Legacy.
/// </summary>
[Trait("Category", "Guard")]
public class PerFormatLegalityTests
{
    private const string Rumble = "Malevolent Rumble";

    private static readonly ICardRepository Cards = EmbeddedCardRepository.Shared;

    private static readonly DeckListEntry[] RumbleDeck = [new("Forest", 56), new(Rumble, 4)];

    // What the format says of the deck. Whether its cards are proved in a real
    // game (#4884) is another problem of the same check, not asked here.
    private static List<DeckProblem> LegalityProblems(GameFormat format) =>
        DeckCheck.Problems(RumbleDeck, [], format, Cards)
            .Where(p => !(p.Kind == DeckProblemKind.NotPlayable && p.Message.Contains("is not proved in a game yet", StringComparison.Ordinal)))
            .ToList();

    [Fact]
    public void AModernGame_RefusesADeckWithACardBannedInModern()
    {
        using var game = new TestGame();

        var problems = LegalityProblems(game.Game.Options.Format);

        problems.Should().Equal(new DeckProblem(DeckProblemKind.Banned, Rumble, "Malevolent Rumble: banned in Modern"));
    }

    [Fact]
    public async Task ALegacyGame_AcceptsTheSameDeck_AndTheCardIsCast()
    {
        using var game = new TestGame(format: GameFormat.Legacy);

        LegalityProblems(game.Game.Options.Format).Should().BeEmpty();

        var rumble = game.Place(game.Alice, Rumble, ZoneType.Hand);
        game.AddMana(game.Alice, "1G");
        (await game.CastAsync(game.Alice, rumble)).Should().BeTrue();
        await game.ResolveAsync();

        rumble.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.Zones.Battlefield.GetCards().Should().ContainSingle("the Eldrazi Spawn token");
    }

    [Fact]
    public void AFacadeGameCarriesItsFormat_ModernByDefault()
    {
        using var modern = GameFacade.Create("a", "b", Array.Empty<ICard>(), Array.Empty<ICard>(), cardRepo: Cards);
        using var legacy = GameFacade.Create("a", "b", Array.Empty<ICard>(), Array.Empty<ICard>(), cardRepo: Cards,
            format: GameFormat.Legacy);

        modern.Format.Should().Be(GameFormat.Modern);
        legacy.Format.Should().Be(GameFormat.Legacy);
    }

    [Theory]
    [InlineData(Rumble, GameFormat.Modern, DeckProblemKind.Banned)]
    [InlineData(Rumble, GameFormat.Legacy, null)]
    [InlineData(Rumble, GameFormat.Vintage, null)]
    [InlineData(Rumble, GameFormat.Pauper, null)]
    [InlineData(Rumble, GameFormat.Standard, DeckProblemKind.NotLegal)]
    [InlineData(Rumble, GameFormat.Pioneer, DeckProblemKind.NotLegal)]
    [InlineData("Basking Broodscale", GameFormat.Pauper, DeckProblemKind.Banned)]
    [InlineData("Ragavan, Nimble Pilferer", GameFormat.Modern, null)]
    [InlineData("Ragavan, Nimble Pilferer", GameFormat.Legacy, DeckProblemKind.Banned)]
    public void ADeckIsCheckedAgainstTheFormatsLegality(string card, GameFormat format, DeckProblemKind? expected)
    {
        var problems = DeckValidator.Check([new("Forest", 56), new(card, 4)], [], format, Cards);

        problems.Where(p => p.CardName == card).Select(p => (DeckProblemKind?)p.Kind)
            .Should().Equal(expected is null ? [] : [expected]);
    }

    [Theory]
    [InlineData(1, 0, GameFormat.Vintage, null)]
    [InlineData(2, 0, GameFormat.Vintage, DeckProblemKind.Restricted)]
    [InlineData(1, 1, GameFormat.Vintage, DeckProblemKind.Restricted)]
    [InlineData(4, 0, GameFormat.Modern, null)]
    [InlineData(3, 2, GameFormat.Modern, DeckProblemKind.TooManyCopies)]
    public void ARestrictedCardIsOneCopyInMainAndSideboardTogether(
        int main, int side, GameFormat format, DeckProblemKind? expected)
    {
        const string chalice = "Chalice of the Void";

        var problems = DeckValidator.Check(
            [new("Forest", 60 - main), new(chalice, main)],
            side == 0 ? [] : [new(chalice, side)],
            format, Cards);

        problems.Select(p => (DeckProblemKind?)p.Kind).Should().Equal(expected is null ? [] : [expected]);
    }

    [Theory]
    [InlineData("Forest", 60)]
    [InlineData("Snow-Covered Forest", 60)]
    [InlineData("Relentless Rats", 30)]
    [InlineData("Seven Dwarves", 7)]
    [InlineData("Nazgûl", 9)]
    public void SomeCardsMayBeRepeatedPastFour(string card, int copies)
    {
        var deck = copies == 60
            ? new DeckListEntry[] { new(card, copies) }
            : [new("Forest", 60 - copies), new(card, copies)];

        DeckValidator.Check(deck, [], GameFormat.Modern, Cards).Should().BeEmpty();
    }

    [Fact]
    public void EveryCardThatSaysHowManyADeckMayHold_MayBeRepeatedPastFour()
    {
        var cards = Cards.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.OracleText?.Contains("A deck can have", StringComparison.Ordinal) == true)
            .ToList();
        cards.Should().NotBeEmpty();

        foreach (var card in cards)
        {
            DeckValidator.Check([new("Forest", 55), new(card.Name, 5)], [], GameFormat.Vintage, Cards)
                .Should().BeEmpty(card.Name);
        }
    }

    [Fact]
    public void ACardListedByItsFrontFaceAndByItsFullNameIsOneCard()
    {
        var problems = DeckValidator.Check(
            [new("Forest", 55), new("Delver of Secrets", 3), new("Delver of Secrets // Insectile Aberration", 2)],
            [], GameFormat.Modern, Cards);

        problems.Should().ContainSingle().Which.Kind.Should().Be(DeckProblemKind.TooManyCopies);
    }

    /// <summary>Every built-in deck is legal in Modern, main deck and sideboard
    /// together (#4699, #4982): sizes, copy limits (CR 100.2a, 100.4a) and each
    /// card's legality. A seed refresh that bans a card of one of them fails
    /// here, naming the deck and card. A card the engine cannot play yet is no
    /// matter of legality; <see cref="BotDeckAvailability"/> answers that.</summary>
    [Fact]
    public void BuiltInDecks_AreAllLegalInModern()
    {
        var illegal =
            from archetype in BotDeckCatalog.AllArchetypes
            let main = Entries(BotDeckCatalog.Get(archetype))
            let side = Entries(BotDeckCatalog.GetSideboard(archetype))
            from problem in DeckCheck.Problems(main, side, GameFormat.Modern, Cards)
            where problem.Kind is not (DeckProblemKind.NotImplemented or DeckProblemKind.NotPlayable)
            select $"{archetype}: {problem.Message}";

        // As one string, so a failure names every deck and card, not the first ten.
        string.Join('\n', illegal).Should().BeEmpty();

        static DeckListEntry[] Entries(IReadOnlyList<string> names) =>
            names.GroupBy(n => n, StringComparer.Ordinal).Select(g => new DeckListEntry(g.Key, g.Count())).ToArray();
    }
}
