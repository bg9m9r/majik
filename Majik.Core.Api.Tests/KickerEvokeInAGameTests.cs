using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 702.33 kicker and CR 702.74 evoke, chosen at cast (CR 601.2b) through
/// the priority prompt's cast options, in a real game with deck-built cards.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Records Alice's cast option of <paramref name="kind"/> for
    /// <paramref name="spell"/> (first seen) and every mana prompt's total
    /// cost for that spell (CR 601.2f).</summary>
    private sealed class CostWatch(Table t, string spell, string kind, string? id = null, string? promptName = null)
    {
        public CastOptionDto? Option { get; private set; }
        public List<string> Totals { get; } = new();

        public void Observe(PromptDto p)
        {
            if (p.PlayerId != t.Alice.Id) return;
            var card = t.Alice.Zones.Hand.GetCards().Concat(t.Alice.Zones.Graveyard.GetCards())
                .FirstOrDefault(c => (c.Name == spell || Majik.Core.Game.SplitCards.PrintedName(c) == spell));
            Option ??= card is null ? null : p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == kind && (id is null || o.Id == id));
            if (p.ManaPayment is { } m && (m.SourceName == spell || m.SourceName == promptName)) lock (Totals) Totals.Add(m.TotalCost);
        }
    }

    private static int LandsTapped(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Land>().Count(l => l.IsTapped);

    private static int LandsUntapped(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Land>().Count(l => !l.IsTapped);

    /// <summary>Plays one cast with auto-pay and checks that the option, the
    /// mana prompt and the lands paid agree on <paramref name="total"/>
    /// (brace form). The seat has spare lands, so the untapped count
    /// shows what was paid.</summary>
    private static async Task<Table> CastAndCheckCost(Seat alice, Seat bob, int firstSlot, Step step, string total, int lands, bool checkOption = true, string? promptName = null)
    {
        var t = Build(alice, bob);
        var watch = new CostWatch(t, step.Card, step.OptionKind ?? "Normal", step.OptionId, promptName);
        t.Observe = watch.Observe;
        await Play(t, alice, bob, 1, firstSlot, step);
        if (checkOption) watch.Option!.ManaCost.Should().Be(total, "the option's cost is the total cost (CR 601.2f)");
        watch.Totals.Should().NotBeEmpty().And.OnlyContain(x => x == total, "the mana prompt asks the total cost (CR 601.2f)");
        LandsTapped(t.Alice).Should().Be(lands, $"{total} was paid");
        return t;
    }

    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.ProvesKeywordMechanism("kicker cost offered", "Orim's Chant", "Kicker")]
    public async Task OrimsChant_Kicked_CreaturesCantAttackThisTurn()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 3), AutoPay = true };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };

        // Bob's turn: Alice casts the kicked Chant in his upkeep.
        var t = await CastAndCheckCost(alice, bob, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] }, "{W}{W}", 2);

        LandsUntapped(t.Alice).Should().Be(1, "the spare Plains was not needed");
        t.Find(t.Alice, "Orim's Chant", ZoneType.Graveyard).Should().NotBeNull("the Chant resolved");
        t.Alice.LifeTotal.Should().Be(20, "CR 702.33 — kicked, creatures can't attack this turn");
        ((Permanent)t.Bob.Zones.Battlefield.GetCards().Single(c => c.Name == "Grizzly Bears")).IsTapped.Should().BeFalse();
    }

    [Fact]
    public async Task OrimsChant_Kicked_WithThaliaOpposite_CostsOneMore_AndIsPaidInFull()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben", "Grizzly Bears"], Attackers = ["Grizzly Bears"] };

        var t = await CastAndCheckCost(alice, bob, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] }, "{1}{W}{W}", 3);

        t.Alice.LifeTotal.Should().Be(20, "kicked, creatures can't attack this turn");
    }

    [Fact]
    public async Task OrimsChant_KickedIsNotOffered_WithThaliaOpposite_AndOnlyTwoPlains()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };
        var t = Build(alice, bob);
        var offered = false;
        t.Observe = p => offered |= p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Kicked") == true;

        await Play(t, alice, bob, 1, 1);

        offered.Should().BeFalse("the kicked total (one generic and two W) cannot be paid with two Plains (CR 601.2f)");
    }

    [Fact]
    public async Task Skizzik_Kicked_WithRubyMedallion_CostsOneLess_AndIsPaidInFull()
    {
        var alice = new Seat { Hand = ["Skizzik"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Mountain, 6), AutoPay = true };

        // {3}{R} kicked {R} is {3}{R}{R}; Ruby Medallion takes {1} off.
        var t = await CastAndCheckCost(alice, new Seat(), 0,
            new Step(true, "Skizzik", () => true) { OptionKind = "Kicked" }, "{2}{R}{R}", 4);

        t.Find(t.Alice, "Skizzik", ZoneType.Battlefield).Should().NotBeNull("the kicked Skizzik resolved");
    }

    // CR 601.2f — increases are added and reductions taken off before the
    // generic part is floored at zero, once: {R} + Thalia's {1} - Ruby
    // Medallion's {1} = {R} (main floored first and asked {1}{R}).
    [Fact]
    public async Task LightningBolt_WithRubyMedallion_AndThaliaOpposite_CostsR()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Mountain, 3), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };

        // The Normal option, the prompt and the lands paid all show the
        // total (#3804).
        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] }, "{R}", 1);

        t.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task Blaze_XIsTwo_WithRubyMedallion_AndThaliaOpposite_CostsTwoAndR()
    {
        var alice = new Seat { Hand = ["Blaze"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Mountain, 5), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };
        var t = Build(alice, bob);

        // {X}{R}, X = 2: {2}{R} + Thalia's {1} - Ruby Medallion's {1} = {2}{R}.
        // The prompt's text for an X spell is #3803; the lands paid show it.
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Blaze", () => true) { Targets = ["Bob"], Xs = [2] });

        LandsTapped(t.Alice).Should().Be(3, "{2}{R} was paid (main asked {3}{R})");
        t.Bob.LifeTotal.Should().Be(18, "Blaze with X = 2 deals 2 damage");
    }

    // CR 601.2f — Trinisphere is a minimum on the total, applied last.
    [Fact]
    public async Task LightningBolt_WithRubyMedallion_AndTrinisphereOpposite_CostsTwoAndR()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] }, "{2}{R}", 3);

        t.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task SearingSpear_WithRubyMedallion_GoblinElectromancer_AndTrinisphere_CostsTwoAndR()
    {
        var alice = new Seat { Hand = ["Searing Spear"], Battlefield = ["Ruby Medallion", "Goblin Electromancer"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Searing Spear", () => true) { Targets = ["Bob"] }, "{2}{R}", 3);

        t.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task GoblinBushwhacker_Kicked_WithTrinisphere_CostsOneAndRR()
    {
        var alice = new Seat { Hand = ["Goblin Bushwhacker"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        // {R} kicked {R} is two mana; Trinisphere raises it to three (CR 601.2f).
        await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Goblin Bushwhacker", () => true) { OptionKind = "Kicked" }, "{1}{R}{R}", 3);
    }

    [Fact]
    public async Task OrimsChant_Kicked_WithTrinisphere_CostsOneAndWW()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        await CastAndCheckCost(alice, bob, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] }, "{1}{W}{W}", 3);
    }

    [Fact]
    public async Task Frogmite_WithThreeArtifacts_AndTrinisphere_CostsThree()
    {
        var alice = new Seat { Hand = ["Frogmite"], Battlefield = ["Memnite", "Memnite", "Memnite"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Frogmite", () => true), "{3}", 3);

        t.Find(t.Alice, "Frogmite", ZoneType.Battlefield).Should().NotBeNull();
    }
    [Fact]
    public async Task OrimsChant_KickedCastReversed_ThenCastNormally_IsNotKicked()
    {
        // The kicked cast is underpaid (one Plains for {W}{W}) and reversed
        // (CR 732.1); the Chant is then cast normally.
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2), UnderpayFirstMana = true };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var chant = (Card)t.Find(t.Alice, "Orim's Chant", ZoneType.Hand)!;
        var kickedAtResolution = (bool?)null;
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Card, chant)) kickedAtResolution = chant.WasKicked;
        });

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"], Expected = false },
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Normal", Targets = ["Bob"] });

        kickedAtResolution.Should().BeFalse("the reversed kicked cast's kicker was undone with it (CR 732.1)");
        chant.WasKicked.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(18, "cast without kicker, the Chant stops only spells, so the Bears attack");
    }

    // CR 400.7 — "kicked" describes the spell; the card that leaves the stack
    // is a new object. Remanded, the kicked Chant returns to Alice's hand and
    // is cast again without kicker.
    [Fact]
    public async Task OrimsChant_KickedAndRemanded_ThenCastNormally_IsNotKicked()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 3), AutoPay = true };
        var bob = new Seat { Hand = ["Remand"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Island, 2), Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var chant = (Card)t.Find(t.Alice, "Orim's Chant", ZoneType.Hand)!;
        var kickedAtCast = new List<bool>();
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Card, chant)) lock (kickedAtCast) kickedAtCast.Add(chant.WasKicked);
        });

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] },
            new Step(false, "Remand", () => chant.Zone == ZoneType.Stack) { Targets = ["Orim's Chant"] },
            new Step(true, "Orim's Chant", () => t.Cast.Contains("Remand") && chant.Zone == ZoneType.Hand) { OptionKind = "Normal", Targets = ["Bob"] });

        kickedAtCast.Should().Equal([true, false], "the first cast was kicked, the second was not");
        chant.WasKicked.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(18, "cast without kicker, the Chant does not stop the Bears attacking");
    }

    [Fact]
    public async Task OrimsChant_KickedAndCountered_InTheGraveyard_IsNotKicked()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Hand = ["Counterspell"], Lands = Lands(CardSubtype.Island, 2) };
        var t = Build(alice, bob);
        var chant = (Card)t.Find(t.Alice, "Orim's Chant", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"] },
            new Step(false, "Counterspell", () => chant.Zone == ZoneType.Stack) { Targets = ["Orim's Chant"] });

        chant.Zone.Should().Be(ZoneType.Graveyard, "it was countered");
        chant.WasKicked.Should().BeFalse("the card in the graveyard is a new object (CR 400.7)");
    }
    [Fact]
    public async Task OrimsChant_KickedIsNotOffered_WithoutManaForTheKicker()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = [CardSubtype.Plains] };
        var bob = new Seat();
        var t = Build(alice, bob);

        var kicked = new Step(true, "Orim's Chant", () => true) { OptionKind = "Kicked", Targets = ["Bob"], Expected = false };
        var done = await Play(t, alice, bob, 1, 1,
            kicked,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Normal", Targets = ["Bob"] });

        done.Should().NotContain(kicked, "one Plains pays {W} but not {W} plus the kicker {W}");
    }

    [Fact]
    public async Task OrimsChant_NotKicked_CreaturesStillAttack()
    {
        var alice = new Seat { Hand = ["Orim's Chant"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Orim's Chant", () => true) { OptionKind = "Normal", Targets = ["Bob"] });

        t.Alice.LifeTotal.Should().Be(18, "without kicker only spells are stopped, so the Bears attack");
    }

    [Fact]
    public async Task SowingMycospawn_Kicked_ItsCastTriggerExilesTargetLand()
    {
        var alice = new Seat
        {
            Hand = ["Sowing Mycospawn"],
            Battlefield = ["Wastes", "Wastes"],
            Lands = Lands(CardSubtype.Forest, 4),
            Picks = ["Wastes"],
        };
        var bob = new Seat { Battlefield = ["Mutavault"] };
        var t = Build(alice, bob);
        var vault = t.Find(t.Bob, "Mutavault", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sowing Mycospawn", () => true) { OptionKind = "Kicked", Targets = ["Mutavault"] });

        vault.Zone.Should().Be(ZoneType.Exile, "CR 702.33 — kicked, the cast trigger exiles target land");
    }

    [Fact]
    public async Task SowingMycospawn_NotKicked_ExilesNoLand()
    {
        var alice = new Seat { Hand = ["Sowing Mycospawn"], Lands = Lands(CardSubtype.Forest, 4) };
        var bob = new Seat { Battlefield = ["Mutavault"] };
        var t = Build(alice, bob);
        var vault = t.Find(t.Bob, "Mutavault", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sowing Mycospawn", () => true) { OptionKind = "Normal" });

        vault.Zone.Should().Be(ZoneType.Battlefield, "without kicker the cast trigger does nothing");
    }

    [Fact]
    public async Task Solitude_Evoked_ExilesTheTarget_AndIsSacrificed()
    {
        var alice = new Seat { Hand = ["Solitude", "Path to Exile"] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var solitude = t.Find(t.Alice, "Solitude", ZoneType.Hand)!;
        var path = t.Find(t.Alice, "Path to Exile", ZoneType.Hand)!;
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"] });

        path.Zone.Should().Be(ZoneType.Exile, "CR 702.74a — the evoke cost exiles a white card from hand");
        bears.Zone.Should().Be(ZoneType.Exile, "Solitude's enters trigger exiles the target");
        t.Bob.LifeTotal.Should().Be(22, "the exiled creature's controller gains life equal to its power");
        solitude.Zone.Should().Be(ZoneType.Graveyard, "CR 702.74a — evoked, it is sacrificed when it enters");
    }


    [Fact]
    public async Task Solitude_EvokeIsNotOffered_WithoutAnotherWhiteCardInHand()
    {
        var alice = new Seat { Hand = ["Solitude", "Lightning Bolt"] };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var evoke = new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"], Expected = false };

        var done = await Play(t, alice, bob, 1, 0, evoke);

        done.Should().NotContain(evoke, "CR 702.74a — the evoke cost needs a white card to exile, and Solitude itself does not count");
        t.Cast.Should().NotContain("Solitude");
    }

    [Fact(Skip = "#3718: hybrid mana pips are never paid, so no {R}{R} is counted as spent")]
    public async Task Vibrance_EvokedWithRedMana_DealsThree_AndIsSacrificed()
    {
        var alice = new Seat { Hand = ["Vibrance"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var vibrance = t.Find(t.Alice, "Vibrance", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Vibrance", () => true) { OptionKind = "Evoke", Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17, "{R}{R} was spent to cast it, so it deals 3 damage");
        vibrance.Zone.Should().Be(ZoneType.Graveyard, "CR 702.74a — evoked, it is sacrificed when it enters");
    }
}