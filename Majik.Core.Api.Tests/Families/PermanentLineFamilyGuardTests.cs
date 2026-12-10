using FluentAssertions;
using Majik.Core.CardData;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the guard of the two families of a permanent's own
/// lines, tap-for-mana and enters-tapped: their readers take whole lines
/// only, a claim is made only for a card the line proof plays, and every
/// claimed line has the family's citation in the card's done record. The
/// class inventory is printed from the card data.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PermanentLineFamilyGuardTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("{T}: Add {G}.", "family:tap-for-mana(G)")]
    [InlineData("{T}: Add {C}.", "family:tap-for-mana(C)")]
    [InlineData("{T}: Add {C}{C}.", "family:tap-for-mana(CC)")]
    [InlineData("{T}: Add {R} or {W}.", "family:tap-for-mana(R or W)")]
    [InlineData("{T}: Add {B}, {G}, or {U}.", "family:tap-for-mana(B or G or U)")]
    [InlineData("{T}: Add one mana of any color.", "family:tap-for-mana(any color)")]
    public void TheManaReader_TakesAWholeLine(string line, string citation) =>
        TapForManaLinesInAGameTests.Read("A Card", 1, line)!.Citation.Should().Be(citation).And.NotContain(",");

    [Theory]
    [InlineData("{1}, {T}: Add {U}{B}.")]                                   // another cost
    [InlineData("{T}, Pay 1 life: Add one mana of any color.")]
    [InlineData("{T}, Sacrifice this artifact: Add one mana of any color.")]
    [InlineData("{T}: Add {G} or {U}. This land deals 1 damage to you.")]   // a rider
    [InlineData("{T}: Add {C}. Spend this mana only to cast Eldrazi spells.")]
    [InlineData("{T}: Add {B} for each Swamp you control.")]                // a counted amount
    [InlineData("{T}: Add one mana of any color in your commander's color identity.")]
    [InlineData("{T}: Add one mana of any color that a land an opponent controls could produce.")]
    [InlineData("{T}: Add three mana of any one color.")]
    [InlineData("{T}: Add {G} or {G}.")]
    [InlineData("{T}: Add {X}.")]
    [InlineData("({T}: Add {U} or {B}.)")]                                  // reminder text is no line
    [InlineData("{T}: Add {G}")]
    [InlineData("Lands you control have \"{T}: Add one mana of any color.\"")]
    [InlineData("{T}: Draw a card.")]
    public void TheManaReader_LeavesAnythingElse(string line) =>
        TapForManaLinesInAGameTests.Read("A Card", 1, line).Should().BeNull();

    [Theory]
    [InlineData("This land enters tapped.")]
    [InlineData("This artifact enters tapped.")]
    [InlineData("This creature enters tapped.")]
    public void TheEntersTappedReader_TakesAWholeLine(string line) =>
        EntersTappedLinesInAGameTests.Reads(line).Should().BeTrue();

    [Theory]
    [InlineData("This land enters tapped unless you control two or fewer other lands.")]
    [InlineData("This land enters tapped unless you control a Mountain or a Plains.")]
    [InlineData("If you control two or more other lands, this land enters tapped.")]
    [InlineData("As this land enters, you may pay 2 life. If you don't, it enters tapped.")]
    [InlineData("This land enters tapped. When it enters, draw a card.")]
    [InlineData("Creatures your opponents control enter tapped.")]
    [InlineData("This creature enters tapped and attacking.")]
    [InlineData("This land enters tapped")]
    public void TheEntersTappedReader_LeavesAnythingElse(string line) =>
        EntersTappedLinesInAGameTests.Reads(line).Should().BeFalse();

    /// <summary>A citation in a done record stands for a card the line proof
    /// played: every claim's card is a row of that proof's theory, and no card
    /// listed as not holding yet is claimed.</summary>
    [Fact]
    public void EveryClaim_IsOfACardItsLineProofPlays()
    {
        var mana = TapForManaLinesInAGameTests.PlayedCards;
        TapForManaLinesInAGameTests.Claims().Select(c => c.Item1.Card).Distinct()
            .Should().BeEquivalentTo(mana).And.NotIntersectWith(TapForManaLinesInAGameTests.NotYet.Keys);
        var tapped = EntersTappedLinesInAGameTests.PlayedCards;
        EntersTappedLinesInAGameTests.Claims().Select(c => c.Item1.Card).Distinct()
            .Should().BeEquivalentTo(tapped).And.NotIntersectWith(EntersTappedLinesInAGameTests.NotYet.Keys);

        // A name on a not-yet list is a card the family reads, with its open item.
        TapForManaLinesInAGameTests.NotYet.Keys.Should().BeSubsetOf(TapForManaLinesInAGameTests.All.Select(l => l.Card))
            .And.BeInAscendingOrder(StringComparer.Ordinal);
        EntersTappedLinesInAGameTests.NotYet.Keys.Should().BeSubsetOf(EntersTappedLinesInAGameTests.All.Select(l => l.Card))
            .And.BeInAscendingOrder(StringComparer.Ordinal);
        TapForManaLinesInAGameTests.NotYet.Values.Concat(EntersTappedLinesInAGameTests.NotYet.Values)
            .Should().OnlyContain(v => v.StartsWith('#'), "each names its open item first");
    }

    /// <summary>The class inventory: how many cards print each family's line,
    /// and how many of them the families leave with nothing but line 0 to prove.</summary>
    [Fact]
    public void Inventory_CardsThatPrintEachFamilysLine()
    {
        var mana = TapForManaLinesInAGameTests.All;
        var tapped = EntersTappedLinesInAGameTests.All;
        output.WriteLine($"tap-for-mana: {mana.Count} lines on {mana.Select(l => l.Card).Distinct().Count()} cards with a definition "
            + $"({TapForManaLinesInAGameTests.NotYet.Count} not yet)");
        output.WriteLine($"enters-tapped: {tapped.Count} lines on {tapped.Select(l => l.Card).Distinct().Count()} cards with a definition "
            + $"({EntersTappedLinesInAGameTests.NotYet.Count} not yet)");
        var whole = FamilyProofs.CardsMadeOfFamilies().Where(c =>
            mana.Any(l => l.Card == c) || tapped.Any(l => l.Card == c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        output.WriteLine($"made of families in full, with one of these two: {whole.Count} cards");
        mana.Should().NotBeEmpty();
        tapped.Should().NotBeEmpty();
        // The two lines every tapped two-colour land prints are both the families'.
        whole.Should().Contain(["Boros Guildgate", "Opulent Palace", "Temple of Malady", "Llanowar Elves", "Worn Powerstone"]);
        CardRecords.FamilyProofPrefix.Should().Be("family:");
    }
}
