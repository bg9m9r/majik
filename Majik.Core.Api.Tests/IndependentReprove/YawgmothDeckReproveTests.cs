using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.IndependentReprove.ReproveKit;

namespace Majik.Core.Api.Tests.IndependentReprove;

/// <summary>
/// Independent re-proof of a sample of printed lines of every card in the
/// Yawgmoth deck (bg9m9r/majik#3825). Expectations are formed from each
/// card's Oracle text and the Comprehensive Rules (2025-11-14), not from the
/// deck's validation suite.
/// </summary>
public class YawgmothDeckReproveTests
{
    // Assaultron Invader (Walking Ballista's text): "This creature enters with X
    // +1/+1 counters on it." / "Remove a +1/+1 counter from this creature: It
    // deals 1 damage to any target." CR 107.3 (X), 614.1c (enters with counters),
    // 704.5f (0 toughness).
    [Fact]
    public async Task AssaultronInvader_EntersWithX_ThenPingsAndDiesAtZero()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Assaultron Invader"], Battlefield: ["Swamp", "Swamp", "Forest", "Forest"]), new Seat());
        int countersOnEntry = -1;
        var t1 = t;
        await t.RunAsync(t.InMain(
            () => Cast(t1.Hand(t1.Alice, "Assaultron Invader"), x: 2),
            () => { countersOnEntry = Plus(t1.Bf(t1.Alice, "Walking Ballista")); return Act(t1.Bf(t1.Alice, "Walking Ballista"), 1); },
            () => Act(t1.Bf(t1.Alice, "Walking Ballista"), 1)));
        NoProblems(t);
        Assert.Equal(2, countersOnEntry);
        Assert.Equal(18, t.Bob.LifeTotal);
        Assert.True(t.Alice.Has(ZoneType.Graveyard, "Walking Ballista"), "0/0 with no counters dies (CR 704.5f)");
    }

    // Yawgmoth: "Pay 1 life, Sacrifice another creature: Put a -1/-1 counter on up
    // to one target creature and draw a card." Young Wolf: undying (CR 702.93a).
    // A +1/+1 and a -1/-1 counter on one permanent are removed in pairs (CR 704.5q).
    // "{B}{B}, Discard a card: Proliferate." (CR 701.34a).
    [Fact]
    public async Task Yawgmoth_SacrificesUndyingWolf_CountersCancel_ThenProliferateKills()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Yawgmoth, Thran Physician", "Young Wolf", "Delighted Halfling", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var guide = t.Bf(t.Bob, "Goblin Guide");
        var yawg = t.Bf(t.Alice, "Yawgmoth, Thran Physician");
        int handBefore = 0, wolfPlusAfterFirst = -1, wolfPlusAfterSecond = -1, wolfMinusAfterSecond = -1, guideMinus = -1;
        // Sacrifice choices: Young Wolf first, then the Halfling.
        t.PreferNames.AddRange(["Young Wolf"]);
        t.PreferTargets.Add(guide.InstanceId);
        await t.RunAsync(t.InMain(
            () => { handBefore = t.Alice.Count(ZoneType.Hand); return Act(yawg, 0); },
            () =>
            {
                var wolf = t.Bf(t.Alice, "Young Wolf");
                wolfPlusAfterFirst = Plus(wolf);
                guideMinus = Minus(guide);
                t.PreferNames.Clear(); t.PreferNames.Add("Delighted Halfling");
                t.PreferTargets.Clear(); t.TargetOrder.Enqueue(wolf.InstanceId);
                return Act(yawg, 0);
            },
            () =>
            {
                var wolf = t.Bf(t.Alice, "Young Wolf");
                wolfPlusAfterSecond = Plus(wolf);
                wolfMinusAfterSecond = Minus(wolf);
                t.PreferTargets.Add(guide.InstanceId);
                return Act(yawg, 1);
            }));
        NoProblems(t);
        Assert.Equal(1, guideMinus);
        Assert.Equal(1, wolfPlusAfterFirst);
        Assert.Equal(0, wolfPlusAfterSecond);
        Assert.Equal(0, wolfMinusAfterSecond);
        Assert.Equal(18, t.Alice.LifeTotal);
        Assert.Equal(handBefore + 2 - 1, t.Alice.Count(ZoneType.Hand));
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"), "proliferate gave the 2/2 a second -1/-1 counter");
    }

    // Yawgmoth: "Protection from Humans" — can't be blocked by Humans (CR 702.16e).
    // Bob's Monastery Swiftspear (Human Monk) may not block it; his Goblin Guide may.
    [Fact]
    public async Task Yawgmoth_ProtectionFromHumans_HumanCannotBlockIt()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Yawgmoth, Thran Physician"]),
            new Seat(Battlefield: ["Monastery Swiftspear", "Goblin Guide"]));
        var yawg = t.Bf(t.Alice, "Yawgmoth, Thran Physician");
        var spear = t.Bf(t.Bob, "Monastery Swiftspear");
        var guide = t.Bf(t.Bob, "Goblin Guide");
        t.Attack.Add(yawg.InstanceId);
        await t.RunAsync(_ => null);
        NoProblems(t);
        var blocks = t.Prompts.Single(p => p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand)));
        var options = blocks.BlockOptions ?? [];
        Assert.DoesNotContain(options, o => o.BlockerId == spear.InstanceId && o.AttackerIds.Contains(yawg.InstanceId));
        Assert.Contains(options, o => o.BlockerId == guide.InstanceId && o.AttackerIds.Contains(yawg.InstanceId));
        Assert.Equal(18, t.Bob.LifeTotal);
    }

    // Agatha's Soul Cauldron: "{T}: Exile target card from a graveyard. When a
    // creature card is exiled this way, put a +1/+1 counter on target creature you
    // control." / "Creatures you control with +1/+1 counters on them have all
    // activated abilities of all creature cards exiled with Agatha's Soul
    // Cauldron." CR 603.12 (reflexive trigger), 613.1f (ability-granting layer).
    [Fact]
    public async Task AgathasSoulCauldron_ExilesYawgmoth_CounteredCreatureGainsAndUsesItsAbility()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Young Wolf", "Delighted Halfling"]),
            new Seat(Graveyard: ["Yawgmoth, Thran Physician"], Battlefield: ["Goblin Guide"]));
        var cauldron = t.Bf(t.Alice, "Agatha's Soul Cauldron");
        var wolf = t.Bf(t.Alice, "Young Wolf");
        var guide = t.Bf(t.Bob, "Goblin Guide");
        var yawg = t.In(t.Bob, ZoneType.Graveyard, "Yawgmoth, Thran Physician");
        t.PreferTargets.AddRange([guide.InstanceId, yawg.InstanceId, wolf.InstanceId]);
        t.PreferNames.Add("Delighted Halfling");
        int wolfCounters = -1, handBefore = -1; bool offered = false;
        await t.RunAsync(t.InMain(
            () => Act(cauldron),
            () =>
            {
                wolfCounters = Plus(wolf);
                var o = Offered(t.Prompts.Last(), wolf).FirstOrDefault();
                offered = o is not null;
                handBefore = t.Alice.Count(ZoneType.Hand);
                return o is null ? null : new ActivateAbilityCommand(wolf.InstanceId, o.AbilityId);
            }));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Exile, "Yawgmoth, Thran Physician"));
        Assert.Equal(1, wolfCounters);
        Assert.True(offered, "the countered creature has Yawgmoth's activated abilities (Cauldron line 2)");
        Assert.Equal(19, t.Alice.LifeTotal);
        Assert.Equal(handBefore + 1, t.Alice.Count(ZoneType.Hand));
        Assert.Equal(1, Minus(guide));
        Assert.True(t.Alice.Has(ZoneType.Graveyard, "Delighted Halfling"));
    }

    // Cauldron line 3, negative: a noncreature card exiled this way gives no
    // counter (the reflexive trigger's condition, CR 603.12).
    [Fact]
    public async Task AgathasSoulCauldron_ExilingANoncreatureCard_PutsNoCounter()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Young Wolf"]),
            new Seat(Graveyard: ["Lightning Bolt"]));
        await t.RunAsync(t.InMain(() => Act(t.Bf(t.Alice, "Agatha's Soul Cauldron"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Exile, "Lightning Bolt"));
        Assert.Equal(0, Plus(t.Bf(t.Alice, "Young Wolf")));
    }

    // Badgermole Cub: "Whenever you tap a creature for mana, add an additional {G}."
    // A triggered mana ability (CR 605.1b) resolves at once. Tapping a land adds nothing extra.
    [Fact]
    public async Task BadgermoleCub_CreatureTappedForMana_AddsG_LandDoesNot()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Badgermole Cub", "Delighted Halfling", "Swamp"]), new Seat());
        var halfling = t.Bf(t.Alice, "Delighted Halfling");
        var swamp = t.Bf(t.Alice, "Swamp");
        (int c, int g, int b) afterCreature = default, afterLand = default;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(halfling.InstanceId, "C"),
            () => { var m = t.Alice.ManaPool; afterCreature = (m.Colorless, m.Green, m.Black); return new ActivateManaAbilityCommand(swamp.InstanceId, "B"); },
            () => { var m = t.Alice.ManaPool; afterLand = (m.Colorless, m.Green, m.Black); return null; }));
        NoProblems(t);
        Assert.Equal((1, 1, 0), afterCreature);
        Assert.Equal((1, 1, 1), afterLand);
    }

    // Boseiju channel: "{1}{G}, Discard this card: Destroy target artifact,
    // enchantment, or nonbasic land an opponent controls. That player may search
    // their library for a land card with a basic land type, put it onto the
    // battlefield, then shuffle. This ability costs {1} less to activate for each
    // legendary creature you control." With Yawgmoth out it costs {G}. Wastes is a
    // basic land with no basic land type (CR 205.3i), so it cannot be found.
    [Fact]
    public async Task Boseiju_ChannelReducedByALegend_DestroysNonbasic_OpponentFindsTypedLand()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Boseiju, Who Endures"], Battlefield: ["Forest", "Yawgmoth, Thran Physician"]),
            new Seat(Battlefield: ["Sacred Foundry"], Library: ["Mountain"]));
        var boseiju = t.Hand(t.Alice, "Boseiju, Who Endures");
        await t.RunAsync(t.InMain(() => Act(boseiju)));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Sacred Foundry"));
        Assert.True(t.Alice.Has(ZoneType.Graveyard, "Boseiju, Who Endures"));
        Assert.True(t.Bob.Has(ZoneType.Battlefield, "Mountain"));
        Assert.False(t.Bob.Has(ZoneType.Battlefield, "Wastes"));
    }

    // Delighted Halfling: "{T}: Add one mana of any color. Spend this mana only to
    // cast a legendary spell, and that spell can't be countered." CR 101.2 / 701.6a:
    // a counterspell resolves but the spell stays on the stack and resolves.
    [Fact]
    public async Task DelightedHalfling_ManaForALegend_MakesItUncounterable()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grist, the Hunger Tide"], Battlefield: ["Delighted Halfling", "Forest", "Swamp"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var halfling = t.Bf(t.Alice, "Delighted Halfling");
        var countered = false;
        await t.RunAsync(
            t.InMain(
                () => new ActivateManaAbilityCommand(halfling.InstanceId, "B"),
                () => Cast(t.Hand(t.Alice, "Grist, the Hunger Tide"))),
            bob: p =>
            {
                if (countered || t.StackCount != 1 || !t.Bob.Has(ZoneType.Hand, "Counterspell")) return null;
                countered = true;
                return Cast(t.Hand(t.Bob, "Counterspell"));
            });
        NoProblems(t);
        Assert.True(countered);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Counterspell"), "Counterspell was cast and resolved");
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Grist, the Hunger Tide"), "Grist could not be countered");
    }

    // Delighted Halfling, negative: its restricted mana can't pay for a nonlegendary
    // spell (CR 106.6).
    [Fact]
    public async Task DelightedHalfling_RestrictedManaCannotCastANonlegendarySpell()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Fatal Push"], Battlefield: ["Delighted Halfling"]), new Seat(Battlefield: ["Goblin Guide"]));
        var halfling = t.Bf(t.Alice, "Delighted Halfling");
        bool? castable = null; int black = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(halfling.InstanceId, "B"),
            () => { black = t.Alice.ManaPool.Black; castable = Castable(t.Prompts.Last(), t.Hand(t.Alice, "Fatal Push")); return null; }));
        NoProblems(t);
        Assert.Equal(1, black);
        Assert.False(castable);
        Assert.True(t.Bob.Has(ZoneType.Battlefield, "Goblin Guide"));
    }

    // Dredger's Insight: "Whenever one or more artifact and/or creature cards leave
    // your graveyard, you gain 1 life." Endurance: "When this creature enters, up to
    // one target player puts all the cards from their graveyard on the bottom of
    // their library in a random order." Two creature cards leaving at once: one trigger.
    // Fails today: Endurance's graveyard-to-library move is made outside the zone
    // service and announced to nothing, so no "leaves your graveyard" trigger sees it.
    [Fact(Skip = "#3933: a graveyard card put into a library is not announced, so Dredger's Insight never sees it leave")]
    public async Task DredgersInsight_EnduranceEmptiesGraveyard_GainsExactlyOne()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Endurance"], Battlefield: ["Dredger's Insight", "Forest", "Forest", "Forest"],
                Graveyard: ["Young Wolf", "Plague Engineer", "Forest"]),
            new Seat(Graveyard: ["Lightning Bolt"]));
        t.PreferTargets.Add(t.Alice.Id);
        var libBefore = t.Alice.Count(ZoneType.Library);
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Endurance"))));
        NoProblems(t);
        Assert.Equal(0, t.Alice.Count(ZoneType.Graveyard));
        Assert.Equal(21, t.Alice.LifeTotal);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Lightning Bolt"), "only the target player's graveyard moves");
    }

    // Dredger's Insight line 1 through a graveyard-to-exile move.
    [Fact]
    public async Task DredgersInsight_CauldronExilesOwnCreatureCard_GainsOne()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Dredger's Insight", "Agatha's Soul Cauldron"], Graveyard: ["Young Wolf"]),
            new Seat());
        await t.RunAsync(t.InMain(() => Act(t.Bf(t.Alice, "Agatha's Soul Cauldron"))));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Exile, "Young Wolf"));
        Assert.Equal(21, t.Alice.LifeTotal);
    }

    // Dredger's Insight: "When this enchantment enters, mill four cards. You may put
    // an artifact, creature, or land card from among the milled cards into your hand."
    [Fact]
    public async Task DredgersInsight_Enters_MillsFour_OneLandBackToHand()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Dredger's Insight"], Battlefield: ["Forest", "Forest"]), new Seat());
        var lib = 0;
        await t.RunAsync(t.InMain(() => { lib = t.Alice.Count(ZoneType.Library); return Cast(t.Hand(t.Alice, "Dredger's Insight")); }));
        NoProblems(t);
        Assert.Equal(lib - 4, t.Alice.Count(ZoneType.Library));
        Assert.Equal(3, t.Alice.Count(ZoneType.Graveyard));
        Assert.Equal(1, t.Alice.Count(ZoneType.Hand));
    }

    // Endurance: "Evoke—Exile a green card from your hand." CR 702.74a: it is
    // sacrificed when it enters; its enters trigger still resolves.
    [Fact]
    public async Task Endurance_Evoked_ExilesGreenCard_IsSacrificed_EntersTriggerStillResolves()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Endurance", "Young Wolf"]),
            new Seat(Graveyard: ["Lightning Bolt", "Goblin Guide"]));
        var endurance = t.Hand(t.Alice, "Endurance");
        string? evoke = null;
        var bobLib = 0;
        await t.RunAsync(t.InMain(() =>
        {
            evoke = Option(t.Prompts.Last(), endurance, "Evoke")?.Id;
            bobLib = t.Bob.Count(ZoneType.Library);
            return evoke is null ? null : Cast(endurance, option: evoke);
        }));
        NoProblems(t);
        Assert.NotNull(evoke);
        Assert.True(t.Alice.Has(ZoneType.Exile, "Young Wolf"));
        Assert.True(t.Alice.Has(ZoneType.Graveyard, "Endurance"));
        Assert.Equal(0, t.Bob.Count(ZoneType.Graveyard));
        Assert.Equal(bobLib + 2, t.Bob.Count(ZoneType.Library));
    }

    // Endurance: "Flash" (CR 702.8a) — cast in the opponent's upkeep.
    [Fact]
    public async Task Endurance_Flash_CastOnTheOpponentsTurn()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Endurance"], Battlefield: ["Forest", "Forest", "Forest"]), new Seat());
        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || t.AliceTurn || t.Facade.CurrentPhase != Majik.Core.StateMachine.StepStateType.Upkeep || t.StackCount > 0) return null;
            cast = true;
            return Cast(t.Hand(t.Alice, "Endurance"));
        }, maxTurns: 2);
        NoProblems(t);
        Assert.True(cast);
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Endurance"));
    }

    // Dryad Arbor is a land creature: played as the land drop, it has summoning
    // sickness, so its {T} mana ability can't be activated this turn (CR 302.6).
    [Fact]
    public async Task DryadArbor_PlayedAsLand_IsASummoningSickCreature()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Dryad Arbor"]), new Seat());
        var arbor = t.Hand(t.Alice, "Dryad Arbor");
        bool? manaOffered = null;
        await t.RunAsync(t.InMain(
            () => new PlayLandCommand(arbor.InstanceId),
            () => { manaOffered = Offered(t.Prompts.Last(), arbor, "Mana").Any(); return null; }));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Dryad Arbor"));
        Assert.IsAssignableFrom<Creature>(arbor);
        Assert.Contains(Majik.Core.Cards.Types.CardSubtype.Forest, arbor.Subtypes);
        Assert.False(manaOffered);
    }

    // Fatal Push revolt: "Destroy that creature if it has mana value 4 or less
    // instead if a permanent left the battlefield under your control this turn."
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FatalPush_Revolt_KillsMV3_OnlyAfterAPermanentLeft(bool crackFetch)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fatal Push"], Battlefield: ["Verdant Catacombs", "Swamp"], Library: ["Forest"]),
            new Seat(Battlefield: ["Plague Engineer"]));
        t.PreferTargets.Add(t.Bf(t.Bob, "Plague Engineer").InstanceId);
        var steps = new List<Func<GameCommand?>>();
        if (crackFetch) steps.Add(() => Act(t.Bf(t.Alice, "Verdant Catacombs")));
        steps.Add(() => Cast(t.Hand(t.Alice, "Fatal Push")));
        await t.RunAsync(t.InMain(steps.ToArray()));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Graveyard, "Fatal Push"));
        Assert.Equal(crackFetch, t.Bob.Has(ZoneType.Graveyard, "Plague Engineer"));
    }

    // Basic lands: "({T}: Add {C}.)" intrinsic mana ability by subtype (CR 305.6).
    [Theory]
    [InlineData("Forest", "G")]
    [InlineData("Swamp", "B")]
    [InlineData("Mountain", "R")]
    public async Task BasicLand_TapsForItsColour(string land, string colour)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [land]), new Seat());
        Majik.Core.ValueObjects.ManaPool? pool = null;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(t.Bf(t.Alice, land).InstanceId, colour),
            () => { pool = t.Alice.ManaPool; return null; }));
        NoProblems(t);
        Assert.Equal(1, colour switch { "G" => pool!.Green, "B" => pool!.Black, _ => pool!.Red });
        Assert.Equal(1, pool!.Total);
    }

    // Green Sun's Zenith: "Search your library for a green creature card with mana
    // value X or less, put it onto the battlefield, then shuffle. Shuffle Green
    // Sun's Zenith into its owner's library." X=0 finds Dryad Arbor, not Young Wolf (MV 1).
    [Fact]
    public async Task GreenSunsZenith_XZero_FindsDryadArbor_AndShufflesItselfIn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Green Sun's Zenith"], Battlefield: ["Forest"], Library: ["Young Wolf", "Dryad Arbor"]),
            new Seat());
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Green Sun's Zenith"), x: 0)));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Dryad Arbor"));
        Assert.True(t.Alice.Has(ZoneType.Library, "Young Wolf"));
        Assert.True(t.Alice.Has(ZoneType.Library, "Green Sun's Zenith"));
        Assert.False(t.Alice.Has(ZoneType.Graveyard, "Green Sun's Zenith"));
    }

    // Grist: "As long as Grist isn't on the battlefield, it's a 1/1 Insect creature
    // in addition to its other types." So Green Sun's Zenith for 3 finds it; on the
    // battlefield it's a planeswalker only, with 3 loyalty (CR 306.5b).
    [Fact]
    public async Task Grist_IsACreatureInTheLibrary_FoundByZenith_APlaneswalkerOnceThere()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Green Sun's Zenith"], Battlefield: ["Forest", "Forest", "Forest", "Forest"], Library: ["Grist, the Hunger Tide"]),
            new Seat());
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Green Sun's Zenith"), x: 3)));
        NoProblems(t);
        var grist = t.Bf(t.Alice, "Grist, the Hunger Tide");
        Assert.DoesNotContain(Majik.Core.Cards.Types.CardType.Creature, grist.CardTypes);
        Assert.Contains(Majik.Core.Cards.Types.CardType.Planeswalker, grist.CardTypes);
        Assert.Equal(3, ((Planeswalker)grist).Loyalty);
    }

    // Grist: "−2: You may sacrifice a creature. When you do, destroy target creature
    // or planeswalker." Sacrificing Young Wolf: undying returns it (CR 702.93a).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Grist_MinusTwo_SacrificeThenDestroy_OnlyWhenYouDo(bool sacrifice)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Grist, the Hunger Tide", "Young Wolf"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        t.YesNoAnswer = sacrifice;
        t.PreferTargets.Add(t.Bf(t.Bob, "Goblin Guide").InstanceId);
        var grist = t.Bf(t.Alice, "Grist, the Hunger Tide");
        await t.RunAsync(t.InMain(() => Loyalty(grist, -2)));
        NoProblems(t);
        Assert.Equal(1, ((Planeswalker)grist).Loyalty);
        Assert.Equal(sacrifice, t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
        var wolf = t.Bf(t.Alice, "Young Wolf");
        Assert.Equal(sacrifice ? 1 : 0, Plus(wolf));
    }

    // Grist: "+1: Create a 1/1 black and green Insect creature token, then mill a
    // card. If an Insect card was milled this way, put a loyalty counter on Grist and
    // repeat this process." A library of Wastes: one token, one card milled, no repeat.
    [Fact]
    public async Task Grist_PlusOne_TokenAndMill_NoRepeatWithoutAnInsect()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Grist, the Hunger Tide"]), new Seat());
        var grist = t.Bf(t.Alice, "Grist, the Hunger Tide");
        await t.RunAsync(t.InMain(() => Loyalty(grist, 1)));
        NoProblems(t);
        Assert.Equal(4, ((Planeswalker)grist).Loyalty);
        var insects = t.Alice.Cards(ZoneType.Battlefield).Where(c => c.Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Insect)).ToList();
        var insect = Assert.Single(insects);
        Assert.True(((Permanent)insect).IsToken);
        Assert.Equal((1, 1), (Cr(insect).Power, Cr(insect).Toughness));
        Assert.Equal(1, t.Alice.Count(ZoneType.Graveyard));
    }

    // Malevolent Rumble: "Reveal the top four cards of your library. You may put a
    // permanent card from among them into your hand. Put the rest into your
    // graveyard. Create a 0/1 colorless Eldrazi Spawn creature token with
    // 'Sacrifice this token: Add {C}.'"
    [Fact]
    public async Task MalevolentRumble_OneToHand_ThreeToGraveyard_AndASpawn()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Malevolent Rumble"], Battlefield: ["Forest", "Forest"]), new Seat());
        var lib = 0;
        await t.RunAsync(t.InMain(() => { lib = t.Alice.Count(ZoneType.Library); return Cast(t.Hand(t.Alice, "Malevolent Rumble")); }));
        NoProblems(t);
        Assert.Equal(lib - 4, t.Alice.Count(ZoneType.Library));
        Assert.Equal(1, t.Alice.Count(ZoneType.Hand));
        Assert.Equal(4, t.Alice.Count(ZoneType.Graveyard)); // three revealed + the Rumble
        var spawn = t.Bf(t.Alice, "Eldrazi Spawn");
        Assert.Equal((0, 1), (Cr(spawn).Power, Cr(spawn).Toughness));
        Assert.True(((Permanent)spawn).IsToken);
    }

    // Fetchlands: "{T}, Pay 1 life, Sacrifice this land: Search your library for an
    // X or Y card, put it onto the battlefield, then shuffle." The search finds a
    // card by land type (CR 205.3i, 701.23); the offered cards are only of those types.
    [Theory]
    [InlineData("Misty Rainforest", "Forest", "Swamp")]
    [InlineData("Verdant Catacombs", "Swamp", "Mountain")]
    [InlineData("Windswept Heath", "Plains", "Swamp")]
    [InlineData("Arid Mesa", "Mountain", "Forest")]
    [InlineData("Bloodstained Mire", "Swamp", "Forest")]
    [InlineData("Scalding Tarn", "Mountain", "Plains")]
    [InlineData("Wooded Foothills", "Forest", "Plains")]
    public async Task Fetchland_PaysLife_FindsOnlyItsTypes(string fetch, string found, string decoy)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [fetch], Library: [decoy, found]), new Seat());
        await t.RunAsync(t.InMain(() => Act(t.Bf(t.Alice, fetch))));
        NoProblems(t);
        Assert.Equal(19, t.Alice.LifeTotal);
        Assert.True(t.Alice.Has(ZoneType.Graveyard, fetch));
        Assert.True(t.Alice.Has(ZoneType.Battlefield, found));
        Assert.True(t.Alice.Has(ZoneType.Library, decoy));
        var search = t.Prompts.LastOrDefault(p => p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)));
        Assert.NotNull(search);
        Assert.All(search!.Candidates ?? [], c => Assert.Equal(found, c.Name));
    }

    // Overgrown Tomb: "As this land enters, you may pay 2 life. If you don't, it
    // enters tapped." (CR 614.1c) — fetched by Verdant Catacombs, both answers.
    [Theory]
    [InlineData(true, 17, false)]
    [InlineData(false, 19, true)]
    public async Task OvergrownTomb_FetchedIn_PayTwoOrEnterTapped(bool pay, int life, bool tapped)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Verdant Catacombs"], Library: ["Overgrown Tomb"]), new Seat());
        t.YesNoAnswer = pay;
        await t.RunAsync(t.InMain(() => Act(t.Bf(t.Alice, "Verdant Catacombs"))));
        NoProblems(t);
        Assert.Equal(life, t.Alice.LifeTotal);
        Assert.Equal(tapped, Tapped(t.Bf(t.Alice, "Overgrown Tomb")));
    }

    // Nature's Claim: "Destroy target artifact or enchantment. Its controller gains 4 life."
    [Fact]
    public async Task NaturesClaim_DestroysEnchantment_ItsControllerGainsFour()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Nature's Claim"], Battlefield: ["Forest"]), new Seat(Battlefield: ["Dredger's Insight"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Nature's Claim"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Dredger's Insight"));
        Assert.Equal(24, t.Bob.LifeTotal);
        Assert.Equal(20, t.Alice.LifeTotal);
    }

    // Orcish Bowmasters: "When this creature enters ... this creature deals 1 damage
    // to any target. Then amass Orcs 1." Amass (CR 701.47a) creates a 0/0 Orc Army
    // with a +1/+1 counter.
    [Fact]
    public async Task OrcishBowmasters_Enters_PingsAndAmasses()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Orcish Bowmasters"], Battlefield: ["Swamp", "Swamp"]), new Seat());
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Orcish Bowmasters"))));
        NoProblems(t);
        Assert.Equal(19, t.Bob.LifeTotal);
        var army = t.Alice.Cards(ZoneType.Battlefield).Single(c => c.Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Army));
        Assert.Equal(1, Plus(army));
        Assert.Equal((1, 1), (Cr(army).Power, Cr(army).Toughness));
    }

    // Orcish Bowmasters: "whenever an opponent draws a card except the first one they
    // draw in each of their draw steps". Bob's draw-step draw: nothing; his Sunbaked
    // Canyon draw: 1 damage and amass.
    [Fact]
    public async Task OrcishBowmasters_OpponentsExtraDraw_Triggers_DrawStepDrawDoesNot()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Orcish Bowmasters"]),
            new Seat(Battlefield: ["Sunbaked Canyon", "Mountain"]));
        var drew = false;
        await t.RunAsync(_ => null, bob: p =>
        {
            if (drew || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            drew = true;
            return Act(t.Bf(t.Bob, "Sunbaked Canyon"));
        }, maxTurns: 2);
        NoProblems(t);
        Assert.True(drew);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Sunbaked Canyon"));
        Assert.Equal(19, t.Bob.LifeTotal);
        var army = t.Alice.Cards(ZoneType.Battlefield).Single(c => c.Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Army));
        Assert.Equal(1, Plus(army));
    }

    // Pick Your Poison: "• Each opponent sacrifices a creature with flying of their choice."
    [Fact]
    public async Task PickYourPoison_FlyingMode_OnlyAFlyerIsSacrificed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pick Your Poison"], Battlefield: ["Forest"]),
            new Seat(Battlefield: ["Goblin Guide", "Birds of Paradise"]));
        t.ChoiceAnswer = null;
        t.ModeAnswer = 2;
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Pick Your Poison"))));
        NoProblems(t);
        var modes = t.Prompts.First(p => p.ModeOptions is not null).ModeOptions!;
        Assert.Contains("flying", modes.Single(m => m.Index == 2).Text);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Birds of Paradise"));
        Assert.True(t.Bob.Has(ZoneType.Battlefield, "Goblin Guide"));
    }

    // Pick Your Poison: "• Each opponent sacrifices an artifact of their choice."
    [Fact]
    public async Task PickYourPoison_ArtifactMode_OneArtifactIsSacrificed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pick Your Poison"], Battlefield: ["Forest"]),
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Goblin Guide"]));
        t.ModeAnswer = 0;
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Pick Your Poison"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Agatha's Soul Cauldron"));
        Assert.True(t.Bob.Has(ZoneType.Battlefield, "Goblin Guide"));
    }

    // Plague Engineer: "As this creature enters, choose a creature type." /
    // "Creatures of the chosen type your opponents control get -1/-1."
    [Fact]
    public async Task PlagueEngineer_NamingGoblin_ShrinksOnlyOpponentsGoblins()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Plague Engineer"], Battlefield: ["Swamp", "Swamp", "Swamp", "Goblin Guide"]),
            new Seat(Battlefield: ["Goblin Guide", "Monastery Swiftspear"]));
        t.PreferNames.Add("Goblin");
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Plague Engineer"))));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Plague Engineer"));
        var bobs = Cr(t.Bf(t.Bob, "Goblin Guide"));
        Assert.Equal((1, 1), (bobs.Power, bobs.Toughness));
        var mine = Cr(t.Bf(t.Alice, "Goblin Guide"));
        Assert.Equal((2, 2), (mine.Power, mine.Toughness));
        var spear = Cr(t.Bf(t.Bob, "Monastery Swiftspear"));
        Assert.Equal((1, 2), (spear.Power, spear.Toughness));
    }

    // Sheoldred's Edict: "• Each opponent sacrifices a planeswalker of their choice."
    [Fact]
    public async Task SheoldredsEdict_PlaneswalkerMode_SacrificesGristNotTheCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Sheoldred's Edict"], Battlefield: ["Swamp", "Swamp"]),
            new Seat(Battlefield: ["Grist, the Hunger Tide", "Goblin Guide"]));
        t.ModeAnswer = 2;
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Sheoldred's Edict"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Grist, the Hunger Tide"));
        Assert.True(t.Bob.Has(ZoneType.Battlefield, "Goblin Guide"));
    }

    // Spymaster's Vault: "{B}, {T}: Target creature you control connives X, where X
    // is the number of creatures that died this turn." Connive (CR 701.50a): draw X,
    // discard X, a +1/+1 counter for each nonland card discarded.
    [Fact]
    public async Task SpymastersVault_ConnivesForCreaturesThatDied()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fatal Push", "Lightning Bolt"], Battlefield: ["Swamp", "Swamp", "Spymaster's Vault", "Delighted Halfling"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        t.PreferTargets.Add(t.Bf(t.Bob, "Goblin Guide").InstanceId);
        var swamp = t.Alice.Cards(ZoneType.Battlefield).First(c => c.Name == "Swamp");
        int handBefore = -1, gyBefore = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(swamp.InstanceId, "B"),
            () => Cast(t.Hand(t.Alice, "Fatal Push")),
            () => { handBefore = t.Alice.Count(ZoneType.Hand); gyBefore = t.Alice.Count(ZoneType.Graveyard); return Act(t.Bf(t.Alice, "Spymaster's Vault")); }));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
        Assert.Equal(handBefore, t.Alice.Count(ZoneType.Hand));
        Assert.Equal(gyBefore + 1, t.Alice.Count(ZoneType.Graveyard));
        var discarded = t.Alice.Cards(ZoneType.Graveyard).Last();
        var nonland = !discarded.CardTypes.Contains(Majik.Core.Cards.Types.CardType.Land);
        Assert.Equal(nonland ? 1 : 0, Plus(t.Bf(t.Alice, "Delighted Halfling")));
    }

    // Spymaster's Vault: "This land enters tapped unless you control a Swamp."
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpymastersVault_EntersTappedUnlessYouControlASwamp(bool swamp)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Spymaster's Vault"], Battlefield: swamp ? ["Swamp"] : ["Forest"]), new Seat());
        await t.RunAsync(t.InMain(() => new PlayLandCommand(t.Hand(t.Alice, "Spymaster's Vault").InstanceId)));
        NoProblems(t);
        Assert.Equal(!swamp, Tapped(t.Bf(t.Alice, "Spymaster's Vault")));
    }

    // Thoughtseize: "Target player reveals their hand. You choose a nonland card
    // from it. That player discards that card. You lose 2 life."
    [Fact]
    public async Task Thoughtseize_TakesTheNonland_CasterLosesTwo()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Thoughtseize"], Battlefield: ["Swamp"]), new Seat(Hand: ["Mountain", "Lightning Bolt"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Thoughtseize"))));
        NoProblems(t);
        Assert.Equal(18, t.Alice.LifeTotal);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Lightning Bolt"));
        Assert.True(t.Bob.Has(ZoneType.Hand, "Mountain"));
    }

    // Toxic Deluge: "As an additional cost to cast this spell, pay X life." / "All
    // creatures get -X/-X until end of turn." Young Wolf returns by undying as a new
    // object (CR 400.7) that the -X/-X does not affect (CR 611.2c).
    [Fact]
    public async Task ToxicDeluge_PayXLife_ShrinksAll_UndyingWolfReturnsUnaffected()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Toxic Deluge"], Battlefield: ["Swamp", "Swamp", "Swamp", "Young Wolf"]),
            new Seat(Battlefield: ["Goblin Guide", "Monastery Swiftspear"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Toxic Deluge"), x: 2)));
        NoProblems(t);
        Assert.Equal(18, t.Alice.LifeTotal);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Monastery Swiftspear"));
        var wolf = Cr(t.Bf(t.Alice, "Young Wolf"));
        Assert.Equal((2, 2), (wolf.Power, wolf.Toughness));
    }

    // Underground Mortuary: "This land enters tapped." / "When this land enters, surveil 1."
    [Fact]
    public async Task UndergroundMortuary_EntersTapped_AndSurveils()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Underground Mortuary"]), new Seat());
        t.SurveilToGraveyard = true;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(t.Hand(t.Alice, "Underground Mortuary").InstanceId)));
        NoProblems(t);
        Assert.True(Tapped(t.Bf(t.Alice, "Underground Mortuary")));
        Assert.Equal(1, t.Alice.Count(ZoneType.Graveyard));
    }

    // Wastewood Verge: "{T}: Add {B}. Activate only if you control a Swamp or a Forest."
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WastewoodVerge_BlackOnlyWithASwampOrForest(bool forest)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fatal Push"], Battlefield: forest ? ["Wastewood Verge", "Forest"] : ["Wastewood Verge", "Mountain"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        bool? castable = null;
        await t.RunAsync(t.InMain(() =>
        {
            var push = t.Hand(t.Alice, "Fatal Push");
            castable = Castable(t.Prompts.Last(), push);
            return castable == true ? Cast(push) : null;
        }));
        NoProblems(t);
        Assert.Equal(forest, castable);
        Assert.Equal(forest, t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
    }
}
