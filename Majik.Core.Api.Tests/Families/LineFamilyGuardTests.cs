using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the guard of the families found by a
/// whole-line reader: each reader takes a whole line or
/// nothing, a claim is made only for a card the family's line proof plays,
/// a card listed as not holding yet names its open item, and the class
/// inventory is printed from the card data.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LineFamilyGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = EmbeddedCardRepository.Shared;

    private static WholeLineFamily Counts(string what) => what switch
    {
        "or more other lands" => LandCountEntersTappedLinesInAGameTests.OrMoreOtherLands,
        "or fewer other lands" => LandCountEntersTappedLinesInAGameTests.OrFewerOtherLands,
        _ => LandCountEntersTappedLinesInAGameTests.OrMoreBasicLands,
    };

    private static CardEntity Card(string name) => Repo.GetByName(name) ?? throw new InvalidOperationException(name);

    [Theory]
    [InlineData("Serra Angel", "Flying", "flying")]
    [InlineData("Serra Angel", "Flying, vigilance", "flying;vigilance")]
    [InlineData("Serra Angel", "First strike", "first strike")]
    [InlineData("Serra Angel", "Flying (This creature can't be blocked except by creatures with flying or reach.)", "flying")]
    [InlineData("Serra Angel", "Defender, reach", "defender;reach")]
    [InlineData("Serra Angel", "Flying, first strike, vigilance, trample, haste", "flying;first strike;vigilance;trample;haste")]
    public void TheCombatKeywordReader_TakesAWholeLineOfItsKeywords(string creature, string line, string parameters) =>
        CombatKeywordLinesInAGameTests.Family.ParametersOf(Card(creature), line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("Serra Angel", "Flying, protection from black")]            // a keyword that is not the family's
    [InlineData("Serra Angel", "Flying, first strike, vigilance, trample, haste, protection from black and from red")]
    [InlineData("Serra Angel", "Flying; this creature can block only creatures with flying.")]
    [InlineData("Serra Angel", "flying")]                                   // not as printed
    [InlineData("Serra Angel", "Flying, Vigilance")]
    [InlineData("Serra Angel", "Flying, flying")]
    [InlineData("Serra Angel", "Hexproof")]
    [InlineData("Serra Angel", "Creatures you control have flying.")]
    [InlineData("Serra Angel", "(This creature can't attack.)")]            // reminder text is no line
    [InlineData("Smuggler's Copter", "Flying")]                             // a Vehicle is not a creature card
    [InlineData("Lightning Bolt", "Haste")]
    public void TheCombatKeywordReader_LeavesAnythingElse(string card, string line) =>
        CombatKeywordLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    /// <summary>The mechanism of every keyword the combat family reads has its
    /// real-game proof: the keyword is in the combat row of
    /// <see cref="KeywordEnforcement"/>, which the guard of that table holds
    /// to one <c>[ProvesKeywordMechanism]</c> test each.</summary>
    [Fact]
    public void EveryCombatKeyword_HasItsMechanismProof() =>
        CombatKeywordFamily.Keywords.Should().BeSubsetOf(
            KeywordEnforcement.Rows[KeywordEnforcement.Combat].Select(k => k.ToLowerInvariant()));

    [Theory]
    [InlineData("{1}, {T}: Add {U}{B}.", "1;UB")]
    [InlineData("{1}, {T}: Add {R}{W}.", "1;RW")]
    [InlineData("{1}, {T}: Add one mana of any color.", "1;any color")]
    public void ThePaidManaReader_TakesAWholeLine(string line, string parameters) =>
        PaidManaLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("{T}: Add {U}{B}.")]
    [InlineData("{2}, {T}: Add {U}{B}.")]
    [InlineData("{1}, {T}: Add {U}{B}")]
    [InlineData("{T}: Add one mana of any color.")]
    [InlineData("{2}, {T}: Add one mana of any color.")]
    [InlineData("{1}, {T}: Add one mana of any type.")]
    [InlineData("{1}, {T}: Add two mana of any one color.")]
    [InlineData("{1}, {T}, Sacrifice this artifact: Add one mana of any color.")]
    [InlineData("{1}, {T}: Add one mana of any color. Spend this mana only to cast creature spells.")]
    [InlineData("{1}, {T}, Sacrifice this artifact: Add {U}{B}.")]
    [InlineData("{1}, {T}: Add {U}{B}. Spend this mana only to cast creature spells.")]
    public void ThePaidManaReader_LeavesAnythingElse(string line) =>
        PaidManaLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("{T}: Add {R} or {W}. This land deals 1 damage to you.", "R or W;1")]
    [InlineData("{T}: Add {G} or {U}. This artifact deals 1 damage to you.", "G or U;1")]
    public void ThePainManaReader_TakesAWholeLine(string line, string parameters) =>
        PainManaLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("{T}: Add {R} or {W}.")]
    [InlineData("{T}: Add {R} or {W}. This land deals 2 damage to you.")]
    [InlineData("{T}: Add {R} or {R}. This land deals 1 damage to you.")]
    [InlineData("{T}, Pay 1 life: Add {R} or {W}.")]
    [InlineData("{T}: Add {R} or {W}. This creature deals 1 damage to you.")]
    [InlineData("{T}: Add {R}, {W}, or {U}. This land deals 1 damage to you.")]
    public void ThePainManaReader_LeavesAnythingElse(string line) =>
        PainManaLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("This land enters tapped unless you control a Mountain or a Plains.", "Mountain or Plains")]
    [InlineData("This land enters tapped unless you control an Island or a Swamp.", "Island or Swamp")]
    public void TheCheckLandReader_TakesAWholeLine(string line, string parameters) =>
        EntersTappedUnlessLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("This land enters tapped.")]
    [InlineData("This land enters tapped unless you control two or fewer other lands.")]
    [InlineData("This land enters tapped unless you control two or more basic lands.")]
    [InlineData("This land enters tapped unless you control a Mountain.")]
    [InlineData("This land enters tapped unless you control a Mountain or a Mountain.")]
    [InlineData("This land enters tapped unless you control a legendary creature.")]
    public void TheCheckLandReader_LeavesAnythingElse(string line) =>
        EntersTappedUnlessLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for an Island or Swamp card, put it onto the battlefield, then shuffle.", "Island or Swamp")]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for a Plains or Island card, put it onto the battlefield, then shuffle.", "Plains or Island")]
    public void TheFetchLandReader_TakesAWholeLine(string line, string parameters) =>
        FetchLandLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield, then shuffle.")]
    [InlineData("{T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for an Island or Swamp card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for an Island or Island card, put it onto the battlefield, then shuffle.")]
    [InlineData("{T}, Sacrifice this land: Search your library for an Island or Swamp card, put it onto the battlefield, then shuffle.")]
    [InlineData("Search your library for a Plains, Island, Swamp, or Mountain card, put it onto the battlefield tapped, then shuffle.")]
    public void TheFetchLandReader_LeavesAnythingElse(string line) =>
        FetchLandLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("When this land enters, you gain 1 life.", "1")]
    [InlineData("When this land enters, you gain 2 life.", "2")]
    public void TheLifeGainLandReader_TakesAWholeLine(string line, string parameters) =>
        LandEntersGainLifeLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("When this land enters, you gain X life.")]
    [InlineData("When this land enters, you gain 0 life.")]
    [InlineData("When this land enters, you may gain 1 life.")]
    [InlineData("When this land enters, you gain 1 life and draw a card.")]
    [InlineData("When this land enters, each player gains 1 life.")]
    [InlineData("When this land enters, target player gains 1 life.")]
    [InlineData("When this land enters or leaves the battlefield, you gain 1 life.")]
    [InlineData("When this creature enters, you gain 1 life.")]
    [InlineData("Whenever a land you control enters, you gain 1 life.")]
    [InlineData("You gain 1 life.")]
    public void TheLifeGainLandReader_LeavesAnythingElse(string line) =>
        LandEntersGainLifeLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Fact]
    public void TheBounceLandReader_TakesItsOneLine()
    {
        var read = LandEntersReturnALandLinesInAGameTests.Family;
        read.All().Should().OnlyContain(l => l.Text == LandEntersReturnALandFamily.Line && l.Parameters == "you control");
        read.All().Select(l => l.Card).Should().Contain(["Azorius Chancery", "Boros Garrison", "Simic Growth Chamber"]);
    }

    [Theory]
    [InlineData("When this land enters, return a land you control to its owner's hand")]
    [InlineData("When this land enters, you may return a land you control to its owner's hand.")]
    [InlineData("When this land enters, return target land you control to its owner's hand.")]
    [InlineData("When this land enters, return a nonbasic land you control to its owner's hand.")]
    [InlineData("When this land enters, return a land to its owner's hand.")]
    [InlineData("When this land enters, sacrifice it unless you return a land you control to its owner's hand.")]
    [InlineData("When this creature enters, return a land you control to its owner's hand.")]
    [InlineData("Return a land you control to its owner's hand.")]
    public void TheBounceLandReader_LeavesAnythingElse(string line) =>
        LandEntersReturnALandLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("{W/U}, {T}: Add {W}{W}, {W}{U}, or {U}{U}.", "W/U")]
    [InlineData("{B/G}, {T}: Add {B}{B}, {B}{G}, or {G}{G}.", "B/G")]
    public void TheFilterLandReader_TakesAWholeLine(string line, string parameters) =>
        FilterManaLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("{1}, {T}: Add {W}{W}, {W}{U}, or {U}{U}.")]              // not a hybrid cost
    [InlineData("{W/U}: Add {W}{W}, {W}{U}, or {U}{U}.")]                 // no {T}
    [InlineData("{W/U}, {T}: Add {W}{W}, {W}{U}, or {U}{U}")]
    [InlineData("{W/U}, {T}: Add {W}{W}, {W}{B}, or {B}{B}.")]            // not the cost's colours
    [InlineData("{W/U}, {T}: Add {W}{W}, {U}{U}, or {W}{U}.")]            // not as printed
    [InlineData("{W/W}, {T}: Add {W}{W}, {W}{W}, or {W}{W}.")]
    [InlineData("{W/U}, {T}: Add {W}{U}.")]
    [InlineData("{2/W}, {T}: Add {W}{W}, {W}{U}, or {U}{U}.")]
    [InlineData("{W/U}, {T}, Pay 1 life: Add {W}{W}, {W}{U}, or {U}{U}.")]
    [InlineData("{W/U}, {T}: Add {W}{W}, {W}{U}, or {U}{U}. Spend this mana only to cast creature spells.")]
    public void TheFilterLandReader_LeavesAnythingElse(string line) =>
        FilterManaLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("This land enters tapped unless you control two or more other lands.", "or more other lands", "2")]
    [InlineData("This land enters tapped unless you control two or fewer other lands.", "or fewer other lands", "2")]
    [InlineData("This land enters tapped unless you control two or more basic lands.", "or more basic lands", "2")]
    [InlineData("This land enters tapped unless you control three or more other lands.", "or more other lands", "3")]
    public void TheLandCountReaders_TakeAWholeLine(string line, string what, string parameters) =>
        Counts(what).ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("This land enters tapped unless you control two or fewer other lands.", "or more other lands")]   // another family's
    [InlineData("This land enters tapped unless you control two or more basic lands.", "or more other lands")]
    [InlineData("This land enters tapped unless you control two or more other lands.", "or fewer other lands")]
    [InlineData("This land enters tapped unless you control two or more other lands.", "or more basic lands")]
    [InlineData("This land enters tapped unless you control two or more lands.", "or more other lands")]
    [InlineData("This land enters tapped unless you control 2 or more other lands.", "or more other lands")]     // not as printed
    [InlineData("This land enters tapped unless you control one or more other lands.", "or more other lands")]
    [InlineData("This land enters tapped unless you control two or more other Deserts.", "or more other lands")]
    [InlineData("If you control two or more other lands, this land enters tapped.", "or more other lands")]     // the other threshold's wording
    [InlineData("This land enters tapped unless an opponent controls two or more other lands.", "or more other lands")]
    [InlineData("This land enters tapped unless you control two or more other lands. When it enters, scry 1.", "or more other lands")]
    [InlineData("This land enters tapped unless you control two or fewer other lands", "or fewer other lands")]
    [InlineData("This land enters tapped unless you control two or fewer lands.", "or fewer other lands")]
    [InlineData("This land enters tapped unless you control two or more basic land types.", "or more basic lands")]
    [InlineData("This land enters tapped unless you control two or more other basic lands.", "or more basic lands")]
    [InlineData("This land enters tapped.", "or more basic lands")]
    public void TheLandCountReaders_LeaveAnythingElse(string line, string what) =>
        Counts(what).ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("{T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.", "0;tapped")]
    [InlineData("{1}, {T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.", "1;tapped")]
    public void TheBasicLandSearchReader_TakesAWholeLine(string line, string parameters) =>
        BasicLandSearchLinesInAGameTests.Family.ParametersOf(null, line).Should().Be(parameters);

    [Theory]
    [InlineData("{T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield, then shuffle.")]
    [InlineData("{T}, Sacrifice this land: Search your library for a basic land card, put it into your hand, then shuffle.")]
    [InlineData("{T}, Sacrifice this land: Search your library for a land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("{T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle. Then if you control four or more lands, untap that land.")]
    [InlineData("{T}, Pay 1 life, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("{T}, Sacrifice this artifact: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("{G}, {T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("When this creature enters, you may search your library for a basic land card, put it onto the battlefield tapped, then shuffle.")]
    [InlineData("{T}, Sacrifice this land: Search your library for an Island or Swamp card, put it onto the battlefield tapped, then shuffle.")]
    public void TheBasicLandSearchReader_LeavesAnythingElse(string line) =>
        BasicLandSearchLinesInAGameTests.Family.ParametersOf(null, line).Should().BeNull();

    [Theory]
    [InlineData("Fields of Strife", "{2}{R}{W}, {T}: Surveil 1.", "2RW;1")]
    [InlineData("Ominous Asylum", "{4}, {T}: Surveil 1.", "4;1")]
    [InlineData("Ominous Asylum", "{1}{U}, {T}: Surveil 2.", "1U;2")]
    public void ThePaidSurveilReader_TakesAWholeLineOfALand(string card, string line, string parameters) =>
        PayAndTapToSurveilLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("Ominous Asylum", "{T}: Surveil 1.")]                         // no mana cost
    [InlineData("Ominous Asylum", "{4}: Surveil 1.")]                         // no {T}
    [InlineData("Ominous Asylum", "{4}, {T}: Surveil 1")]
    [InlineData("Ominous Asylum", "{4}, {T}: Surveil 21.")]                   // more than the surveil proof covers
    [InlineData("Ominous Asylum", "{4}, {T}: Surveil X.")]
    [InlineData("Ominous Asylum", "{X}, {T}: Surveil 1.")]
    [InlineData("Ominous Asylum", "{2}{U/B}, {T}: Surveil 1.")]
    [InlineData("Ominous Asylum", "{4}, {T}: Surveil 1, then draw a card.")]
    [InlineData("Ominous Asylum", "{4}, {T}, Sacrifice this land: Surveil 1.")]
    [InlineData("Ominous Asylum", "{4}, {T}: Scry 1.")]
    [InlineData("Ominous Asylum", "{4}, {T}: Surveil 1. Activate only as a sorcery.")]
    [InlineData("Wretched Doll", "{B}, {T}: Surveil 1.")]                     // not a land: summoning sickness is its own proof
    public void ThePaidSurveilReader_LeavesAnythingElse(string card, string line) =>
        PayAndTapToSurveilLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Shock", "Shock deals 2 damage to any target.", "2")]
    [InlineData("Lightning Strike", "Lightning Strike deals 3 damage to any target.", "3")]
    public void TheDamageReader_TakesAWholeLineOfAOneLineSpell(string card, string line, string parameters) =>
        DamageToAnyTargetLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be(parameters);

    [Theory]
    [InlineData("Shock", "Lightning Strike deals 2 damage to any target.")]   // another card's name
    [InlineData("Shock", "Shock deals 2 damage to target creature.")]
    [InlineData("Shock", "Shock deals 2 damage to any target and you gain 2 life.")]
    [InlineData("Shock", "Shock deals X damage to any target.")]
    [InlineData("Fireblast", "Fireblast deals 4 damage to any target.")]      // a card with a second line
    [InlineData("Grim Lavamancer", "Grim Lavamancer deals 2 damage to any target.")] // not an instant or sorcery
    public void TheDamageReader_LeavesAnythingElse(string card, string line) =>
        DamageToAnyTargetLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Disenchant", "Destroy target artifact or enchantment.", "artifact or enchantment")]
    [InlineData("Murder", "Destroy target creature.", "creature")]
    [InlineData("Vindicate", "Destroy target permanent.", "artifact or creature or enchantment or land or planeswalker")]
    [InlineData("Murder", "Destroy target nonland permanent.", "artifact or creature or enchantment or planeswalker")]
    [InlineData("Murder", "Destroy target artifact, enchantment, or planeswalker.", "artifact or enchantment or planeswalker")]
    public void TheDestroyReader_TakesAWholeLineOfCardTypes(string card, string line, string parameters) =>
        DestroyTargetLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be(parameters).And.NotContain(",");

    [Theory]
    [InlineData("Murder", "Destroy target nonblack creature.")]
    [InlineData("Murder", "Destroy target creature with flying.")]
    [InlineData("Murder", "Destroy target tapped creature.")]
    [InlineData("Murder", "Destroy target creature. It can't be regenerated.")]
    [InlineData("Murder", "Destroy target creature or creature.")]
    [InlineData("Murder", "Destroy all creatures.")]
    [InlineData("Murder", "Exile target creature.")]
    public void TheDestroyReader_LeavesAnythingElse(string card, string line) =>
        DestroyTargetLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Counterspell", "Counter target spell.", "any")]
    [InlineData("Negate", "Counter target noncreature spell.", "noncreature")]
    [InlineData("Essence Scatter", "Counter target creature spell.", "creature")]
    [InlineData("Dispel", "Counter target instant spell.", "instant")]
    public void TheCounterReader_TakesAWholeLine(string card, string line, string parameters) =>
        CounterTargetSpellLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be(parameters);

    [Theory]
    [InlineData("Counterspell", "Counter target spell unless its controller pays {3}.")]
    [InlineData("Counterspell", "Counter target red or green spell.")]
    [InlineData("Counterspell", "Counter target spell with mana value 2 or less.")]
    [InlineData("Counterspell", "Counter target activated ability.")]
    [InlineData("Counterspell", "Counter target spell. Draw a card.")]
    [InlineData("Force of Will", "Counter target spell.")]                    // a card with a second line
    public void TheCounterReader_LeavesAnythingElse(string card, string line) =>
        CounterTargetSpellLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Theory]
    [InlineData("Divination", "Draw two cards.", "2")]
    [InlineData("Harmonize", "Draw three cards.", "3")]
    [InlineData("Divination", "Draw a card.", "1")]
    public void TheDrawReader_TakesAWholeLine(string card, string line, string parameters) =>
        DrawCardsLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().Be(parameters);

    [Theory]
    [InlineData("Divination", "Draw X cards.")]
    [InlineData("Divination", "Draw two cards, then discard a card.")]
    [InlineData("Divination", "Target player draws two cards.")]
    [InlineData("Divination", "Each player draws two cards.")]
    [InlineData("Opt", "Draw a card.")]                                       // a card with a second line
    public void TheDrawReader_LeavesAnythingElse(string card, string line) =>
        DrawCardsLinesInAGameTests.Family.ParametersOf(Card(card), line).Should().BeNull();

    [Fact]
    public void TheShockLandReader_TakesItsOneLine()
    {
        var read = PayLifeOrEntersTappedLinesInAGameTests.Family;
        read.All().Should().OnlyContain(l => l.Text == PayLifeOrEntersTappedFamily.Line && l.Parameters == "2");
        read.All().Select(l => l.Card).Should().Contain(["Watery Grave", "Breeding Pool", "Sacred Foundry"]);
    }

    /// <summary>A citation in a done record stands for a card the line proof
    /// played: every claim's card is a row of that family's theory, no card
    /// listed as not holding yet is claimed, and no citation has a comma.</summary>
    [Fact]
    public void EveryClaim_IsOfACardItsLineProofPlays()
    {
        FamilyRegistry.LineFamilies.Select(f => f.Name).Should().OnlyHaveUniqueItems();
        foreach (var family in FamilyRegistry.LineFamilies)
        {
            if (family.ReadsNoLineYet) family.All().Should().BeEmpty($"{family.Name} reads no line yet");
            else family.All().Should().NotBeEmpty($"{family.Name} reads at least one card");
            family.Claims().Select(c => c.Item1.Card).Distinct()
                .Should().BeEquivalentTo(family.PlayedCards(), family.Name).And.NotIntersectWith(family.NotYet().Keys);
            family.Claims().Select(c => c.Citation).Should().OnlyContain(c =>
                family.CitationNames.Any(n => c.StartsWith(CardRecords.FamilyProofPrefix + n + "(", StringComparison.Ordinal)) && !c.Contains(','));
            family.NotYet().Keys.Should().BeInAscendingOrder(StringComparer.Ordinal);
            family.NotYet().Values.Should().OnlyContain(v => v.StartsWith('#'), "each names its open item first");
        }
    }

    /// <summary>A card listed as not holding yet is one the class's families read (a class may play several families).</summary>
    [Fact]
    public void EveryNotYetCard_IsReadByAFamilyOfItsClass()
    {
        foreach (var group in FamilyRegistry.LineFamilies.GroupBy(f => f.NotYet()))
            group.Key.Keys.Should().BeSubsetOf(group.SelectMany(f => f.All()).Select(l => l.Card),
                $"{string.Join(", ", group.Select(f => f.Name))}: an entry names a card the proof would play");
    }

    /// <summary>The class inventory: how many cards print each family's line.</summary>
    [Fact]
    public void Inventory_CardsThatPrintEachFamilysLine()
    {
        var whole = FamilyRegistry.CardsMadeOfFamilies().ToHashSet(StringComparer.Ordinal);
        foreach (var family in FamilyRegistry.LineFamilies)
        {
            var cards = family.All().Select(l => l.Card).Distinct().ToList();
            output.WriteLine($"{family.Name}: {family.All().Count} lines on {cards.Count} cards with a definition "
                + $"({family.NotYet().Count} not yet; {cards.Count(whole.Contains)} made of families in full)");
        }
        output.WriteLine($"made of families in full: {whole.Count} cards");
        whole.Should().Contain(["Serra Angel", "Boros Signet", "Battlefield Forge", "Talisman of Conviction", "Watery Grave",
            "Clifftop Retreat", "Polluted Delta", "Shock", "Disenchant", "Counterspell", "Negate", "Harmonize",
            // #4999 — the land lines.
            "Akoum Refuge", "Radiant Fountain", "Azorius Chancery", "Mystic Gate", "Deathcap Glade", "Blackcleave Cliffs",
            "Canopy Vista", "Evolving Wilds", "Fields of Strife", "Ominous Asylum", "Shimmering Grotto", "Mana Cylix"]);
    }
}
