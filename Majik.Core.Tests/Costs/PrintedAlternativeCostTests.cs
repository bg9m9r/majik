using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// CR 118.9 — the printed "You may [cost] rather than pay this spell's mana
/// cost" is one mechanism (#4804): the line is read from the card's text
/// (<see cref="PrintedAlternativeCostParser"/>) and one cost pays it
/// (<see cref="PrintedAlternativeCost"/>). The class guard holds every pool
/// card that prints such a line to one of two lists: read (and so offered), or
/// unread and refused (#4877).
/// </summary>
[Trait("Category", "Guard")]
public class PrintedAlternativeCostTests
{
    private const string Daze = "You may return an Island you control to its owner's hand rather than pay this spell's mana cost.\nCounter target spell unless its controller pays {1}.";
    private const string Fireblast = "You may sacrifice two Mountains rather than pay this spell's mana cost.\nFireblast deals 4 damage to any target.";
    private const string Foil = "You may discard an Island card and another card rather than pay this spell's mana cost.\nCounter target spell.";
    private const string SnuffOut = "If you control a Swamp, you may pay 4 life rather than pay this spell's mana cost.\nDestroy target nonblack creature. It can't be regenerated.";

    private static PrintedAlternativeCostSpec Read(string text) =>
        PrintedAlternativeCostParser.TryParse(text) ?? throw new Xunit.Sdk.XunitException($"not read: {text}");

    // ---- The grammar ------------------------------------------------------

    [Fact]
    public void Daze_ReturnsAnIsland()
    {
        var spec = Read(Daze);

        spec.Mana.IsZero.Should().BeTrue();
        spec.Life.Should().Be(0);
        spec.Turn.Should().Be(AlternativeCostTurn.Any);
        var part = spec.Parts.Should().ContainSingle().Subject;
        part.Action.Should().Be(AlternativeCostAction.ReturnToHand);
        part.Count.Should().Be(1);
        part.Filter.Subtypes.Should().Equal(CardSubtype.Island);
        spec.Words.Should().Be("Return an Island you control to its owner's hand");
    }

    [Fact]
    public void Fireblast_SacrificesTwoMountains()
    {
        var part = Read(Fireblast).Parts.Should().ContainSingle().Subject;

        part.Action.Should().Be(AlternativeCostAction.Sacrifice);
        part.Count.Should().Be(2);
        part.Filter.Subtypes.Should().Equal(CardSubtype.Mountain);
    }

    [Fact]
    public void Foil_DiscardsAnIslandCardAndAnotherCard()
    {
        var parts = Read(Foil).Parts;

        parts.Should().HaveCount(2);
        parts.Should().OnlyContain(p => p.Action == AlternativeCostAction.Discard && p.Count == 1);
        parts[0].Filter.Subtypes.Should().Equal(CardSubtype.Island);
        parts[1].Filter.Should().Be(new AlternativeCostFilter(), "\"another card\" is any card");
    }

    [Fact]
    public void SnuffOut_PaysFourLife_IfItsCasterControlsASwamp()
    {
        var spec = Read(SnuffOut);

        spec.Life.Should().Be(4);
        spec.Parts.Should().BeEmpty();
        spec.ControlsSubtype.Should().Be(CardSubtype.Swamp);
    }

    [Theory]
    [InlineData("You may exile two green cards from your hand rather than pay this spell's mana cost.", 2, ManaColor.Green, false)]
    [InlineData("You may exile a blue card with mana value X from your hand rather than pay this spell's mana cost.", 1, ManaColor.Blue, true)]
    [InlineData("You may exile a green card with mana value X from your hand rather than pay this spell's mana cost.", 1, ManaColor.Green, true)]
    public void ExileFromHand_ReadsTheCountTheColourAndX(string text, int count, ManaColor color, bool x)
    {
        var spec = Read(text);

        var part = spec.Parts.Should().ContainSingle().Subject;
        part.Action.Should().Be(AlternativeCostAction.ExileFromHand);
        part.Count.Should().Be(count);
        part.Filter.Color.Should().Be(color);
        part.ManaValueIsX.Should().Be(x);
        spec.DeclaresX.Should().Be(x);
        (PrintedAlternativeCost.For(spec) is IAlternativeCostWithX).Should().Be(x, "CR 107.3b — only a cost with X declares it");
    }

