using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Rules;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4766 — the Commander deck rules (CR 903.3 to 903.5, 702.124, 903.11a).
/// Each test breaks one rule in an otherwise legal deck and reads the one
/// problem the check reports. Partner variants the pool has no card of use a
/// synthetic row.
/// </summary>
[Trait("Category", "Guard")]
public class CommanderDeckRulesTests
{
    private const GameFormat Commander = GameFormat.Commander;

    private const string Azusa = "Azusa, Lost but Seeking";      // {2}{G}
    private const string Krrik = "K'rrik, Son of Yawgmoth";      // mono black
    private const string Ragavan = "Ragavan, Nimble Pilferer";   // mono red
    private const string Parhelion = "Parhelion II";             // legendary Vehicle, mono white
    private const string ZarOjanen = "Zar Ojanen, Scion of Efrava"; // green-white Cat
    private const string Kenrith = "Kenrith, the Returned King"; // five colours by its rules text
    private const string Evie = "Evie Frye";                     // blue, partner with Jacob Frye
    private const string Jacob = "Jacob Frye";                   // black, partner with Evie Frye
    private const string Kaheera = "Kaheera, the Orphanguard";   // green-white companion

    private static readonly SyntheticCards Cards = new(
        Legend("Test Partner Red", "{R}", "Partner (You can have two commanders if both have partner.)", "R"),
        Legend("Test Partner Green", "{G}", "Trample\nPartner (You can have two commanders if both have partner.)", "G"),
        Legend("Test Friend Blue", "{U}", "Friends forever (You can have two commanders if both have friends forever.)", "U"),
        Legend("Test Friend White", "{W}", "Flying, friends forever", "W"),
        Legend("Test Survivor Red", "{R}", "Partner—Survivors (You can have two commanders if both have this ability.)", "R"),
        Legend("Test Survivor Green", "{G}", "Partner—Survivors (You can have two commanders if both have this ability.)", "G"),
        Legend("Test Father Green", "{G}", "Partner—Father & Son (You can have two commanders if both have this ability.)", "G"),
        Legend("Test Lonely Red", "{R}", "Partner with Test Nobody (When this creature enters, target player may search.)", "R"),
        Legend("Test Adventurer Green", "{G}", "Choose a Background (You can have a Background as a second commander.)", "G"),
        Row("Test Background Red", "{R}", "Legendary Enchantment — Background",
            "Commander creatures you own have haste.", "R"),
        Legend("Test Companion Red", "{R}", "Doctor's companion (You can have two commanders if the other is the Doctor.)", "R"),
        Row("Test Doctor Blue", "{U}", "Legendary Creature — Time Lord Doctor", "Flying", "U", power: "2"),
        Row("Test Doctor Scientist", "{U}", "Legendary Creature — Time Lord Doctor Scientist", "Flying", "U", power: "2"),
        Row("Test Walker Green", "{G}", "Legendary Planeswalker — Test",
            "+1: Draw a card.\nTest Walker Green can be your commander.", "G"),
        Row("Yorion, Sky Nomad", "{3}{W/U}{W/U}", "Legendary Creature — Bird Serpent",
            "Companion — Your starting deck contains at least twenty cards more than the minimum deck size. "
            + "(If this card is your chosen companion, you may put it into your hand from outside the game "
            + "for {3} as a sorcery.)\nFlying", "UW", power: "4"));

    // ----- legal decks -----

    [Fact]
    public void ADeckWithOneCommanderAnd99CardsInsideItsIdentityIsLegal()
    {
        // A Commander game seats a commander per player (CR 903.6).
        using var game = new TestGame(format: Commander,
            alice: new(Commanders: [Azusa]), bob: new(Commanders: [Azusa]));

        DeckValidator.Check(Deck(Azusa, []), [], game.Game.Options.Format, Cards).Should().BeEmpty();
    }

    [Fact]
    public void ADeckWithAPartnerPairIsLegal_AndItsIdentityIsTheTwoCombined()
    {
        var deck = new DeckListEntry[] { Cmd(Evie), Cmd(Jacob), new("Island", 49), new("Swamp", 49) };

        Check(deck).Should().BeEmpty("CR 702.124b: 100 cards with both commanders; 702.124c: blue and black");
    }

    // ----- CR 903.5a: exactly 100 cards -----

