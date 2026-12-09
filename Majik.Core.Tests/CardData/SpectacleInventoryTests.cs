using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// CR 702.118a — every card in the card data whose printed text has a
/// spectacle line gets its spectacle cost read when the deck card is built
/// (PrintedCastCostParser.Spectacle, the parser GameFacade uses), so the cast
/// option is offered for the whole class, not per card. Fails when a card has
/// a spectacle line the parser cannot read.
/// </summary>
[Trait("Category", "Guard")]
public class SpectacleInventoryTests
{
    [Fact]
    public void EverySpectacleCardInTheCardData_HasAReadableSpectacleCost()
    {
        var repo = new EmbeddedCardRepository();
        var spectacleCards = repo.Search(null, false, 100000)
            .Where(c => c.OracleText is { } text && System.Text.RegularExpressions.Regex.IsMatch(
                text.Replace("\r", ""), @"^Spectacle\b", System.Text.RegularExpressions.RegexOptions.Multiline))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

        spectacleCards.Select(c => c.Name).Should().Contain(["Skewer the Critics", "Light Up the Stage"]);
        var unreadable = spectacleCards.Where(c => PrintedCastCostParser.Spectacle(c.OracleText) is null).Select(c => c.Name).ToList();
        unreadable.Should().BeEmpty("every printed spectacle line is read, so every spectacle card is offered its cost");
    }

    [Fact]
    public void CardsWithoutASpectacleLine_HaveNoSpectacleCost()
    {
        // "Spectacle Summit" is a land named Spectacle; its text has no cost.
        var repo = new EmbeddedCardRepository();
        PrintedCastCostParser.Spectacle(repo.GetByName("Spectacle Summit")?.OracleText).Should().BeNull();
        PrintedCastCostParser.Spectacle(repo.GetByName("Lightning Bolt")?.OracleText).Should().BeNull();
    }
}