    [Fact]
    public void TheWholeGrammar_ConditionsManaLifeAndKinds()
    {
        var abolish = Read("You may discard a Plains card rather than pay this spell's mana cost.");
        abolish.Parts.Should().ContainSingle().Which.Should().Match<AlternativeCostPart>(p =>
            p.Action == AlternativeCostAction.Discard && p.Count == 1 && p.Filter.Subtypes!.SequenceEqual(new[] { CardSubtype.Plains }));
        Read("You may return three Islands you control to their owner's hand rather than pay this spell's mana cost.")
            .Parts.Single().Count.Should().Be(3);

        var force = Read("You may pay 1 life and exile a blue card from your hand rather than pay this spell's mana cost.");
        force.Life.Should().Be(1);
        force.Parts.Should().ContainSingle().Which.Filter.Color.Should().Be(ManaColor.Blue);

        Read("If it's not your turn, you may exile a white card from your hand rather than pay this spell's mana cost.")
            .Turn.Should().Be(AlternativeCostTurn.NotYours);
        Read("If it's your turn, you may sacrifice a Mountain rather than pay this spell's mana cost.")
            .Turn.Should().Be(AlternativeCostTurn.Yours);

        var borderpost = Read("You may pay {1} and return a basic land you control to its owner's hand rather than pay this spell's mana cost.");
        borderpost.Mana.Should().Be(ManaCost.Parse("{1}"));
        borderpost.Parts.Should().ContainSingle().Which.Filter.Should().Be(new AlternativeCostFilter(Type: CardType.Land, Basic: true));

        var demon = Read("You may pay 6 life and sacrifice three black creatures rather than pay this spell's mana cost.");
        demon.Life.Should().Be(6);
        demon.Parts.Should().ContainSingle().Which.Should().Match<AlternativeCostPart>(p =>
            p.Count == 3 && p.Filter.Color == ManaColor.Black && p.Filter.Type == CardType.Creature);

        Read("You may sacrifice a nontoken blue creature rather than pay this spell's mana cost.")
            .Parts.Single().Filter.Should().Match<AlternativeCostFilter>(f =>
                f.Nontoken && f.Color == ManaColor.Blue && f.Type == CardType.Creature);
        Read("You may sacrifice four Eldrazi Spawn rather than pay this spell's mana cost.")
            .Parts.Single().Should().Match<AlternativeCostPart>(p =>
                p.Count == 4 && p.Filter.Subtypes!.SequenceEqual(new[] { CardSubtype.Eldrazi, CardSubtype.Spawn }));
    }

    [Theory]
    [InlineData("If an opponent searched their library this turn, you may pay {0} rather than pay this spell's mana cost.")]
    [InlineData("You may pay {W}{U}{B}{R}{G} rather than pay this spell's mana cost.")]
    [InlineData("You may pay {3}{U} and tap an untapped artifact you control rather than pay this spell's mana cost.")]
    [InlineData("You may pay {1}{W} and exile a creature card from your graveyard rather than pay this spell's mana cost.")]
    [InlineData("You may pay {R}{G} rather than pay this spell's mana cost. Spend only mana produced by Treasures to cast it this way.")]
    [InlineData("You may pay {B} rather than pay this spell's mana cost if there are thirteen or more creatures on the battlefield.")]
    public void ALineOutsideTheGrammar_IsNotReadInPart(string text)
    {
        PrintedAlternativeCostParser.TryParse(text).Should().BeNull("a cost is read whole or not at all");
        PrintedAlternativeCostParser.LineOf(text).Should().NotBeNull("the line is still seen, so the card is refused (#4877)");
    }

    [Fact]
    public void ACardWithoutTheLine_PrintsNoAlternativeCost()
    {
        const string fist = "You may pay {W}{U}{B}{R}{G} rather than pay the mana cost for spells you cast.";

        PrintedAlternativeCostParser.TryParse(fist).Should().BeNull();
        PrintedAlternativeCostParser.LineOf(fist).Should().BeNull("that is a cost for other spells, not the card's own");
    }

    // ---- The class: every pool card that prints the line -------------------