    [Theory]
    [InlineData(98)]
    [InlineData(100)]
    public void TheDeckHasExactly100CardsWithItsCommander(int forests)
    {
        var problem = Check([Cmd(Azusa), new("Forest", forests)]).Should().ContainSingle().Subject;

        problem.Kind.Should().Be(DeckProblemKind.DeckSize);
        problem.Message.Should().Be(
            $"deck has {forests + 1} cards; a Commander deck has exactly 100, commanders included (CR 903.5a)");
    }

    // ----- CR 903.5b: one card of each name -----

    [Fact]
    public void TwoCardsOfOneNameAreRefused_AndTheCardIsNamed()
    {
        var problem = Check(Deck(Azusa, [new("Llanowar Elves", 2)])).Should().ContainSingle().Subject;

        problem.Should().BeEquivalentTo(new { Kind = DeckProblemKind.TooManyCopies, CardName = "Llanowar Elves" });
        problem.Message.Should().StartWith("Llanowar Elves: 2 copies (max 1)").And.Contain("CR 903.5b");
    }

    [Fact]
    public void BasicLandsMayRepeat_SnowBasicsToo()
    {
        Check(Deck(Azusa, [new("Snow-Covered Forest", 40), new("Wastes", 9)])).Should().BeEmpty();
    }

    [Theory]
    [InlineData(Krrik, "Swamp", "Relentless Rats", 30, null)]
    [InlineData(Krrik, "Swamp", "Shadowborn Apostle", 45, null)]
    [InlineData(Krrik, "Swamp", "Rat Colony", 2, null)]
    [InlineData(Ragavan, "Mountain", "Seven Dwarves", 7, null)]
    [InlineData(Ragavan, "Mountain", "Seven Dwarves", 8, "Seven Dwarves: 8 copies (max 7)")]
    [InlineData(Krrik, "Swamp", "Nazgûl", 9, null)]
    [InlineData(Krrik, "Swamp", "Nazgûl", 10, "Nazgûl: 10 copies (max 9)")]
    public void ACardWhoseOwnTextAllowsMoreMayRepeat_UpToWhatItSays(
        string commander, string land, string card, int copies, string? refusal)
    {
        var problems = Check(Deck(commander, [new(card, copies)], land));

        if (refusal is null) problems.Should().BeEmpty();
        else problems.Should().ContainSingle().Which.Message.Should().StartWith(refusal);
    }

    // ----- CR 903.4, 903.5c: colour identity -----

    [Theory]
    // A mana symbol in the cost.
    [InlineData(Azusa, "Forest", "Lightning Bolt", "{R}")]
    // CR 903.4: a hybrid symbol is both its colours.
    [InlineData(Azusa, "Forest", "Kitchen Finks", "{W}{G}")]
    [InlineData(Parhelion, "Plains", "Kitchen Finks", "{W}{G}")]
    // A Phyrexian symbol has its colour.
    [InlineData(Azusa, "Forest", "Dismember", "{B}")]
    // Mana symbols in the rules text.
    [InlineData(Azusa, "Forest", "Noble Hierarch", "{W}{U}{G}")]
    // CR 903.4d: the back face's colour indicator.
    [InlineData(Parhelion, "Plains", "Archangel Avacyn // Avacyn, the Purifier", "{W}{R}")]
    // CR 903.4d: an adventure's cost.
    [InlineData(Krrik, "Swamp", "Callous Sell-Sword // Burn Together", "{B}{R}")]
    public void ACardOutsideTheCommandersIdentityIsRefused(string commander, string land, string card, string identity)
    {
        var problem = Check(Deck(commander, [new(card, 1)], land)).Should().ContainSingle().Subject;

        problem.Should().BeEquivalentTo(new { Kind = DeckProblemKind.ColorIdentity, CardName = card });
        problem.Message.Should().StartWith($"{card}: colour identity {identity} is outside {commander}'s colour identity")
            .And.EndWith("(CR 903.5c)");
    }

    [Theory]
    [InlineData(ZarOjanen, "Kitchen Finks")]                       // hybrid, both colours inside
    [InlineData(Parhelion, "Blind Obedience")]                     // CR 903.4c: extort's {W/B} is reminder text
    [InlineData(Krrik, "Crypt Ghast")]                             // the same from the black side
    [InlineData(Kenrith, "Omnath, Locus of Creation")]             // a commander's rules text counts
    [InlineData(Azusa, "Malevolent Rumble")]                       // banned in Modern, legal in Commander
    [InlineData(Azusa, "Karn Liberated")]                          // colourless fits every identity
    public void ACardInsideTheCommandersIdentityIsAccepted(string commander, string card)
    {
        var land = commander switch { Parhelion => "Plains", Krrik => "Swamp", _ => "Forest" };

        Check(Deck(commander, [new(card, 1)], land)).Should().BeEmpty();
    }

