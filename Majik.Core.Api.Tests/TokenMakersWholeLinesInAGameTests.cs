using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Yawgmoth (#3825): the whole printed lines of the deck's token makers, in
/// real games. The #4065 review proved the tokens; these prove the rest of
/// each line: Grist's +1 mill-and-repeat, Orcish Bowmasters' trigger on an
/// opponent's draws (not the first draw of their draw step) and Malevolent
/// Rumble's reveal four.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private static Step[] CastGristAndPlusOne() =>
    [
        new Step(true, "Grist, the Hunger Tide", () => true),
        new Step(true, "Grist, the Hunger Tide", () => true)
        { Activate = true, Loyalty = true, Ability = 0, From = ZoneType.Battlefield },
    ];

    private static Seat GristPlusOneSeat(string[] libraryTop) => new()
    {
        Hand = ["Grist, the Hunger Tide"], Lands = [CardSubtype.Swamp, CardSubtype.Forest, CardSubtype.Forest], LibraryTop = libraryTop,
    };

    private static List<Creature> Tokens(Table t, Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Creature>().Where(c => c.IsToken).ToList();

    // CR 606, 701.17 — +1: create an Insect, then mill a card; the milled card
    // is not an Insect card, so the process stops.
    [Fact]
    [Validates("Grist, the Hunger Tide", 2)]
    public async Task Grist_PlusOne_MillsANonInsect_OneInsect_AndStops()
    {
        var alice = GristPlusOneSeat(["Grizzly Bears", "Llanowar Elves"]);
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, CastGristAndPlusOne());

        var insects = Tokens(t, t.Alice);
        insects.Should().ContainSingle("one Insect, then the milled Bears is not an Insect card");
        var insect = insects[0];
        insect.HasSubtype(CardSubtype.Insect).Should().BeTrue();
        (insect.GetPower(), insect.GetToughness()).Should().Be((1, 1));
        insect.GetEffectiveColors().Should().BeEquivalentTo(new[] { Majik.Core.ValueObjects.ManaColor.Black, Majik.Core.ValueObjects.ManaColor.Green });
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("a card was milled");
        t.Find(t.Alice, "Llanowar Elves", ZoneType.Library).Should().NotBeNull("only one card was milled");
        GristLoyalty(t).Should().Be(4, "3 + 1 for the ability; no counter, as no Insect card was milled");
    }

    // "If an Insect card was milled this way, put a loyalty counter on Grist
    // and repeat this process": an Insect, then the Husk (an Insect card), so a
    // counter and again: an Insect, then the Bears, which stops it.
    [Fact]
    [Validates("Grist, the Hunger Tide", 2)]
    public async Task Grist_PlusOne_MillsAnInsectCard_GetsACounter_AndRepeats()
    {
        var alice = GristPlusOneSeat(["Nantuko Husk", "Grizzly Bears", "Llanowar Elves"]);
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, CastGristAndPlusOne());

        Tokens(t, t.Alice).Should().HaveCount(2, "the milled Husk is an Insect card, so the process repeated once");
        t.Find(t.Alice, "Nantuko Husk", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("the repeat milled again");
        t.Find(t.Alice, "Llanowar Elves", ZoneType.Library).Should().NotBeNull("the Bears is not an Insect card: it stopped");
        GristLoyalty(t).Should().Be(5, "3 + 1 for the ability + 1 counter for the Husk");
    }

    // Two Insect cards in a row: two counters, three Insects.
    [Fact]
    [Validates("Grist, the Hunger Tide", 2)]
    public async Task Grist_PlusOne_TwoInsectCardsInARow_RepeatsTwice()
    {
        var alice = GristPlusOneSeat(["Nantuko Husk", "Nantuko Husk", "Grizzly Bears"]);
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, CastGristAndPlusOne());

        Tokens(t, t.Alice).Should().HaveCount(3);
        t.Alice.Zones.Graveyard.GetCards().Count(c => c.Name == "Nantuko Husk").Should().Be(2);
        GristLoyalty(t).Should().Be(6);
    }

    // CR 702.8, 701.47 — Bowmasters enters: 1 damage to any target, then amass
    // Orcs 1 (a 0/0 Orc Army token with a +1/+1 counter).
    [Fact]
    [Validates("Orcish Bowmasters", 2)]
    public async Task OrcishBowmasters_Enters_DealsOne_AndAmassesOne()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Orcish Bowmasters", () => true) { Targets = ["Llanowar Elves"] });

        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("1 damage to the target creature");
        var army = Tokens(t, t.Alice).Single();
        army.HasSubtype(CardSubtype.Orc).Should().BeTrue();
        army.HasSubtype(CardSubtype.Army).Should().BeTrue();
        (army.GetPower(), army.GetToughness()).Should().Be((1, 1), "a 0/0 Army with one +1/+1 counter");
    }

    // "whenever an opponent draws a card except the first one they draw in
    // each of their draw steps": Bob's draw-step draw does not trigger; his
    // second draw in that step (Opt) does, and so does a draw in his main
    // phase. Alice's own draws never do. Each trigger: 1 damage, amass 1.
    [Fact]
    [Validates("Orcish Bowmasters", 2)]
    public async Task OrcishBowmasters_AnOpponentsDraws_ExceptTheirFirstInTheirDrawStep()
    {
        var alice = new Seat { Battlefield = ["Orcish Bowmasters"], Hand = ["Opt"], Lands = [CardSubtype.Island] };
        // Auto-pay taps one land per Opt: mana left over would empty with the step (CR 500.4).
        var bob = new Seat { Hand = ["Opt", "Opt"], Lands = [CardSubtype.Island, CardSubtype.Island], AutoPay = true };
        var t = Build(alice, bob);
        bool BobsDrawStep() => t.Facade.ActivePlayerId == t.Bob.Id && t.Facade.CurrentPhase == StepStateType.Draw;
        bool BobsMain() => t.Facade.ActivePlayerId == t.Bob.Id && t.Facade.CurrentPhase == StepStateType.PreCombatMain;
        var lifeAfterAlicesOpt = new List<int>();
        var lifeAfterBobsDrawStepDraw = new List<int>();

        await Play(t, alice, bob, 2, 0,
            new Step(true, "Opt", () => true),
            new Step(false, "Opt", () =>
            {
                if (!BobsDrawStep()) return false;
                lock (lifeAfterBobsDrawStepDraw) if (lifeAfterBobsDrawStepDraw.Count == 0) lifeAfterBobsDrawStepDraw.Add(t.Bob.LifeTotal);
                return true;
            }),
            new Step(false, "Opt", BobsMain));

        lifeAfterBobsDrawStepDraw.Should().Equal([20], "Alice's Opt and Bob's first draw of his draw step did not trigger");
        t.Cast.Count(c => c == "Opt").Should().Be(3);
        t.Bob.LifeTotal.Should().Be(18, "two triggers: Opt's draw in Bob's draw step, and Opt's draw in his main phase");
        var army = Tokens(t, t.Alice).Single();
        (army.GetPower(), army.GetToughness()).Should().Be((2, 2), "each trigger amassed Orcs 1 onto the same Army");
    }

    // #4130 — each Bowmasters trigger resolves with its own target: after the
    // enters trigger killed Bob's Elves, the draw trigger hits the target
    // chosen for it (Bob), not the enters trigger's.
    [Fact]
    [Validates("Orcish Bowmasters", 2)]
    public async Task OrcishBowmasters_AfterTheEntersTriggerHitACreature_ADrawTriggerHitsItsOwnTarget()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Llanowar Elves"], Hand = ["Opt"], Lands = [CardSubtype.Island] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 2, 0,
            new Step(true, "Orcish Bowmasters", () => true) { Targets = ["Llanowar Elves", "Bob"] },
            new Step(false, "Opt", () => t.Facade.CurrentPhase == StepStateType.PreCombatMain));

        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("the enters trigger's target");
        t.Bob.LifeTotal.Should().Be(19, "the draw trigger's own target was Bob");
        var army = Tokens(t, t.Alice).Single();
        (army.GetPower(), army.GetToughness()).Should().Be((2, 2), "two triggers, two amasses");
    }

    // #4130 / CR 603.3 — Bob draws two at once: two draw triggers wait on the
    // stack together, each with its own target (Bob, then his Elves).
    [Fact]
    [Validates("Orcish Bowmasters", 2)]
    public async Task OrcishBowmasters_TwoDrawTriggersOnTheStackAtOnce_EachHitsItsOwnTarget()
    {
        // Memnite (no targets) queues Alice's answers for the two trigger prompts.
        var alice = new Seat { Battlefield = ["Orcish Bowmasters"], Hand = ["Memnite"] };
        var bob = new Seat { Battlefield = ["Llanowar Elves"], Hand = ["Divination"], Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Island] };
        var t = Build(alice, bob);
        var stackedTriggers = 0;
        t.Observe = p =>
        {
            var n = t.Facade.LiveStack.GetAll().Count(o => o is Majik.Core.Abilities.ITriggeredAbility a && ReferenceEquals(a.Source, t.Find(t.Alice, "Orcish Bowmasters", ZoneType.Battlefield)));
            lock (t) stackedTriggers = Math.Max(stackedTriggers, n);
        };

        await Play(t, alice, bob, 2, 0,
            new Step(true, "Memnite", () => true) { Targets = ["Bob", "Llanowar Elves"] },
            new Step(false, "Divination", () => t.Facade.CurrentPhase == StepStateType.PreCombatMain));

        stackedTriggers.Should().Be(2, "both draws triggered before either trigger resolved");
        t.Bob.LifeTotal.Should().Be(19, "one trigger's target was Bob");
        t.Find(t.Bob, "Llanowar Elves", ZoneType.Graveyard).Should().NotBeNull("the other's was his Elves");
        (Tokens(t, t.Alice).Single().GetPower()).Should().Be(2);
    }

    // "Any target" includes a planeswalker (CR 115.4).
    [Fact]
    [Validates("Orcish Bowmasters", 2)]
    public async Task OrcishBowmasters_Enters_CanHitAPlaneswalker()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp] };
        var bob = new Seat { Battlefield = ["Liliana of the Veil"] };
        var t = Build(alice, bob);
        var liliana = (Planeswalker)t.Find(t.Bob, "Liliana of the Veil", ZoneType.Battlefield)!;
        var before = liliana.Loyalty;

        await Play(t, alice, bob, 1, 0, new Step(true, "Orcish Bowmasters", () => true) { Targets = ["Liliana of the Veil"] });

        liliana.Loyalty.Should().Be(before - 1, "1 damage to a planeswalker removes a loyalty counter (CR 120.3c)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    // #4130 — the token placement branch that moves the token through the
    // game's ZoneService (TokenFactory's zones != null path). The token joins
    // the game's layers, so Giant Growth pumps it (CR 111.4).
    [Fact]
    public async Task ATokenPlacedThroughTheZoneService_HasTheGamesLayers_AndIsPumped()
    {
        var alice = new Seat { Hand = ["Giant Growth"], Lands = [CardSubtype.Forest] };
        var bob = new Seat();
        var t = Build(alice, bob);
        Creature? token = null;
        (int, int)? pumped = null;
        t.Observe = p =>
        {
            if (token is not null && pumped is null && t.Cast.Contains("Giant Growth") && t.Facade.LiveStack.IsEmpty)
                pumped = (token.GetPower(), token.GetToughness());
        };

        await Play(t, alice, bob, 1, 0, new Step(true, "Giant Growth", () =>
        {
            token ??= Majik.Core.Tokens.TokenFactory.CreateOnBattlefield(
                new Majik.Core.Tokens.TokenFactory.TokenSpec("Soldier", 1, 1, [CardSubtype.Soldier]), t.Alice,
                Majik.Core.Services.ZoneServiceRegistry.Get(t.Alice) ?? throw new InvalidOperationException("no zone service"));
            return true;
        }) { Targets = ["Soldier"] });

        token!.ActiveEffects.Should().BeSameAs(t.Facade.ContinuousEffects, "it was placed by the game's ZoneService");
        pumped.Should().Be((4, 4), "Giant Growth's +3/+3 applies through the game's layers");
    }

    // Reveal the top four; the player may put a permanent card from among them
    // into their hand; the rest go to the graveyard; then a Spawn.
    [Fact]
    [Validates("Malevolent Rumble", 1)]
    public async Task MalevolentRumble_RevealsFour_APermanentToHand_TheRestToTheGraveyard_AndASpawn()
    {
        var alice = new Seat
        {
            Hand = ["Malevolent Rumble", "Bonesplitter"], Lands = [CardSubtype.Forest, CardSubtype.Forest],
            // Two permanent cards among the four; Alice picks the second one offered.
            LibraryTop = ["Lightning Bolt", "Grizzly Bears", "Shock", "Llanowar Elves", "Opt"], Picks = ["Llanowar Elves"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        Creature? spawn = null;

        // Then the Spawn pays Bonesplitter's {1}: "Sacrifice this token: Add {C}."
        await Play(t, alice, bob, 1, 0,
            new Step(true, "Malevolent Rumble", () => true),
            new Step(true, "Bonesplitter", () => (spawn = Tokens(t, t.Alice).SingleOrDefault()) is not null));

        t.Find(t.Alice, "Llanowar Elves", ZoneType.Hand).Should().NotBeNull("the permanent card Alice chose from the four");
        foreach (var name in new[] { "Lightning Bolt", "Grizzly Bears", "Shock" })
            t.Find(t.Alice, name, ZoneType.Graveyard).Should().NotBeNull($"{name} was revealed and not taken");
        t.Find(t.Alice, "Opt", ZoneType.Library).Should().NotBeNull("only four were revealed");
        spawn.Should().NotBeNull("Rumble made a Spawn");
        spawn!.HasSubtype(CardSubtype.Eldrazi).Should().BeTrue();
        spawn.HasSubtype(CardSubtype.Spawn).Should().BeTrue();
        (spawn.GetPower(), spawn.GetToughness()).Should().Be((0, 1));
        spawn.GetEffectiveColors().Should().BeEmpty("colorless");
        t.Find(t.Alice, "Bonesplitter", ZoneType.Battlefield).Should().NotBeNull("the Spawn's {C} paid for it, with both Forests tapped");
        t.Alice.Zones.Battlefield.ContainsCard(spawn).Should().BeFalse("the Spawn was sacrificed for its mana");
    }

    // No permanent card among the four: nothing to hand, all four to the graveyard.
    [Fact]
    [Validates("Malevolent Rumble", 1)]
    public async Task MalevolentRumble_NoPermanentAmongTheFour_AllGoToTheGraveyard()
    {
        var alice = new Seat
        {
            Hand = ["Malevolent Rumble"], Lands = [CardSubtype.Forest, CardSubtype.Forest],
            LibraryTop = ["Lightning Bolt", "Shock", "Opt", "Giant Growth", "Grizzly Bears"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Malevolent Rumble", () => true));

        foreach (var name in new[] { "Lightning Bolt", "Shock", "Opt", "Giant Growth" })
            t.Find(t.Alice, name, ZoneType.Graveyard).Should().NotBeNull($"{name} is not a permanent card");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Library).Should().NotBeNull("the fifth card was not revealed");
        Tokens(t, t.Alice).Should().ContainSingle("the Spawn is made either way");
    }

    // "You may": declined, the permanent card goes to the graveyard too.
    [Fact]
    [Validates("Malevolent Rumble", 1)]
    public async Task MalevolentRumble_Declined_ThePermanentGoesToTheGraveyardToo()
    {
        var alice = new Seat
        {
            Hand = ["Malevolent Rumble"], Lands = [CardSubtype.Forest, CardSubtype.Forest],
            LibraryTop = ["Lightning Bolt", "Grizzly Bears", "Shock", "Opt"], DeclineChoices = true,
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Malevolent Rumble", () => true));

        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("declined: it goes with the rest");
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Hand).Should().BeNull();
        Tokens(t, t.Alice).Should().ContainSingle();
    }
}