    /// <summary>Pool cards whose line the grammar reads: the alternative cost
    /// is a cast option. Exact; a card joins when its line is read.</summary>
    private static readonly string[] ReadCards =
    [
        "Abolish", "Allosaurus Rider", "Blazing Shoal", "Bounty of the Hunt", "Cave-In", "Commandeer", "Contagion",
        "Crash", "Dark Triumph", "Daze", "Delraich", "Demon of Death's Gate", "Disrupting Shoal", "Downhill Charge",
        "Ensnare", "Fieldmist Borderpost", "Fireblast", "Firewild Borderpost", "Flameshot", "Flare of Cultivation",
        "Flare of Denial", "Flare of Duplication", "Flare of Fortitude", "Flare of Malice", "Foil",
        "Force of Despair", "Force of Negation", "Force of Rage", "Force of Vigor", "Force of Virtue",
        "Force of Will", "Fury of the Horde", "Gush", "Hand of Emrakul", "Mind Swords", "Mine Collapse",
        "Misdirection", "Mistvein Borderpost", "Mogg Alarm", "Nourishing Shoal", "Outbreak", "Pulverize",
        "Pyrokinesis", "Reverent Mantra", "Rouse", "Salvage Titan", "Scars of the Veteran", "Shining Shoal",
        "Sickening Shoal", "Snag", "Snapback", "Snuff Out", "Soul Spike", "Sunscour", "Thunderclap", "Thwart",
        "Tidal Bore", "Unmask", "Veinfire Borderpost", "Vine Dryad", "Wildfield Borderpost",
    ];

    /// <summary>Pool cards whose line the grammar does not read: never
    /// offered, so refused (#4877). Exact and shrink-only.</summary>
    private static readonly string[] UnreadCards =
    [
        "Admiral's Order", "Angelic Favor", "Archive Trap", "Arrow Volley Trap", "Baleful Mastery",
        "Baloth Cage Trap", "Blasphemous Edict", "Bringer of the Black Dawn", "Bringer of the Blue Dawn",
        "Bringer of the Green Dawn", "Bringer of the Red Dawn", "Bringer of the White Dawn", "Cobra Trap",
        "Devastating Mastery", "Fervent Mastery", "Inferno Trap", "Ingenious Mastery", "Invigorate", "Land Grant",
        "Lashknife", "Lavaball Trap", "Lethargy Trap", "Mindbreak Trap", "Needlebite Trap", "Nemesis Trap",
        "Orim's Cure", "Permafrost Trap", "Pitfall Trap", "Ramosian Rally", "Ravenous Trap", "Refraction Trap",
        "Reverent Silence", "Ricochet Trap", "Runeflare Trap", "Security Rhox", "Sephara, Sky's Blade",
        "Sivvi's Valor", "Skyshroud Cutter", "Slingbow Trap", "Spinning Darkness", "Stalwart Valkyrie",
        "Summoning Trap", "The Lady of Otaria", "Verdant Mastery", "Whiplash Trap", "Zahid, Djinn of the Lamp",
    ];