    [Fact]
    public void ACommandersIdentityIncludesTheSymbolsOfItsRulesText()
    {
        // Memnarch costs {7}; its abilities cost blue mana.
        Check(Deck("Memnarch", [], "Island")).Should().BeEmpty();
        Check(Deck("Memnarch", [new("Forest", 1)], "Island")).Should().ContainSingle()
            .Which.Kind.Should().Be(DeckProblemKind.ColorIdentity);
    }

    // ----- CR 903.5d: basic land types -----

    [Theory]
    [InlineData("Island", "Island", "{U}")]
    [InlineData("Snow-Covered Island", "Island", "{U}")]
    [InlineData("Stomping Ground", "Mountain", "{R}")]
    [InlineData("Hallowed Fountain", "Plains and Island", "{W}{U}")]
    public void ACardWithABasicLandTypeOutsideTheIdentityIsRefused(string land, string types, string makes)
    {
        var problem = Check(Deck(Azusa, [new(land, 1)])).Should().ContainSingle().Subject;

        problem.Should().BeEquivalentTo(new { Kind = DeckProblemKind.ColorIdentity, CardName = land });
        problem.Message.Should().Be(
            $"{land}: has the basic land type {types}, which makes {makes}, outside "
            + $"{Azusa}'s colour identity ({{G}}) (CR 903.5d)");
    }

    [Fact]
    public void ALandCreatureWithAForestTypeIsHeldToGreen()
    {
        Check(Deck(Azusa, [new("Dryad Arbor", 1)])).Should().BeEmpty();
        Check(Deck(Krrik, [new("Dryad Arbor", 1)], "Swamp")).Should().ContainSingle()
            .Which.Message.Should().Contain("basic land type Forest").And.EndWith("(CR 903.5d)");
    }

    // ----- CR 903.3: the commander -----

    [Fact]
    public void ADeckThatNamesNoCommanderIsRefused()
    {
        var problem = Check([new("Forest", 100)]).Should().ContainSingle().Subject;

        problem.Kind.Should().Be(DeckProblemKind.Commander);
        problem.Message.Should().StartWith("no commander is named").And.Contain("CR 903.3");
    }

    [Fact]
    public void ThreeCommandersAreRefused()
    {
        var problems = Check([Cmd(Azusa), Cmd(Evie), Cmd(Jacob), new("Forest", 97)]);

        problems.Should().ContainSingle().Which.Message.Should()
            .StartWith($"3 commanders are named ({Azusa}, {Evie}, {Jacob})").And.Contain("702.124g");
    }

