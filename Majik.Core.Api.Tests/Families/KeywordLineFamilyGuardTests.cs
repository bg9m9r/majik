using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the guard of the keyword and one-sentence line families
/// (the families of a keyword's or a one-sentence line): each reader takes a whole printed
/// line or nothing, each keyword a family reads has its mechanism proof, and
/// the class inventory is printed from the card data.
/// <see cref="LineFamilyGuardTests.EveryClaim_IsOfACardItsLineProofPlays"/>
/// holds their claims to the cards their theories play.
/// </summary>
[Trait("Category", "Guard")]
public sealed class KeywordLineFamilyGuardTests(ITestOutputHelper output)
{
    private static CardEntity Card(string name) =>
        EmbeddedCardRepository.Shared.GetByName(name) ?? throw new InvalidOperationException(name);

    [Theory]
    [InlineData("Cycling {2}", "{2}")]
    [InlineData("Cycling {1}{U}", "{1}{U}")]
    [InlineData("Cycling {U/B}", "{U/B}")]
    [InlineData("Cycling {G}{U}{R}", "{G}{U}{R}")]
    [InlineData("Cycling {2} ({2}, Discard this card: Draw a card.)", "{2}")]
    [InlineData("Cycling—Pay 2 life.", "pay 2 life")]
    public void TheCyclingReader_TakesAWholeLine(string line, string parameters) =>
        CyclingLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("Islandcycling {1}")]                                   // typecycling searches (CR 702.29e)
    [InlineData("Swampcycling {2}, mountaincycling {2}")]
    [InlineData("Basic landcycling {1}{G}")]
    [InlineData("Cycling {2}, Sacrifice a land.")]
    [InlineData("Cycling abilities you activate cost up to {2} less to activate.")]
    [InlineData("When you cycle this card, draw a card.")]
    [InlineData("cycling {2}")]                                         // not as printed
    [InlineData("Cycling")]
    [InlineData("(Cycling {2})")]                                       // reminder text is no line
    [InlineData("Each land card in your hand has cycling {2}.")]
    public void TheCyclingReader_LeavesAnythingElse(string line) =>
        CyclingLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("Darksteel Citadel", "Indestructible")]
    [InlineData("Darksteel Citadel", "Indestructible (Effects that say \"destroy\" don't destroy this land.)")]
    [InlineData("Ulamog, the Ceaseless Hunger", "Indestructible")]
    public void TheIndestructibleReader_TakesAWholeLineOnAPermanentCard(string card, string line) =>
        IndestructibleLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be("this");

    [Theory]
    [InlineData("Darksteel Citadel", "Indestructible, flying")]
    [InlineData("Darksteel Citadel", "Flying, indestructible")]
    [InlineData("Darksteel Citadel", "indestructible")]
    [InlineData("Darksteel Citadel", "Equipped creature has indestructible.")]
    [InlineData("Darksteel Citadel", "Target creature gains indestructible until end of turn.")]
    [InlineData("Darksteel Citadel", "This creature has indestructible as long as it has a divinity counter on it.")]
    [InlineData("Lightning Bolt", "Indestructible")]                    // not a permanent card
    public void TheIndestructibleReader_LeavesAnythingElse(string card, string line) =>
        IndestructibleLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Glistener Elf", "Infect")]
    [InlineData("Glistener Elf", "Infect (This creature deals damage to creatures in the form of -1/-1 counters and to players in the form of poison counters.)")]
    public void TheInfectReader_TakesAWholeLineOnACreatureCard(string card, string line) =>
        InfectLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be("this");

    [Theory]
    [InlineData("Glistener Elf", "Flying, infect")]
    [InlineData("Glistener Elf", "Infect, trample")]
    [InlineData("Glistener Elf", "infect")]
    [InlineData("Glistener Elf", "Toxic 1")]
    [InlineData("Glistener Elf", "Wither")]
    [InlineData("Glistener Elf", "Equipped creature has infect.")]
    [InlineData("Glistener Elf", "Creatures you control have infect.")]
    [InlineData("Grafted Exoskeleton", "Infect")]                       // not a creature card
    [InlineData("Lightning Bolt", "Infect")]
    public void TheInfectReader_LeavesAnythingElse(string card, string line) =>
        InfectLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Ambush Viper", "Flash")]
    [InlineData("Cast Out", "Flash")]
    [InlineData("Ambush Viper", "Flash (You may cast this spell any time you could cast an instant.)")]
    public void TheFlashReader_TakesAWholeLineOnAPermanentCard(string card, string line) =>
        FlashLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be("this");

    [Theory]
    [InlineData("Ambush Viper", "Flash, flying")]
    [InlineData("Ambush Viper", "Flying, flash")]
    [InlineData("Ambush Viper", "flash")]
    [InlineData("Ambush Viper", "Flashback {2}{R}")]
    [InlineData("Ambush Viper", "You may cast Spirit spells as though they had flash.")]
    [InlineData("Ambush Viper", "You may cast this spell as though it had flash if you pay {2} more to cast it.")]
    [InlineData("Lightning Bolt", "Flash")]                             // an instant needs no flash
    [InlineData("Forest", "Flash")]                                     // a land is not cast
    public void TheFlashReader_LeavesAnythingElse(string card, string line) =>
        FlashLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Equip {2}", "{2}")]
    [InlineData("Equip {0}", "{0}")]
    [InlineData("Equip {1}{R}", "{1}{R}")]
    [InlineData("Equip {2}{W}{W}", "{2}{W}{W}")]
    [InlineData("Equip {1} ({1}: Attach to target creature you control. Equip only as a sorcery.)", "{1}")]
    public void TheEquipReader_TakesAWholeLine(string line, string parameters) =>
        EquipLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("Equip abilities you activate that target this creature cost {3} less to activate.")]
    [InlineData("Equip legendary creature {3}")]
    [InlineData("Equip—Discard a card.")]
    [InlineData("Equip {2}, Pay 2 life")]
    [InlineData("equip {2}")]
    [InlineData("Equip")]
    [InlineData("Equipped creature gets +2/+0.")]
    [InlineData("{B}{B}: Attach this Equipment to target creature you control.")]
    [InlineData("Reconfigure {2}")]
    [InlineData("Fortify {3}")]
    public void TheEquipReader_LeavesAnythingElse(string line) =>
        EquipLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("Elvish Visionary", "When this creature enters, draw a card.")]
    [InlineData("Prophetic Prism", "When this artifact enters, draw a card.")]
    [InlineData("Spreading Seas", "When this Aura enters, draw a card.")]
    [InlineData("Omnath, Locus of Creation", "When Omnath enters, draw a card.")]
    public void TheEntersDrawReader_TakesAWholeLineOnAPermanentCard(string card, string line) =>
        EntersDrawLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be("1");

    [Theory]
    [InlineData("Elvish Visionary", "When this creature enters, draw two cards.")]
    [InlineData("Elvish Visionary", "When this creature enters, draw a card, then discard a card.")]
    [InlineData("Elvish Visionary", "When this creature enters, you may draw a card.")]
    [InlineData("Elvish Visionary", "When this creature enters, each player draws a card.")]
    [InlineData("Elvish Visionary", "When this creature enters, target player draws a card.")]
    [InlineData("Elvish Visionary", "When this creature enters or dies, draw a card.")]
    [InlineData("Elvish Visionary", "When this creature dies, draw a card.")]
    [InlineData("Elvish Visionary", "Whenever a creature enters, draw a card.")]
    [InlineData("Elvish Visionary", "Whenever another creature you control enters, draw a card.")]
    [InlineData("Elvish Visionary", "When Omnath enters, draw a card.")]   // another card's name
    [InlineData("Elvish Visionary", "This land enters tapped. When it enters, draw a card.")]
    [InlineData("Opt", "When this creature enters, draw a card.")]         // not a permanent card
    public void TheEntersDrawReader_LeavesAnythingElse(string card, string line) =>
        EntersDrawLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Giant Growth", "Target creature gets +3/+3 until end of turn.", "+3/+3")]
    [InlineData("Giant Growth", "Target creature gets +2/+0 until end of turn.", "+2/+0")]
    [InlineData("Disfigure", "Target creature gets \u22122/\u22122 until end of turn.", "-2/-2")]
    [InlineData("Disfigure", "Target creature gets -2/-2 until end of turn.", "-2/-2")]
    [InlineData("Giant Growth", "Target creature gets +3/\u22123 until end of turn.", "+3/-3")]
    [InlineData("Monstrous Growth", "Target creature gets +4/+4 until end of turn.", "+4/+4")]
    public void TheTargetCreatureGetsReader_TakesAWholeLineOnAnInstantOrSorcery(string card, string line, string parameters) =>
        TargetCreatureGetsLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("Giant Growth", "Target creature gets +X/+X until end of turn.")]
    [InlineData("Giant Growth", "Target creature gets +3/+3 until end of turn. Draw a card.")]
    [InlineData("Giant Growth", "Target creature gets +3/+3 and gains trample until end of turn.")]
    [InlineData("Giant Growth", "Target creature you control gets +3/+3 until end of turn.")]
    [InlineData("Giant Growth", "Target attacking creature gets +3/+3 until end of turn.")]
    [InlineData("Giant Growth", "Up to two target creatures each get +3/+3 until end of turn.")]
    [InlineData("Giant Growth", "Creatures you control get +3/+3 until end of turn.")]
    [InlineData("Giant Growth", "Target creature gets +3/+3.")]
    [InlineData("Giant Growth", "Target creature gets 3/3 until end of turn.")]
    [InlineData("Glistener Elf", "Target creature gets +3/+3 until end of turn.")]   // not an instant or sorcery
    public void TheTargetCreatureGetsReader_LeavesAnythingElse(string card, string line) =>
        TargetCreatureGetsLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    /// <summary>The mechanism of each keyword a family here reads has its
    /// real-game proof: the keyword is in a row of
    /// <see cref="KeywordEnforcement"/>, which the guard of that table holds
    /// to one <c>[ProvesKeywordMechanism]</c> test each.</summary>
    [Theory]
    [InlineData(KeywordEnforcement.CyclingAbility, "Cycling")]
    [InlineData(KeywordEnforcement.Combat, "Indestructible")]
    [InlineData(KeywordEnforcement.Combat, "Infect")]
    [InlineData(KeywordEnforcement.Timing, "Flash")]
    [InlineData(KeywordEnforcement.EquipAbility, "Equip")]
    public void EveryKeywordAFamilyReads_HasItsMechanismProof(string mechanism, string keyword) =>
        KeywordEnforcement.Rows[mechanism].Should().Contain(keyword);

    /// <summary>The families of a keyword's line and of a one-sentence line that many cards print (#5000).</summary>
    private static readonly IReadOnlyList<WholeLineFamily> KeywordLineFamilies =
        [.. new[] { "cycling", "indestructible", "infect", "flash", "equip", "enters-draw", "target-creature-gets" }
            .Select(FamilyRegistry.LineFamily)];

    [Fact]
    public void EveryFamilyHere_IsListedWithTheOthers() =>
        KeywordLineFamilies.Should().BeSubsetOf(FamilyRegistry.LineFamilies).And.OnlyHaveUniqueItems();

    /// <summary>The class inventory: how many cards print each family's line.</summary>
    [Fact]
    public void Inventory_CardsThatPrintEachFamilysLine()
    {
        var whole = FamilyRegistry.CardsMadeOfFamilies().ToHashSet(StringComparer.Ordinal);
        foreach (var family in KeywordLineFamilies)
        {
            var cards = family.All().Select(l => l.Card).Distinct().ToList();
            output.WriteLine($"{family.Name}: {family.All().Count} lines on {cards.Count} cards with a definition "
                + $"({family.NotYet().Count} not yet; {cards.Count(whole.Contains)} made of families in full)");
            foreach (var (card, why) in family.NotYet()) output.WriteLine($"  not yet: {card}: {why}");
        }
        whole.Should().Contain(["Barren Moor", "Darksteel Citadel", "Glistener Elf", "Elvish Visionary", "Giant Growth", "Disfigure"]);
    }
}