    private static IEnumerable<CardEntity> CardsThatPrintTheLine() =>
        EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => PrintedAlternativeCostParser.LineOf(c.OracleText) is not null);

    [Fact]
    public void EveryPoolCardThatPrintsTheLine_IsReadOrListedAsUnread()
    {
        var printing = CardsThatPrintTheLine().ToList();

        printing.Where(c => PrintedAlternativeCostParser.TryParse(c.OracleText) is not null).Select(c => c.Name)
            .Should().BeEquivalentTo(ReadCards, "these are the cards whose alternative cost is offered");
        printing.Where(c => PrintedAlternativeCostParser.TryParse(c.OracleText) is null).Select(c => c.Name)
            .Should().BeEquivalentTo(UnreadCards, "shrink-only: a line leaves this list when the grammar reads it (#4877)");
    }

    [Fact]
    public void ACardBuiltForAGame_CarriesItsCost_OrIsRefusedForItsUnreadLine()
    {
        using var game = new TestGame();
        foreach (var name in ReadCards)
        {
            var card = (Card)game.Game.CreateCard(game.Alice, name);
            card.PrintedAlternativeCost.Should().NotBeNull($"{name}'s line is read when the card is built");
            card.UnreadAlternativeCost.Should().BeNull();
        }
        foreach (var name in UnreadCards)
        {
            var card = (Card)game.Game.CreateCard(game.Alice, name);
            card.PrintedAlternativeCost.Should().BeNull();
            card.UnreadAlternativeCost.Should().NotBeNull($"{name}'s line is recorded as unread");
            CardImplementation.IsPlayable(card, out var reason).Should().BeFalse(
                $"{name}'s alternative cost is never offered, so the card is not playable (owner decision, #4825)");
            reason.Should().NotBeNullOrEmpty();
        }
    }

    [Fact]
    public void TheUnreadRefusal_CitesItsItem()
    {
        CardImplementation.CitedItems().Should().ContainKey(CardImplementation.AlternativeCostNotRead);
        using var game = new TestGame();
        // A card no other rule refuses: the reason is the unread line.
        var refused = UnreadCards.Select(n => (Card)game.Game.CreateCard(game.Alice, n))
            .Where(c => CardImplementation.IsImplementedInFull(c.Name, out _) && !c.IsVanillaShell).ToList();
        foreach (var card in refused)
        {
            CardImplementation.IsPlayable(card, out var reason).Should().BeFalse();
            reason.Should().Contain($"#{CardImplementation.AlternativeCostNotRead}", $"{card.Name} is refused for its alternative cost");
        }
    }

    // ---- The cost ---------------------------------------------------------

    private static Land Basic(CardSubtype subtype) =>
        new(subtype.ToString(), supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { subtype });

    [Fact]
    public void AnIslandCardAlone_CannotPayFoil_AndAnIslandCardWithAnotherCan()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, new Instant("Foil", "{2}{U}{U}"), ZoneType.Hand);
        var island = game.Place(alice, Basic(CardSubtype.Island), ZoneType.Hand);
        var cost = PrintedAlternativeCost.For(Read(Foil));

        cost.CanCastFor(spell, alice).Should().BeFalse("the spell itself is not \"another card\" (CR 601.2a: it is on the stack)");

        var other = game.Place(alice, new Instant("Opt", "{U}"), ZoneType.Hand);
        cost.CanCastFor(spell, alice).Should().BeTrue();
        cost.ChoiceOrder(spell, alice).Should().Equal(new[] { 0, 1 }, "the Island card is chosen before \"another card\"");
        cost.Eligible(0, spell, alice).Should().Equal(island);
        cost.Choose(0, new[] { island });
        cost.Eligible(1, spell, alice).Should().Equal(new ICard[] { other }, "the Island card already pays the first part");
    }

    [Fact]
    public void TwoIslandCards_PayFoil()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, new Instant("Foil", "{2}{U}{U}"), ZoneType.Hand);
        game.Place(alice, Basic(CardSubtype.Island), ZoneType.Hand);
        game.Place(alice, Basic(CardSubtype.Island), ZoneType.Hand);

        PrintedAlternativeCost.For(Read(Foil)).CanCastFor(spell, alice).Should().BeTrue("the second Island card is \"another card\"");
    }

    [Fact]
    public void WithMoreMountainsThanItNeeds_AndNothingChosen_TheCostIsNotPaid()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, new Instant("Fireblast", "{4}{R}{R}"), ZoneType.Hand);
        var mountains = Enumerable.Range(0, 3).Select(_ => game.Place(alice, Basic(CardSubtype.Mountain))).ToList();
        var cost = PrintedAlternativeCost.For(Read(Fireblast));

        cost.CanCastFor(spell, alice).Should().BeTrue();
        cost.CanPayAtCast(spell, alice).Should().BeFalse("the cost never chooses for the player (CR 601.2h)");

        cost.Choose(0, new ICard[] { mountains[0], mountains[2] });
        cost.CanPayAtCast(spell, alice).Should().BeTrue();
        cost.PayAtCast(spell, alice);

        mountains.Select(m => m.Zone).Should().Equal(ZoneType.Graveyard, ZoneType.Battlefield, ZoneType.Graveyard);
    }

    [Fact]
    public void AChoiceThatIsNoLongerThere_CannotPay()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, new Instant("Daze", "{1}{U}"), ZoneType.Hand);
        var first = game.Place(alice, Basic(CardSubtype.Island));
        game.Place(alice, Basic(CardSubtype.Island));
        var cost = PrintedAlternativeCost.For(Read(Daze));
        cost.Choose(0, new ICard[] { first });

        game.Services.Zones.MoveCard(first, ZoneType.Battlefield, ZoneType.Graveyard, alice);

        cost.CanPayAtCast(spell, alice).Should().BeFalse("CR 400.7 — the chosen Island is gone, and another is not taken in its place");
    }

    [Fact]
    public void PayingWithAChoiceThatIsNoLongerThere_IsIllegal_AndPaysNothing()
    {
        // CR 601.2g-h / 732.1 — the chosen creature left while the mana was
        // paid (sacrificed to a mana ability): the cast is illegal, never free.
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, new Instant("Demon's Bargain", "{6}{B}{B}{B}"), ZoneType.Hand);
        var rats = game.Place(alice, "Typhoid Rats");
        var cost = PrintedAlternativeCost.For(Read("You may pay 6 life and sacrifice a black creature rather than pay this spell's mana cost."));
        cost.Choose(0, new ICard[] { rats });
        cost.CanPayAtCast(spell, alice).Should().BeTrue();

        game.Services.Zones.MoveCard(rats, ZoneType.Battlefield, ZoneType.Graveyard, alice);

        var pay = () => cost.PayAtCast(spell, alice);
        pay.Should().Throw<InvalidOperationException>("the spell is not cast without its cost");
        alice.LifeTotal.Should().Be(20, "no part of the cost is paid");
    }

    [Fact]
    public void ACostForANewCast_KeepsNoChoice()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var island = game.Place(alice, Basic(CardSubtype.Island));
        var cost = PrintedAlternativeCost.For(Read(Daze));
        cost.Choose(0, new ICard[] { island });

        var again = cost.ForNewCast();

        again.Spec.Should().BeSameAs(cost.Spec);
        again.ChosenFor(0).Should().BeNull("a choice belongs to one cast in one game (a bot's search copies the game)");
    }

    // ---- One spend for the cast (CR 601.2g-h) -----------------------------

    private static IEnumerable<Majik.Core.Abilities.IManaAbility> ManaAbilitiesOf(ICard card) =>
        ((Permanent)card).EffectiveAbilities.OfType<Majik.Core.Abilities.IManaAbility>();

    [Fact]
    public void SnuffOutAndTheManaForTrinisphereMustLeaveEnoughLifeForBothCosts()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        game.SetTurn(payer);
        game.Enter(game.Bob, "Trinisphere");
        game.Place(game.Bob, "Grizzly Bears");
        game.Place(payer, "Swamp");
        game.Place(payer, "Forest");
        var islet = (Permanent)game.Place(payer, "Fiery Islet");
        var spell = game.Place(payer, "Snuff Out", ZoneType.Hand);
        var alternative = PrintedAlternativeCost.For(((Card)spell).PrintedAlternativeCost!);
        string? Refusal() => new Majik.Core.Game.Offering.OfferDryRun(game.Context(), game.Services.Effects)
            .WhyNotCast(spell, alternative, null);

        payer.SetLifeTotal(4);
        Refusal().Should().NotBeNull();
        payer.LifeTotal.Should().Be(4);
        islet.IsTapped.Should().BeFalse();
        payer.SetLifeTotal(5);
        Refusal().Should().BeNull();
    }

    [Fact]
    public void TheCastsSpend_WithholdsWhatItsOtherCostsUse_ByOneRule()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, new Instant("Fireblast", "{4}{R}{R}"), ZoneType.Hand);
        var mountain = game.Place(alice, "Mountain");
        var tower = game.Place(alice, "Phyrexian Tower");
        var treasure = Majik.Core.Tokens.TokenFactory.CreateTreasure(alice);
        var bears = game.Place(alice, "Grizzly Bears");
        var spend = Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(spell, alice);

        ManaAbilitiesOf(mountain).Concat(ManaAbilitiesOf(tower)).Concat(ManaAbilitiesOf(treasure))
            .Should().NotBeEmpty().And.OnlyContain(a => !spend.Withholds(a), "no other cost uses anything");

        // Taken away by a cost (a printed alternative cost's sacrifice).
        var taken = spend.Taking(new ICard[] { mountain, treasure });
        ManaAbilitiesOf(mountain).Should().OnlyContain(a => !taken.Withholds(a),
            "a Mountain tapped for mana is still there to be sacrificed (Fireblast)");
        ManaAbilitiesOf(treasure).Should().OnlyContain(a => taken.Withholds(a),
            "a Treasure sacrificed for mana could not be sacrificed to the cost");
        ManaAbilitiesOf(tower).Where(a => a.CostSacrificesOrDiscards).Should().NotBeEmpty()
            .And.OnlyContain(a => !taken.Withholds(a), "the Tower can sacrifice the creature the cost leaves");

        // Tapped by a cost (convoke, improvise): the same rule.
        var tapped = spend.Withholding(new ICard[] { bears, treasure });
        ManaAbilitiesOf(treasure).Should().OnlyContain(a => tapped.Withholds(a), "an artifact tapped for improvise makes no mana");
        ManaAbilitiesOf(mountain).Should().OnlyContain(a => !tapped.Withholds(a));
        ManaAbilitiesOf(tower).Where(a => a.CostSacrificesOrDiscards).Should()
            .OnlyContain(a => tapped.Withholds(a), "the Tower could sacrifice the creature tapped for convoke");
    }

    /// <summary>An alternative cost composes with delve, improvise and convoke
    /// by construction (its mana is the base of the total they pay part of),
    /// but no pool card whose alternative cost is read prints one of them, so
    /// no real game can show it. When one joins, this fails: add that game.</summary>
    [Fact]
    public void NoCardWithAReadAlternativeCost_AlsoPrintsDelveImproviseOrConvoke()
    {
        using var game = new TestGame();
        ReadCards.Where(name => TotalCostPayments.KindsOn(game.Game.CreateCard(game.Alice, name)).Count > 0)
            .Should().BeEmpty("a card with both needs a real-game test of the two together");
    }

    // ---- Three seats ------------------------------------------------------

    [Fact]
    public void ATurnCondition_AtThreeSeats_ReadsWhoseTurnItIs()
    {
        using var game = new TestGame(carol: new());
        var notMine = PrintedAlternativeCost.For(Read("If it's not your turn, you may exile a white card from your hand rather than pay this spell's mana cost."));
        var mine = PrintedAlternativeCost.For(Read("If it's your turn, you may sacrifice a Mountain rather than pay this spell's mana cost."));

        foreach (var active in game.Players)
        {
            notMine.IsLegalOnTurnOf(active, game.Alice).Should().Be(!ReferenceEquals(active, game.Alice),
                "\"not your turn\" is either opponent's turn");
            mine.IsLegalOnTurnOf(active, game.Alice).Should().Be(ReferenceEquals(active, game.Alice));
        }
    }

    [Fact]
    public async Task AtThreeSeats_DisruptingShoal_CountersTheThirdPlayersSpell_OnTheSecondPlayersTurn()
    {
        using var game = new TestGame(carol: new());
        var (alice, bob, carol) = (game.Alice, game.Bob, game.Carol!);
        game.SetTurn(bob, StepStateType.PreCombatMain);
        var bolt = game.Place(carol, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(carol, "R");
        var shoal = game.Place(alice, "Disrupting Shoal", ZoneType.Hand);
        var opt = game.Place(alice, "Opt", ZoneType.Hand);
        var counterspell = game.Place(alice, "Counterspell", ZoneType.Hand);

        (await game.CastAsync(carol, bolt, alice)).Should().BeTrue();
        game.Script(alice).QueueChoice(candidates => candidates.Where(c => ReferenceEquals(c, opt)).ToList());
        game.Script(alice).QueueTargets(new object[] { game.Services.Stack.Top! });
        var cast = await game.ActAsync(alice, new PriorityAction.CastSpell(
            shoal, [], AlternativeCost: PrintedCastCosts.Alternative(shoal)));
        await game.ResolveAsync();

        cast.Should().BeTrue("Alice has no mana: the alternative cost pays for the Shoal");
        opt.Zone.Should().Be(ZoneType.Exile, "the blue card with mana value 1 is exiled");
        counterspell.Zone.Should().Be(ZoneType.Hand);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        alice.LifeTotal.Should().Be(20, "X is 1, the Bolt's mana value: it is countered");
        bob.LifeTotal.Should().Be(20);
    }
}