    [Theory]
    [InlineData("Llanowar Elves")]   // a creature that is not legendary
    [InlineData("Karn Liberated")]   // legendary, not a creature
    [InlineData("Deep Space 9")]     // a legendary Spacecraft with no power/toughness box
    [InlineData("Malevolent Rumble")]
    public void ACardThatCannotBeACommanderIsRefused(string card)
    {
        var problems = Check(Deck(card, [], "Forest")).Where(p => p.Kind == DeckProblemKind.Commander).ToList();

        problems.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            CardName = card,
            Message = $"{card}: cannot be a commander; a commander is a legendary creature, a legendary Vehicle, "
                + "a legendary Spacecraft with power and toughness, or a card that says it can be your commander "
                + "(CR 903.3, 903.3a)",
        });
    }

    [Theory]
    [InlineData(Parhelion, "Plains")]                         // a legendary Vehicle
    [InlineData("Dawnsire, Sunstar Dreadnought", "Wastes")]   // a legendary Spacecraft with power and toughness
    [InlineData("Test Walker Green", "Forest")]               // CR 903.3a: says it can be your commander
    [InlineData("Grist, the Hunger Tide", "Forest")]          // a creature card everywhere but the battlefield
    [InlineData("Archangel Avacyn // Avacyn, the Purifier", "Plains")] // judged by its front face
    public void OtherCardsThatMayBeACommander(string commander, string land)
    {
        Check(Deck(commander, [], land)).Should().BeEmpty();
    }

    [Fact]
    public void ACommanderMarkOutsideTheDeckOrInAFormatWithoutCommandersIsAnInvalidEntry()
    {
        DeckValidator.Check(Deck(Azusa, []), [new(Kaheera, 1, IsCommander: true)], Commander, Cards)
            .Should().Contain(p => p.Kind == DeckProblemKind.InvalidEntry && p.CardName == Kaheera);

        DeckValidator.Check([new("Forest", 59), Cmd(Azusa)], [], GameFormat.Modern, Cards)
            .Should().ContainSingle().Which.Message.Should().Be($"{Azusa}: marked as commander, but Modern has no commander");
    }

    // ----- CR 702.124: two commanders -----

    [Theory]
    [InlineData(Evie, Jacob, "Island", "Swamp")]                              // 702.124j: partner with, each names the other
    [InlineData("Test Partner Red", "Test Partner Green", "Mountain", "Forest")]   // 702.124h: partner
    [InlineData("Test Friend Blue", "Test Friend White", "Island", "Plains")]      // 702.124k: friends forever
    [InlineData("Test Survivor Red", "Test Survivor Green", "Mountain", "Forest")] // 702.124i: partner—[text]
    [InlineData("Test Adventurer Green", "Test Background Red", "Forest", "Mountain")] // 702.124m
    [InlineData("Test Background Red", "Test Adventurer Green", "Mountain", "Forest")]
    [InlineData("Test Companion Red", "Test Doctor Blue", "Mountain", "Island")]   // 702.124n
    [InlineData("Test Doctor Blue", "Test Companion Red", "Island", "Mountain")]
    // One real pair of each variant, from the cards #4700 brought into the pool.
    [InlineData("Akroma, Vision of Ixidor", "Alena, Kessig Trapper", "Plains", "Mountain")]  // partner
    [InlineData("Bjorna, Nightfall Alchemist", "Elmar, Ulvenwald Informant", "Island", "Forest")] // Partner—Friends forever
    [InlineData("Ellie, Brick Master", "Joel, Resolute Survivor", "Mountain", "Forest")]     // Partner—Survivors
    [InlineData("Kratos, Stoic Father", "Atreus, Impulsive Son", "Plains", "Island")]        // Partner—Father & son
    [InlineData("Donatello, the Brains", "Michelangelo, the Heart", "Island", "Forest")]     // Partner—Character select
    [InlineData("Abdel Adrian, Gorion's Ward", "Candlekeep Sage", "Plains", "Island")]       // choose a Background
    [InlineData("Adric, Mathematical Genius", "The Fifth Doctor", "Island", "Plains")]       // Doctor's companion
    public void TwoCommandersUnderOnePartnerAbilityAreLegal(string first, string second, string land1, string land2)
    {
        Check([Cmd(first), Cmd(second), new(land1, 49), new(land2, 49)]).Should().BeEmpty();
    }

    [Theory]
    [InlineData(Azusa, Evie)]                                   // one has no partner ability
    [InlineData(Evie, "Test Lonely Red")]                       // partner with, naming someone else
    [InlineData("Test Partner Red", Evie)]                      // 702.124f: partner and partner with do not combine
    [InlineData("Test Partner Red", "Test Friend Blue")]        // nor partner and friends forever
    [InlineData("Test Survivor Red", "Test Father Green")]      // partner—[text] with different text
    [InlineData("Test Survivor Red", "Test Partner Green")]
    [InlineData("Test Partner Red", "Test Background Red")]     // a Background needs "choose a Background"
    [InlineData("Test Companion Red", "Test Doctor Scientist")] // the Doctor has no other creature type
    [InlineData("Test Companion Red", "Test Partner Green")]
    public void TwoCommandersWithoutASharedPartnerAbilityAreRefused(string first, string second)
    {
        var problems = Check([Cmd(first), Cmd(second), new("Wastes", 98)])
            .Where(p => p.Kind == DeckProblemKind.PartnerPair).ToList();

        var problem = problems.Should().ContainSingle().Subject;
        problem.CardName.Should().Be(second);
        problem.Message.Should().StartWith($"{first} and {second}: cannot both be commanders; {first} has ")
            .And.EndWith("(CR 702.124a, 702.124f)");
    }

    [Fact]
    public void ThePairRefusalSaysWhatEachCardHas()
    {
        Check([Cmd(Azusa), Cmd(Evie), new("Forest", 49), new("Island", 49)]).Should().ContainSingle()
            .Which.Message.Should().Be(
                $"{Azusa} and {Evie}: cannot both be commanders; {Azusa} has no partner ability, "
                + $"{Evie} has \"partner with Jacob Frye\". Two commanders need the same partner ability, and "
                + "different partner abilities do not combine (CR 702.124a, 702.124f)");
    }

    [Fact]
    public void ABackgroundAloneIsNotACommander()
    {
        Check(Deck("Test Background Red", [], "Mountain")).Should().ContainSingle()
            .Which.Message.Should().Contain("CR 702.124m");
    }

    [Fact]
    public void ABackgroundBesideACardWithoutChooseABackground_IsToldWhatItNeeds()
    {
        Check([Cmd("Test Partner Red"), Cmd("Test Background Red"), new("Mountain", 98)])
            .Should().ContainSingle(p => p.Kind == DeckProblemKind.Commander)
            .Which.Message.Should().StartWith("Test Background Red: a Background is a commander only as the second")
            .And.EndWith("(CR 702.124m)");
    }

    [Fact]
    public void ACardOutsideThePairsCombinedIdentityIsRefused()
    {
        var problem = Check([Cmd(Evie), Cmd(Jacob), new("Island", 49), new("Swamp", 48), new("Lightning Bolt", 1)])
            .Should().ContainSingle().Subject;

        problem.Message.Should().Be(
            "Lightning Bolt: colour identity {R} is outside the combined colour identity of "
            + $"{Evie} and {Jacob} ({{U}}{{B}}) (CR 903.5c)");
    }

    // ----- banned cards: the seed's commander legality -----

    [Fact]
    public void EveryCardTheSeedBansInCommanderIsRefused_InTheDeckAndAsTheCommander()
    {
        var banned = Cards.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.LegalityIn(Commander) == CardLegality.Banned).ToList();
        banned.Select(c => c.Name).Should().Contain(["Griselbrand", "Primeval Titan", "Emrakul, the Aeons Torn"]);

        foreach (var card in banned)
        {
            // A banned Conspiracy is reported a second time: it is no card of a deck.
            Check([Cmd(Kenrith), new(card.Name, 1), new("Forest", 98)])
                .Where(p => !(p.Kind == DeckProblemKind.NotADeckCard && card.TypeLine!.Contains("Conspiracy")))
                .Should().ContainSingle(card.Name).Which.Should().BeEquivalentTo(
                    new DeckProblem(DeckProblemKind.Banned, card.Name, $"{card.Name}: banned in Commander"));
        }

        Check(Deck("Griselbrand", [], "Swamp")).Should().ContainSingle()
            .Which.Kind.Should().Be(DeckProblemKind.Banned);
    }

    [Fact]
    public void LegalityIsReadForTheFormat_ACardBannedElsewhereIsNotBannedHere()
    {
        Cards.GetByName("Malevolent Rumble")!.LegalityIn(GameFormat.Modern).Should().Be(CardLegality.Banned);
        Cards.GetByName("Malevolent Rumble")!.LegalityIn(Commander).Should().Be(CardLegality.Legal);
        Cards.GetByName("Griselbrand")!.LegalityIn(GameFormat.Modern).Should().Be(CardLegality.Legal);
    }

    /// <summary>#4882 — banned in Commander, whatever Vintage says: Mana
    /// Crypt is restricted there and Dockside Extortionist is legal.</summary>
    [Theory]
    [InlineData(Azusa, "Forest", "Mana Crypt", CardLegality.Restricted)]
    [InlineData(Ragavan, "Mountain", "Dockside Extortionist", CardLegality.Legal)]
    public void ACardCommanderBansIsRefused_WhateverVintageSays(
        string commander, string land, string card, CardLegality inVintage)
    {
        Cards.GetByName(card)!.LegalityIn(GameFormat.Vintage).Should().Be(inVintage);

        Check(Deck(commander, [new(card, 1)], land)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new DeckProblem(DeckProblemKind.Banned, card, $"{card}: banned in Commander"));
        DeckCheck.Problems(Deck(commander, [new(card, 1)], land), [], Commander, Cards)
            .Should().Contain(p => p.Kind == DeckProblemKind.Banned && p.CardName == card);
    }

    /// <summary>#4882 — Sol Ring is restricted in Vintage and banned in
    /// Legacy; Commander allows it, and the client's check has nothing to say.</summary>
    [Fact]
    public void ACardCommanderAllowsIsAccepted_ThoughVintageRestrictsIt()
    {
        var solRing = Cards.GetByName("Sol Ring")!;
        solRing.LegalityIn(GameFormat.Vintage).Should().Be(CardLegality.Restricted);
        solRing.LegalityIn(GameFormat.Legacy).Should().Be(CardLegality.Banned);
        solRing.LegalityIn(Commander).Should().Be(CardLegality.Legal);

        var deck = Deck(Azusa, [new("Sol Ring", 1)]);
        Check(deck).Should().BeEmpty();
        // Sol Ring is proved in a real game; whether the rest of the deck is (#4884) is not asked here.
        DeckCheck.Problems(deck, [], Commander, Cards).Should().NotContain(p => p.CardName == "Sol Ring");
        DeckCheck.Problems(deck, [], Commander, Cards).Should().OnlyContain(p => p.Kind == DeckProblemKind.NotPlayable);
    }

    // ----- #4882: the cards only Commander has -----

    private static List<CardEntity> OnlyCommanderHas() =>
        Cards.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.LegalityIn(Commander) != CardLegality.NotLegal
                && c.LegalityIn(GameFormat.Modern) == CardLegality.NotLegal
                && c.LegalityIn(GameFormat.Legacy) == CardLegality.NotLegal
                && c.LegalityIn(GameFormat.Vintage) == CardLegality.NotLegal)
            .ToList();

    [Fact]
    public void ACardOnlyCommanderHasIsInThePool_AndIsRefusedWhileItHasNoDefinition()
    {
        var onlyCommander = OnlyCommanderHas();
        onlyCommander.Select(c => c.Name).Should().Contain(["Arzakon", "Balloon Stand"]);

        // The rows came with a refresh (NewCards, #4633): none is playable
        // before it has a card definition.
        var awaiting = onlyCommander.Where(c => !c.IsImplemented).ToList();
        awaiting.Should().NotBeEmpty();
        awaiting.Should().OnlyContain(c => c.JoinedPool != null);
        foreach (var card in awaiting)
        {
            DeckCheck.Problems([Cmd(Kenrith), new(card.Name, 1), new("Forest", 98)], [], Commander, Cards)
                .Should().Contain(p => p.Kind == DeckProblemKind.NotImplemented && p.CardName == card.Name);
        }
    }

    /// <summary>CR 717.2 — an Attraction card belongs to an Attraction deck:
    /// it is none of the 100, in the engine's check and in the client's.</summary>
    [Fact]
    public void AnAttractionCardIsNoCardOfTheDeck()
    {
        var attractions = Cards.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.TypeLine!.Contains("Attraction")).ToList();
        attractions.Should().HaveCount(22).And.Contain(c => c.Name == "Balloon Stand");

        foreach (var card in attractions)
        {
            DeckListEntry[] deck = [Cmd(Kenrith), new(card.Name, 1), new("Forest", 98)];
            Check(deck).Should().ContainSingle(card.Name)
                .Which.Should().BeEquivalentTo(new { Kind = DeckProblemKind.NotADeckCard, CardName = card.Name });
            DeckCheck.Problems(deck, [], Commander, Cards)
                .Should().Contain(p => p.Kind == DeckProblemKind.NotADeckCard && p.CardName == card.Name);
        }

        Check([Cmd(Kenrith), new("Balloon Stand", 1), new("Forest", 98)]).Single().Message.Should().Be(
            "Balloon Stand: an Attraction card is not part of a deck; it belongs to an Attraction deck (CR 717.2)");
    }

    /// <summary>CR 123.2 — "Sticker sheets are not cards and have no
    /// characteristics": the pool has no row for one, though the input calls
    /// it legal in Commander. So no deck holds one, and its name is no card
    /// name a player may choose (CR 201.4), where an Attraction's is.</summary>
    [Fact]
    public void AStickerSheetIsNoCard_SoThePoolHasNone()
    {
        const string sheet = "Ancestral Hot Dog Minotaur";

        Cards.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Should().NotContain(c => c.TypeLine == "Stickers");
        Cards.GetByName(sheet).Should().BeNull();

        DeckListEntry[] deck = [Cmd(Kenrith), new(sheet, 1), new("Forest", 98)];
        Check(deck).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Kind = DeckProblemKind.UnknownCard, CardName = sheet });
        DeckCheck.Problems(deck, [], Commander, Cards)
            .Should().Contain(p => p.Kind == DeckProblemKind.UnknownCard && p.CardName == sheet);

        CardNameChoice.IsNameable(sheet, nonlandOnly: false).Should().BeFalse();
        CardNameChoice.IsNameable("Balloon Stand", nonlandOnly: false).Should().BeTrue();
    }

    // ----- CR 903.5e, 702.139b, 903.11a: no sideboard, one companion -----

    [Fact]
    public void ASideboardIsRefused()
    {
        DeckValidator.Check(Deck(Azusa, []), [new("Llanowar Elves", 1), new("Kitchen Finks", 1)], Commander, Cards)
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new
            {
                Kind = DeckProblemKind.Sideboard,
                Message = "2 cards are outside the deck; Commander has no sideboard, and at most one companion "
                    + "may be outside the deck (CR 903.5e, 103.2b)",
            });
    }

    [Fact]
    public void OneCardOutsideTheDeckThatIsNotACompanionIsRefused()
    {
        DeckValidator.Check(Deck(Azusa, []), [new("Llanowar Elves", 1)], Commander, Cards)
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new
            {
                Kind = DeckProblemKind.Sideboard,
                CardName = "Llanowar Elves",
            });
    }

    [Fact]
    public void ACompanionWhoseConditionTheDeckMeetsIsAccepted()
    {
        DeckValidator.Check(Deck(ZarOjanen, [new("Savannah Lions", 1)]), [new(Kaheera, 1)], Commander, Cards)
            .Should().BeEmpty("the commander and Savannah Lions are Cats");
    }

    [Fact]
    public void ACompanionsConditionIsCheckedAgainstTheDeck()
    {
        DeckValidator.Check(Deck(ZarOjanen, [new("Watchwolf", 1)]), [new(Kaheera, 1)], Commander, Cards)
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new
            {
                Kind = DeckProblemKind.Companion,
                CardName = Kaheera,
                Message = $"{Kaheera}: the deck, commanders included, does not meet its companion condition "
                    + "\"Each creature card in your starting deck is a Cat, Elemental, Nightmare, Dinosaur, or "
                    + "Beast card.\" (CR 702.139b)",
            });
    }

    [Fact]
    public void ACompanionsConditionCountsTheCommander()
    {
        // CR 702.139b: Trostani is a Dryad, and is part of the starting deck.
        DeckValidator.Check(Deck("Trostani, Selesnya's Voice", []), [new(Kaheera, 1)], Commander, Cards)
            .Should().ContainSingle().Which.Kind.Should().Be(DeckProblemKind.Companion);
    }

    [Fact]
    public void ACompanionOutsideTheCommandersIdentityIsRefused()
    {
        // Azusa is no Cat either, so the condition is reported beside it.
        DeckValidator.Check(Deck(Azusa, []), [new(Kaheera, 1)], Commander, Cards)
            .Should().ContainSingle(p => p.Kind == DeckProblemKind.ColorIdentity).Which.Message.Should().Be(
                $"{Kaheera}: colour identity {{W}}{{G}} is outside {Azusa}'s colour identity ({{G}}) (CR 903.11a)");
    }

    [Fact]
    public void ACompanionWithTheNameOfACardOfTheDeckIsRefused()
    {
        DeckValidator.Check(Deck(ZarOjanen, [new(Kaheera, 1)]), [new(Kaheera, 1)], Commander, Cards)
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new
            {
                Kind = DeckProblemKind.TooManyCopies,
                CardName = Kaheera,
            }).And.Match<DeckProblem>(p => p.Message.Contains("903.11a"));
    }

    [Fact]
    public void ACompanionThatNeedsTwentyCardsOverTheMinimumCanNeverBeMet()
    {
        // The minimum Commander deck is 100 cards and so is the maximum.
        DeckValidator.Check(Deck(Kenrith, []), [new("Yorion, Sky Nomad", 1)], Commander, Cards)
            .Should().ContainSingle().Which.Kind.Should().Be(DeckProblemKind.Companion);
    }

    [Fact]
    public void ACompanionWhoseConditionTheEngineDoesNotKnowIsRefused_NotAssumedMet()
    {
        DeckValidator.Check(Deck(Kenrith, []), [new("Lutri, the Spellchaser", 1)], Commander, Cards)
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new
            {
                Kind = DeckProblemKind.Companion,
                CardName = "Lutri, the Spellchaser",
            });
    }

    // ----- the client's check -----

    [Fact]
    public void TheDeckCheckReportsCommanderProblemsWithAKindAndTheCard_AndStillAddsUnplayableCards()
    {
        var unimplemented = Cards.Search(null, implementedOnly: false, limit: int.MaxValue)
            .First(c => !c.IsImplemented && c.ColorIdentity == "[\"G\"]" && c.TypeLine.StartsWith("Creature")).Name;

        var problems = DeckCheck.Problems(
            Deck(Azusa, [new("Lightning Bolt", 1), new(unimplemented, 1)]), [], Commander, Cards);

        problems.Should().Contain(p => p.Kind == DeckProblemKind.ColorIdentity && p.CardName == "Lightning Bolt");
        problems.Should().Contain(p => p.Kind == DeckProblemKind.NotImplemented && p.CardName == unimplemented);
    }

    [Fact]
    public void EveryCommanderProblemNamesItsRule()
    {
        var problems = DeckValidator.Check(
            [Cmd(Azusa), Cmd(Evie), new("Island", 1), new("Lightning Bolt", 2), new("Forest", 90)],
            [new("Llanowar Elves", 1), new("Kitchen Finks", 1)], Commander, Cards);

        problems.Select(p => p.Kind).Should().BeEquivalentTo(
        [
            DeckProblemKind.DeckSize, DeckProblemKind.TooManyCopies, DeckProblemKind.PartnerPair,
            DeckProblemKind.ColorIdentity, DeckProblemKind.Sideboard,
        ]);
        problems.Should().OnlyContain(p => p.Message.Contains("(CR "));
    }

    // ----- helpers -----

    private static IReadOnlyList<DeckProblem> Check(DeckListEntry[] deck) =>
        DeckValidator.Check(deck, [], Commander, Cards);

    private static DeckListEntry Cmd(string name) => new(name, 1, IsCommander: true);

    /// <summary>A 100-card deck: the commander, <paramref name="others"/>, and
    /// basic lands for the rest.</summary>
    private static DeckListEntry[] Deck(string commander, DeckListEntry[] others, string land = "Forest") =>
        [Cmd(commander), .. others, new(land, 99 - others.Sum(e => e.Count))];

    private static CardEntity Legend(string name, string cost, string text, string identity) =>
        Row(name, cost, "Legendary Creature — Human", text, identity, power: "2");

    private static CardEntity Row(
        string name, string cost, string typeLine, string text, string identity, string? power = null) => new()
    {
        Name = name,
        ManaCost = cost,
        TypeLine = typeLine,
        OracleText = text,
        Power = power,
        Toughness = power,
        ColorIdentity = "[" + string.Join(",", identity.Select(c => $"\"{c}\"")) + "]",
        Colors = "[" + string.Join(",", identity.Select(c => $"\"{c}\"")) + "]",
        Legalities = new Dictionary<string, string> { ["commander"] = "legal" },
    };

    /// <summary>The embedded pool plus rows it has no card for.</summary>
    private sealed class SyntheticCards(params CardEntity[] rows) : ICardRepository
    {
        private static readonly ICardRepository Pool = EmbeddedCardRepository.Shared;

        private readonly Dictionary<string, CardEntity> _rows =
            rows.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);

        public CardEntity? GetByName(string name) => _rows.GetValueOrDefault(name) ?? Pool.GetByName(name);

        public IReadOnlyList<CardEntity> Search(
            string? q, bool implementedOnly, int limit, IReadOnlyList<string>? colors = null,
            IReadOnlyList<string>? types = null, IReadOnlyList<int>? cmcBuckets = null) =>
            Pool.Search(q, implementedOnly, limit, colors, types, cmcBuckets);

        public IReadOnlyList<CardEntity> GetByNames(IEnumerable<string> names) =>
            names.Select(GetByName).OfType<CardEntity>().ToList();

        public bool IsImplemented(string name) => Pool.IsImplemented(name);

        public void SetImplemented(string name, bool value) => Pool.SetImplemented(name, value);
    }
}
