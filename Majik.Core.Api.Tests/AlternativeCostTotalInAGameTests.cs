using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Issue 3779 — CR 601.2f: the total cost of a cast is its mana cost or its
/// alternative cost, plus additional costs and cost increases, less cost
/// reductions, and a minimum (Trinisphere) applies last. An alternative cost
/// and a cast without paying the mana cost are taxed, reduced and held to a
/// minimum like the mana cost. In each case the cast option, the mana
/// prompt and the lands paid agree.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // The owner's case: with Trinisphere in play, evoking Solitude by exiling
    // a white card costs {3} as well.
    [Fact]
    public async Task Solitude_EvokedByExilingAWhiteCard_WithTrinisphere_CostsThree()
    {
        var alice = new Seat { Hand = ["Solitude", "Path to Exile"], Lands = Lands(CardSubtype.Plains, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere", "Grizzly Bears"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"] }, "{3}", 3);

        t.Find(t.Alice, "Path to Exile", ZoneType.Exile).Should().NotBeNull("the evoke cost exiles a white card from hand");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull("Solitude's trigger exiles the target");
        t.Find(t.Alice, "Solitude", ZoneType.Graveyard).Should().NotBeNull("evoked, it is sacrificed (CR 702.74a)");
        LandsUntapped(t.Alice).Should().Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Solitude_EvokedByExilingAWhiteCard_WithTrinisphere_IsNotOfferedWithFewerThanThreeMana(int plains)
    {
        var alice = new Seat { Hand = ["Solitude", "Path to Exile"], Lands = Lands(CardSubtype.Plains, plains) };
        var bob = new Seat { Battlefield = ["Trinisphere", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = false;
        t.Observe = p => offered |= p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Evoke") == true;
        var evoke = new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"], Expected = false };

        var done = await Play(t, alice, bob, 1, 0, evoke);

        offered.Should().BeFalse($"the evoke total is {{3}} under Trinisphere, and {plains} Plains cannot pay it (CR 601.2f)");
        done.Should().NotContain(evoke);
        t.Find(t.Alice, "Path to Exile", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact]
    public async Task Solitude_EvokedWithTrinisphere_CancelledAtTheManaPrompt_ReturnsBoth()
    {
        var alice = new Seat { Hand = ["Solitude", "Path to Exile"], Lands = Lands(CardSubtype.Plains, 3), CancelFirstMana = true };
        var bob = new Seat { Battlefield = ["Trinisphere", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var watch = new CostWatch(t, "Solitude", "Evoke");
        t.Observe = watch.Observe;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Solitude", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"], Expected = false });

        watch.Totals.Should().Equal(["{3}"], "the mana prompt asked the total under Trinisphere");
        t.Find(t.Alice, "Solitude", ZoneType.Hand).Should().NotBeNull("the cancelled cast is reversed (CR 732.1)");
        t.Find(t.Alice, "Path to Exile", ZoneType.Hand).Should().NotBeNull("the white card is not exiled");
        LandsTapped(t.Alice).Should().Be(0, "nothing was paid");
        t.Cast.Should().NotContain("Solitude");
    }

    [Fact]
    public async Task Mulldrifter_EvokedForMana_WithLodestoneGolemOpposite_CostsOneMore()
    {
        var alice = new Seat { Hand = ["Mulldrifter"], Lands = Lands(CardSubtype.Island, 5), AutoPay = true };
        var bob = new Seat { Battlefield = ["Lodestone Golem"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Mulldrifter", () => true) { OptionKind = "Evoke" }, "{3}{U}", 4);

        t.Find(t.Alice, "Mulldrifter", ZoneType.Graveyard).Should().NotBeNull("evoked, it is sacrificed (CR 702.74a)");
    }

    // A minimum applies to an evoke paid with mana: {1}{B} becomes {2}{B}.
    [Fact]
    public async Task Shriekmaw_EvokedForMana_WithTrinisphere_CostsThree()
    {
        var alice = new Seat { Hand = ["Shriekmaw"], Lands = Lands(CardSubtype.Swamp, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere", "Grizzly Bears"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Shriekmaw", () => true) { OptionKind = "Evoke", Targets = ["Grizzly Bears"] }, "{2}{B}", 3);

        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("Shriekmaw's trigger destroys the target");
    }

    // A pitch cast pays no mana, but Thalia's tax is still paid (CR 601.2f).
    [Fact]
    public async Task ForceOfNegation_CastByPitch_WithThalia_CostsOne()
    {
        var alice = new Seat { Hand = ["Force of Negation", "Opt"], Battlefield = ["Thalia, Guardian of Thraben"], Lands = Lands(CardSubtype.Island, 2), AutoPay = true };
        var bob = new Seat { Hand = ["Lightning Bolt"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var watch = new CostWatch(t, "Force of Negation", "Pitch");
        t.Observe = watch.Observe;

        // Bob's turn (the pitch is legal only when it is not Alice's turn).
        await Play(t, alice, bob, 1, 1,
            new Step(false, "Lightning Bolt", () => true) { Targets = ["Alice"] },
            new Step(true, "Force of Negation", () => true) { OptionKind = "Pitch", Targets = ["Lightning Bolt"] });

        watch.Option!.ManaCost.Should().Be("{1}", "the option's cost is the total cost (CR 601.2f)");
        watch.Totals.Should().Equal(["{1}"], "the mana prompt asks Thalia's {1}");
        LandsTapped(t.Alice).Should().Be(1);
        t.Find(t.Alice, "Opt", ZoneType.Exile).Should().NotBeNull("the pitch exiles a blue card");
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Exile).Should().NotBeNull("Force of Negation exiles the spell it counters");
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ThinkTwice_Flashback_WithThaliaOpposite_CostsOneMore()
    {
        var alice = new Seat { Graveyard = ["Think Twice"], Lands = Lands(CardSubtype.Island, 5), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Think Twice", () => true) { From = ZoneType.Graveyard, OptionKind = "Flashback" }, "{3}{U}", 4);

        t.Find(t.Alice, "Think Twice", ZoneType.Exile).Should().NotBeNull("CR 702.34a — a flashback spell is exiled");
    }

    [Fact]
    public async Task Firebolt_Flashback_WithRubyMedallion_CostsOneLess()
    {
        var alice = new Seat { Graveyard = ["Firebolt"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Mountain, 5), AutoPay = true };

        await CastAndCheckCost(alice, new Seat(), 0,
            new Step(true, "Firebolt", () => true) { From = ZoneType.Graveyard, OptionKind = "Flashback", Targets = ["Bob"] }, "{3}{R}", 4);
    }

    // A spell cast without paying its mana cost (cascade) still pays a tax
    // and is held to a minimum (CR 601.2f, issue 3779).
    [Theory]
    [InlineData("Thalia, Guardian of Thraben", 5, 5)]
    [InlineData("Trinisphere", 7, 7)]
    public async Task BloodbraidElf_CascadeFreeCast_PaysTheTaxOrTheMinimum(string modifier, int lands, int tapped)
    {
        var alice = new Seat
        {
            Hand = ["Bloodbraid Elf"],
            LibraryTop = ["Lightning Bolt"],
            Lands = [CardSubtype.Mountain, CardSubtype.Forest, .. Lands(CardSubtype.Mountain, lands - 2)],
            AutoPay = true,
        };
        var bob = new Seat { Battlefield = [modifier] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Bloodbraid Elf", () => true) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(17);
        LandsTapped(t.Alice).Should().Be(tapped, $"Bloodbraid Elf's cost and the cascaded Bolt's cost under {modifier} were paid");
    }

    // Issue 3804 — the Normal option's cost is the total, as the prompt asks.
    [Fact]
    public async Task LightningBolt_WithThaliaOpposite_NormalOptionCostsOneAndR()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Lands = Lands(CardSubtype.Mountain, 3), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] }, "{1}{R}", 2);

        t.Bob.LifeTotal.Should().Be(17);
    }

    // A minimum and a reduction together on an alternative cost: flashback
    // {2}{U} less Goblin Electromancer's {1} is {1}{U}, then Trinisphere
    // raises it to three mana. The minimum is applied last (CR 601.2f).
    [Fact]
    public async Task ThinkTwice_Flashback_WithGoblinElectromancerAndTrinisphere_CostsThree()
    {
        var alice = new Seat { Graveyard = ["Think Twice"], Battlefield = ["Goblin Electromancer"], Lands = Lands(CardSubtype.Island, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Think Twice", () => true) { From = ZoneType.Graveyard, OptionKind = "Flashback" }, "{2}{U}", 3);
    }

    // Cost modifiers read the spell as cast (CR 601.2f with CR 712.8, 715.3b,
    // 709.3a): the back face, the adventure or the split half, not the card's
    // front face, creature or left half. The option, the prompt and the lands agree.

    // Harnfel, Horn of Bounty is an artifact: Thalia taxes it, though Birgi is a creature.
    [Fact]
    public async Task Harnfel_BackFace_WithThaliaOpposite_CostsFiveAndR()
    {
        var alice = new Seat { Hand = ["Birgi, God of Storytelling"], Lands = Lands(CardSubtype.Mountain, 7), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Birgi, God of Storytelling", () => true) { OptionKind = "BackFace", CastName = "Harnfel, Horn of Bounty" }, "{5}{R}", 6,
            promptName: "Harnfel, Horn of Bounty");

        t.Find(t.Alice, "Harnfel, Horn of Bounty", ZoneType.Battlefield).Should().NotBeNull();
    }

    // Lodestone Golem taxes nonartifact spells: Harnfel is an artifact, so it
    // costs its printed {4}{R} and is offered with exactly five lands.
    [Fact]
    public async Task Harnfel_BackFace_WithLodestoneGolemOpposite_CostsFourAndR_WithFiveLands()
    {
        var alice = new Seat { Hand = ["Birgi, God of Storytelling"], Lands = Lands(CardSubtype.Mountain, 5), AutoPay = true };
        var bob = new Seat { Battlefield = ["Lodestone Golem"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Birgi, God of Storytelling", () => true) { OptionKind = "BackFace", CastName = "Harnfel, Horn of Bounty" }, "{4}{R}", 5,
            promptName: "Harnfel, Horn of Bounty");

        t.Find(t.Alice, "Harnfel, Horn of Bounty", ZoneType.Battlefield).Should().NotBeNull();
    }

    // Aura of Silence: artifact and enchantment spells cost {2} more.
    [Fact]
    public async Task Harnfel_BackFace_WithAuraOfSilenceOpposite_CostsSixAndR()
    {
        var alice = new Seat { Hand = ["Birgi, God of Storytelling"], Lands = Lands(CardSubtype.Mountain, 8), AutoPay = true };
        var bob = new Seat { Battlefield = ["Aura of Silence"] };

        await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Birgi, God of Storytelling", () => true) { OptionKind = "BackFace", CastName = "Harnfel, Horn of Bounty" }, "{6}{R}", 7,
            promptName: "Harnfel, Horn of Bounty");
    }

    // Stomp is an instant: Thalia taxes it, though Bonecrusher Giant is a creature.
    [Fact]
    public async Task Stomp_Adventure_WithThaliaOpposite_CostsTwoAndR()
    {
        var alice = new Seat { Hand = ["Bonecrusher Giant"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Bonecrusher Giant", () => true) { OptionKind = "Adventure", Targets = ["Bob"], CastName = "Stomp" }, "{2}{R}", 3,
            promptName: "Stomp");

        t.Bob.LifeTotal.Should().Be(18, "Stomp deals 2 damage");
    }

    // Goblin Electromancer reduces instant and sorcery spells: Stomp costs {R}.
    [Fact]
    public async Task Stomp_Adventure_WithGoblinElectromancer_CostsR()
    {
        var alice = new Seat { Hand = ["Bonecrusher Giant"], Battlefield = ["Goblin Electromancer"], Lands = Lands(CardSubtype.Mountain, 3), AutoPay = true };

        var t = await CastAndCheckCost(alice, new Seat(), 0,
            new Step(true, "Bonecrusher Giant", () => true) { OptionKind = "Adventure", Targets = ["Bob"], CastName = "Stomp" }, "{R}", 1,
            promptName: "Stomp");

        t.Bob.LifeTotal.Should().Be(18, "Stomp deals 2 damage");
    }

    // Ice is blue: Ruby Medallion does not reduce it, though Fire // Ice is red off the stack.
    [Fact]
    public async Task Ice_SplitHalf_WithRubyMedallion_CostsOneAndU()
    {
        var alice = new Seat { Hand = ["Fire"], Battlefield = ["Ruby Medallion"], Lands = Lands(CardSubtype.Island, 3), AutoPay = true };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };

        await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Fire", () => true) { OptionKind = "SplitHalf", OptionId = "split-right", Targets = ["Grizzly Bears"], CastName = "Ice" }, "{1}{U}", 2,
            promptName: "Ice"); // CR 601.2a, 709.3b: on the stack while paid for, as the half cast
    }
}