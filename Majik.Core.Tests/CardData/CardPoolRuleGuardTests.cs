using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #5428 — the shipped seed holds only cards that <see cref="CardPoolRule"/>
/// keeps, so the loader needs no filter of its own.
/// </summary>
[Trait("Category", "Guard")]
public class CardPoolRuleGuardTests
{
    [Fact]
    public void EveryCardOfThePool_IsLegalOrRestrictedInASupportedFormat()
    {
        var left = EmbeddedCardRepository.Shared.Search(null, false, int.MaxValue)
            .Where(c => !CardPoolRule.Keeps(c.Legalities))
            .Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        left.Should().BeEmpty("a card no supported format lets into a deck is not in the pool "
            + "(run `export-modern-cards --filter-seed <seed>` on the seed)");
    }

    [Theory]
    [InlineData("Chaos Orb")]
    [InlineData("Jeweled Bird")]
    [InlineData("Shahrazad")]
    [InlineData("Worldknit")]
    [InlineData("Power Play")]
    public void ACardEverySupportedFormatBansOrLacks_HasNoRow(string name)
    {
        new EmbeddedCardRepository().GetByName(name).Should().BeNull();
    }

    [Theory]
    [InlineData("Mana Crypt", GameFormat.Commander, CardLegality.Banned)]
    [InlineData("Ancestral Recall", GameFormat.Vintage, CardLegality.Restricted)]
    public void ACardBannedInOneFormatAndLetInElsewhere_Stays(string name, GameFormat format, CardLegality legality)
    {
        var card = new EmbeddedCardRepository().GetByName(name);
        card.Should().NotBeNull();
        card!.LegalityIn(format).Should().Be(legality);
        CardPoolRule.Keeps(card.Legalities).Should().BeTrue();
    }
}
