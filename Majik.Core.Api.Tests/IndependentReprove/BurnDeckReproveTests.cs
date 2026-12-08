using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.IndependentReprove.ReproveKit;

namespace Majik.Core.Api.Tests.IndependentReprove;

/// <summary>
/// Independent re-proof of a sample of printed lines of every card in the
/// Burn deck (Majik-Gaming-LLC/majik#3827). Expectations are formed from each card's
/// Oracle text and the Comprehensive Rules (2025-11-14), not from the deck's
/// validation suite. The fetchlands and basics shared with the Yawgmoth deck
/// are probed in <see cref="YawgmothDeckReproveTests"/>.
/// </summary>
public class BurnDeckReproveTests
{
    // Barbarian Ring: "{T}: Add {R}. This land deals 1 damage to you." /
    // "Threshold — {R}, {T}, Sacrifice this land: It deals 2 damage to any target.
    // Activate only if there are seven or more cards in your graveyard."
    [Theory]
    [InlineData(7, true)]
    [InlineData(6, false)]
    public async Task BarbarianRing_Threshold_OnlyWithSevenInGraveyard(int cards, bool offered)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Barbarian Ring", "Mountain"], Graveyard: Enumerable.Repeat("Lightning Bolt", cards).ToArray()),
            new Seat());
        var ring = t.Bf(t.Alice, "Barbarian Ring");
        bool? wasOffered = null;
        await t.RunAsync(t.InMain(() =>
        {
            wasOffered = Offered(t.Prompts.Last(), ring).Any();
            return wasOffered == true ? Act(ring) : null;
        }));
        NoProblems(t);
        Assert.Equal(offered, wasOffered);
        Assert.Equal(offered ? 18 : 20, t.Bob.LifeTotal);
        Assert.Equal(20, t.Alice.LifeTotal);
    }

    [Fact]
    public async Task BarbarianRing_ManaAbility_DealsOneToYou()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Barbarian Ring"]), new Seat());
        int red = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(t.Bf(t.Alice, "Barbarian Ring").InstanceId, "R"),
            () => { red = t.Alice.ManaPool.Red; return null; }));
        NoProblems(t);
        Assert.Equal(1, red);
        Assert.Equal(19, t.Alice.LifeTotal);
    }

    // Boltwave: "Boltwave deals 3 damage to each opponent." Eidolon of the Great
    // Revel (the opponent's): "Whenever a player casts a spell with mana value 3 or
    // less, this creature deals 2 damage to that player."
    [Fact]
    public async Task Boltwave_HitsEachOpponent_OpponentsEidolonPunishesTheCaster()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Boltwave"], Battlefield: ["Mountain"]), new Seat(Battlefield: ["Eidolon of the Great Revel"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Boltwave"))));
        NoProblems(t);
        Assert.Equal(17, t.Bob.LifeTotal);
        Assert.Equal(18, t.Alice.LifeTotal);
    }

    // Eidolon: a spell's mana value on the stack includes X (CR 202.3e), so
    // Assaultron Invader ({X}{X}) cast with X=2 has mana value 4: no trigger. With
    // X=1 (mana value 2) it triggers.
    [Theory]
    [InlineData(2, 20)]
    [InlineData(1, 18)]
    public async Task Eidolon_ReadsManaValueWithX(int x, int aliceLife)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Assaultron Invader"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Eidolon of the Great Revel"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Assaultron Invader"), x: x)));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Walking Ballista"));
        Assert.Equal(aliceLife, t.Alice.LifeTotal);
    }

    // Boros Charm: "• Permanents you control gain indestructible until end of turn."
    // Lethal damage does not destroy an indestructible creature (CR 702.12b).
    [Fact]
    public async Task BorosCharm_Indestructible_SurvivesABolt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Boros Charm", "Lightning Bolt"], Battlefield: ["Sacred Foundry", "Mountain", "Mountain", "Goblin Guide"]),
            new Seat());
        var guide = t.Bf(t.Alice, "Goblin Guide");
        t.ModeAnswer = 1;
        int damage = -1;
        await t.RunAsync(t.InMain(
            () => Cast(t.Hand(t.Alice, "Boros Charm")),
            () => { t.PreferTargets.Add(guide.InstanceId); return Cast(t.Hand(t.Alice, "Lightning Bolt")); },
            () => { damage = Cr(guide).Damage; return null; }));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Graveyard, "Lightning Bolt"));
        Assert.True(t.Alice.Has(ZoneType.Battlefield, "Goblin Guide"));
        Assert.Equal(3, damage); // marked until cleanup (CR 514.2)
    }

    // Boros Charm: "• Boros Charm deals 4 damage to target player or planeswalker."
    [Fact]
    public async Task BorosCharm_FourToAPlayer()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Boros Charm"], Battlefield: ["Sacred Foundry", "Mountain"]), new Seat());
        t.ModeAnswer = 0;
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Boros Charm"))));
        NoProblems(t);
        Assert.Equal(16, t.Bob.LifeTotal);
    }

    // Elegant Parlor: "This land enters tapped." / "When this land enters, surveil 1."
    [Fact]
    public async Task ElegantParlor_EntersTapped_AndSurveils()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Elegant Parlor"]), new Seat());
        t.SurveilToGraveyard = true;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(t.Hand(t.Alice, "Elegant Parlor").InstanceId)));
        NoProblems(t);
        Assert.True(Tapped(t.Bf(t.Alice, "Elegant Parlor")));
        Assert.Equal(1, t.Alice.Count(ZoneType.Graveyard));
    }

    // Goblin Guide: haste (CR 702.10) / "Whenever this creature attacks, defending
    // player reveals the top card of their library. If it's a land card, that player
    // puts it into their hand."
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GoblinGuide_HastyAttack_GivesTheDefenderTheirTopLand(bool topIsLand)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Goblin Guide"], Battlefield: ["Mountain"]),
            topIsLand ? new Seat() : new Seat(Wastes: 0, Library: Enumerable.Repeat("Lightning Bolt", 15).ToArray()));
        int bobHand = -1;
        await t.RunAsync(t.InMain(
            () => Cast(t.Hand(t.Alice, "Goblin Guide")),
            () => { t.Attack.Add(t.Bf(t.Alice, "Goblin Guide").InstanceId); bobHand = t.Bob.Count(ZoneType.Hand); return null; }));
        NoProblems(t);
        Assert.Equal(18, t.Bob.LifeTotal);
        Assert.Equal(topIsLand ? bobHand + 1 : bobHand, t.Bob.Count(ZoneType.Hand));
    }

    // Inspiring Vantage: "This land enters tapped unless you control two or fewer other lands."
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task InspiringVantage_TappedWithThreeOtherLands(int others, bool tapped)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Inspiring Vantage"], Battlefield: Enumerable.Repeat("Mountain", others).ToArray()), new Seat());
        await t.RunAsync(t.InMain(() => new PlayLandCommand(t.Hand(t.Alice, "Inspiring Vantage").InstanceId)));
        NoProblems(t);
        Assert.Equal(tapped, Tapped(t.Bf(t.Alice, "Inspiring Vantage")));
    }

    // Lava Spike: "Lava Spike deals 3 damage to target player or planeswalker."
    // A creature is not a legal target; a planeswalker at 0 loyalty dies (CR 704.5i).
    [Fact]
    public async Task LavaSpike_CanHitAPlaneswalker_NotACreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lava Spike"], Battlefield: ["Mountain"]),
            new Seat(Battlefield: ["Grist, the Hunger Tide", "Goblin Guide"]));
        t.PreferTargets.Add(t.Bf(t.Bob, "Grist, the Hunger Tide").InstanceId);
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Lava Spike"))));
        NoProblems(t);
        var prompt = t.Prompts.First(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        Assert.DoesNotContain(prompt.Candidates ?? [], c => c.Name == "Goblin Guide");
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Grist, the Hunger Tide"));
        Assert.Equal(20, t.Bob.LifeTotal);
    }

    // Lightning Bolt: "Lightning Bolt deals 3 damage to any target." A Bolt whose
    // only target is gone when it resolves does nothing (CR 608.2b): the second
    // Bolt, cast in response, kills the creature first.
    [Fact]
    public async Task LightningBolt_KillsACreature_AndFizzlesWhenItsTargetIsGone()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Lightning Bolt"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        t.PreferTargets.Add(t.Bf(t.Bob, "Goblin Guide").InstanceId);
        var responded = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            var bolts = t.Alice.Cards(ZoneType.Hand).Where(c => c.Name == "Lightning Bolt").ToList();
            if (t.StackCount == 0 && bolts.Count == 2) return Cast(bolts[0]);
            if (t.StackCount == 1 && bolts.Count == 1 && !responded) { responded = true; return Cast(bolts[0]); }
            return null;
        });
        NoProblems(t);
        Assert.True(responded);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
        Assert.Equal(20, t.Bob.LifeTotal);
        Assert.Equal(2, t.Alice.Cards(ZoneType.Graveyard).Count(c => c.Name == "Lightning Bolt"));
    }

    // Monastery Swiftspear: haste; prowess (CR 702.108a: +1/+1 until end of turn
    // for each noncreature spell its controller casts).
    [Fact]
    public async Task MonasterySwiftspear_ProwessCountsOnlyNoncreatureSpells_AndAttacksAtOnce()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Monastery Swiftspear", "Goblin Guide", "Lightning Bolt", "Lava Spike"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat(Wastes: 0, Library: Enumerable.Repeat("Lightning Bolt", 15).ToArray()));
        (int, int) size = default;
        await t.RunAsync(t.InMain(
            () => Cast(t.Hand(t.Alice, "Monastery Swiftspear")),
            () => Cast(t.Hand(t.Alice, "Goblin Guide")),
            () => Cast(t.Hand(t.Alice, "Lightning Bolt")),
            () => Cast(t.Hand(t.Alice, "Lava Spike")),
            () =>
            {
                var spear = Cr(t.Bf(t.Alice, "Monastery Swiftspear"));
                size = (spear.Power, spear.Toughness);
                t.Attack.Add(spear.InstanceId);
                return null;
            }));
        NoProblems(t);
        Assert.Equal((3, 4), size);
        Assert.Equal(20 - 3 - 3 - 3, t.Bob.LifeTotal);
    }

    // Path to Exile: "Exile target creature. Its controller may search their library
    // for a basic land card, put that card onto the battlefield tapped, then shuffle."
    [Fact]
    public async Task PathToExile_ExilesCreature_ControllerGetsATappedBasic()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Path to Exile"], Battlefield: ["Sacred Foundry"]),
            new Seat(Battlefield: ["Goblin Guide"], Library: ["Mountain"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Path to Exile"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Exile, "Goblin Guide"));
        var land = t.Bob.Cards(ZoneType.Battlefield).Single();
        Assert.Contains(Majik.Core.Cards.Types.CardSupertype.Basic, land.Supertypes);
        Assert.True(Tapped(land));
    }

    // Sacred Foundry, fetched by Windswept Heath (Mountain Plains): pay 2 and it
    // enters untapped (CR 614.1c).
    [Fact]
    public async Task SacredFoundry_FetchedByHeath_PaidTwoEntersUntapped()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Windswept Heath"], Library: ["Sacred Foundry"]), new Seat());
        await t.RunAsync(t.InMain(() => Act(t.Bf(t.Alice, "Windswept Heath"))));
        NoProblems(t);
        Assert.Equal(17, t.Alice.LifeTotal);
        Assert.False(Tapped(t.Bf(t.Alice, "Sacred Foundry")));
    }

    // Searing Blaze: 1 to target player and 1 to target creature that player
    // controls; landfall: 3 and 3. The creature must be controlled by the targeted
    // player, so Alice's own creature is never offered.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearingBlaze_Landfall_RaisesBothToThree(bool landfall)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Searing Blaze", "Mountain"], Battlefield: ["Mountain", "Mountain", "Monastery Swiftspear"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var steps = new List<Func<GameCommand?>>();
        if (landfall) steps.Add(() => new PlayLandCommand(t.Hand(t.Alice, "Mountain").InstanceId));
        steps.Add(() => Cast(t.Hand(t.Alice, "Searing Blaze")));
        int guideDamage = -1, spearDamage = -1;
        steps.Add(() =>
        {
            guideDamage = t.Bob.Has(ZoneType.Battlefield, "Goblin Guide") ? Cr(t.Bf(t.Bob, "Goblin Guide")).Damage : -1;
            spearDamage = Cr(t.Bf(t.Alice, "Monastery Swiftspear")).Damage;
            return null;
        });
        await t.RunAsync(t.InMain(steps.ToArray()));
        NoProblems(t);
        Assert.Equal(landfall ? 17 : 19, t.Bob.LifeTotal);
        Assert.Equal(landfall, t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
        if (!landfall) Assert.Equal(1, guideDamage);
        Assert.Equal(0, spearDamage);
        Assert.DoesNotContain(t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))).SelectMany(p => p.Candidates ?? []),
            c => c.Name == "Monastery Swiftspear");
    }

    // Skewer the Critics: "Spectacle {R}" (CR 702.137a: may be cast for its spectacle
    // cost if an opponent lost life this turn).
    [Fact]
    public async Task SkewerTheCritics_SpectacleOnlyAfterTheOpponentLostLife()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: ["Mountain", "Mountain"]), new Seat());
        string? before = "unset", after = null;
        await t.RunAsync(t.InMain(
            () => { before = Option(t.Prompts.Last(), t.Hand(t.Alice, "Skewer the Critics"), "Spectacle")?.Id; return Cast(t.Hand(t.Alice, "Lightning Bolt")); },
            () =>
            {
                var skewer = t.Hand(t.Alice, "Skewer the Critics");
                after = Option(t.Prompts.Last(), skewer, "Spectacle")?.Id;
                return after is null ? null : Cast(skewer, option: after);
            }));
        NoProblems(t);
        Assert.Null(before);
        Assert.NotNull(after);
        Assert.Equal(14, t.Bob.LifeTotal);
    }

    // Skullcrack: "Players can't gain life this turn. ... deals 3 damage to target
    // player or planeswalker." Nature's Claim's life gain afterwards does nothing (CR 119.7).
    [Fact]
    public async Task Skullcrack_StopsLaterLifeGainThisTurn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Skullcrack", "Nature's Claim"], Battlefield: ["Mountain", "Mountain", "Forest"]),
            new Seat(Battlefield: ["Dredger's Insight"]));
        await t.RunAsync(t.InMain(
            () => Cast(t.Hand(t.Alice, "Skullcrack")),
            () => Cast(t.Hand(t.Alice, "Nature's Claim"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Dredger's Insight"));
        Assert.Equal(17, t.Bob.LifeTotal);
    }

    // Skullcrack: "Damage can't be prevented this turn." Deflecting Palm cast after it
    // prevents nothing (CR 615.12).
    [Fact]
    public async Task Skullcrack_MakesDeflectingPalmPreventNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Skullcrack", "Deflecting Palm"], Battlefield: ["Mountain", "Mountain", "Sacred Foundry", "Mountain"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var bolt = t.Hand(t.Bob, "Lightning Bolt");
        t.PreferTargets.Add(bolt.InstanceId);
        var bobCast = false; var palmCast = false;
        await t.RunAsync(
            p =>
            {
                if (t.AliceTurn && t.IsMain && t.StackCount == 0 && t.Alice.Has(ZoneType.Hand, "Skullcrack")) return Cast(t.Hand(t.Alice, "Skullcrack"));
                if (bobCast && !palmCast && t.StackCount == 1) { palmCast = true; return Cast(t.Hand(t.Alice, "Deflecting Palm")); }
                return null;
            },
            bob: p =>
            {
                if (bobCast || !t.AliceTurn || !t.IsMain || t.StackCount != 0 || t.Alice.Has(ZoneType.Hand, "Skullcrack")) return null;
                bobCast = true;
                return Cast(bolt);
            });
        NoProblems(t);
        Assert.True(palmCast);
        Assert.Equal(17, t.Alice.LifeTotal);
        Assert.Equal(17, t.Bob.LifeTotal); // Skullcrack's 3 only: nothing was prevented, so nothing reflected
    }

    // Sunbaked Canyon: "{T}, Pay 1 life: Add {R} or {W}." / "{1}, {T}, Sacrifice
    // this land: Draw a card."
    [Fact]
    public async Task SunbakedCanyon_PainMana_AndCycleForACard()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Sunbaked Canyon", "Sunbaked Canyon"]), new Seat());
        var canyons = t.Alice.Cards(ZoneType.Battlefield).ToList();
        int hand = -1, white = -1;
        await t.RunAsync(t.InMain(
            () => new ActivateManaAbilityCommand(canyons[0].InstanceId, "W"),
            () => { white = t.Alice.ManaPool.White; hand = t.Alice.Count(ZoneType.Hand); return Act(canyons[1]); }));
        NoProblems(t);
        Assert.Equal(1, white);
        Assert.Equal(19, t.Alice.LifeTotal);
        Assert.Equal(hand + 1, t.Alice.Count(ZoneType.Hand));
        Assert.Equal(1, t.Alice.Count(ZoneType.Graveyard));
    }

    // Brotherhood's End: "• Brotherhood's End deals 3 damage to each creature and
    // each planeswalker."
    [Fact]
    public async Task BrotherhoodsEnd_ThreeToEachCreatureAndPlaneswalker()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brotherhood's End"], Battlefield: ["Mountain", "Mountain", "Mountain", "Young Wolf"]),
            new Seat(Battlefield: ["Grist, the Hunger Tide", "Goblin Guide"]));
        t.ModeAnswer = 0;
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Brotherhood's End"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Grist, the Hunger Tide"));
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Goblin Guide"));
        Assert.Equal(1, Plus(t.Bf(t.Alice, "Young Wolf")));
        Assert.Equal(20, t.Bob.LifeTotal);
    }

    // Brotherhood's End: "• Destroy all artifacts with mana value 3 or less."
    [Fact]
    public async Task BrotherhoodsEnd_DestroysOnlyArtifactsOfMV3OrLess()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brotherhood's End"], Battlefield: ["Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Wurmcoil Engine"]));
        t.ModeAnswer = 1;
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Brotherhood's End"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Agatha's Soul Cauldron"));
        Assert.True(t.Bob.Has(ZoneType.Battlefield, "Wurmcoil Engine"));
    }

    // Deflecting Palm: "The next time a source of your choice would deal damage to
    // you this turn, prevent that damage. If damage is prevented this way,
    // Deflecting Palm deals that much damage to that source's controller."
    [Fact]
    public async Task DeflectingPalm_PreventsABolt_AndReflectsIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Deflecting Palm"], Battlefield: ["Sacred Foundry", "Mountain"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var bolt = t.Hand(t.Bob, "Lightning Bolt");
        t.PreferTargets.Add(bolt.InstanceId);
        var bobCast = false; var palmCast = false;
        await t.RunAsync(
            p =>
            {
                if (bobCast && !palmCast && t.StackCount == 1) { palmCast = true; return Cast(t.Hand(t.Alice, "Deflecting Palm")); }
                return null;
            },
            bob: p =>
            {
                if (bobCast || !t.AliceTurn || !t.IsMain || t.StackCount != 0) return null;
                bobCast = true;
                return Cast(bolt);
            });
        NoProblems(t);
        Assert.True(palmCast);
        Assert.Equal(20, t.Alice.LifeTotal);
        Assert.Equal(17, t.Bob.LifeTotal);
    }

    // Kor Firewalker: protection from red (CR 702.16b: can't be targeted by red
    // sources) / "Whenever a player casts a red spell, you may gain 1 life."
    [Fact]
    public async Task KorFirewalker_UntargetableByBolt_AndGainsOnARedSpell()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Kor Firewalker"]), new Seat());
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Lightning Bolt"))));
        NoProblems(t);
        var prompt = t.Prompts.First(p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)));
        Assert.DoesNotContain(prompt.Candidates ?? [], c => c.Name == "Kor Firewalker");
        Assert.Equal(21, t.Alice.LifeTotal);
        Assert.Equal(17, t.Bob.LifeTotal);
    }

    // Rest in Peace: "If a card or token would be put into a graveyard from
    // anywhere, exile it instead." A creature exiled instead never dies, so undying
    // does not return it (CR 700.4, 702.93a); the resolved Bolt is exiled too.
    [Fact]
    public async Task RestInPeace_UndyingWolfIsExiled_NotReturned_SpellsExiledToo()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Rest in Peace", "Young Wolf"]),
            new Seat());
        t.PreferTargets.Add(t.Bf(t.Alice, "Young Wolf").InstanceId);
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Lightning Bolt"))));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Exile, "Young Wolf"));
        Assert.False(t.Alice.Has(ZoneType.Battlefield, "Young Wolf"));
        Assert.True(t.Alice.Has(ZoneType.Exile, "Lightning Bolt"));
        Assert.Equal(0, t.Alice.Count(ZoneType.Graveyard));
    }

    // Rest in Peace: "When this enchantment enters, exile all graveyards."
    [Fact]
    public async Task RestInPeace_Enters_ExilesAllGraveyards()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Rest in Peace"], Battlefield: ["Sacred Foundry", "Mountain"], Graveyard: ["Lightning Bolt"]),
            new Seat(Graveyard: ["Young Wolf", "Fatal Push"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Rest in Peace"))));
        NoProblems(t);
        Assert.Equal(0, t.Alice.Count(ZoneType.Graveyard));
        Assert.Equal(0, t.Bob.Count(ZoneType.Graveyard));
        Assert.Equal(3, t.Alice.Count(ZoneType.Exile) + t.Bob.Count(ZoneType.Exile));
    }

    // Roiling Vortex: "At the beginning of each player's upkeep, this enchantment
    // deals 1 damage to them."
    [Fact]
    public async Task RoilingVortex_UpkeepDamage_ToEachPlayer()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Roiling Vortex"]), new Seat());
        await t.RunAsync(_ => null, maxTurns: 2);
        NoProblems(t);
        Assert.True(t.BobHadATurn);
        Assert.Equal(19, t.Alice.LifeTotal);
        Assert.Equal(19, t.Bob.LifeTotal);
    }

    // Roiling Vortex: "Whenever a player casts a spell, if no mana was spent to cast
    // that spell, this enchantment deals 5 damage to that player." An evoked
    // Endurance (exile a green card) spends no mana. Placed after the upkeep: the
    // Vortex is in play from the start, so Alice also takes 1 in her upkeep.
    [Fact]
    public async Task RoilingVortex_FreeSpell_DealsFiveToItsCaster()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Endurance", "Young Wolf"], Battlefield: ["Roiling Vortex"]), new Seat());
        var endurance = t.Hand(t.Alice, "Endurance");
        await t.RunAsync(t.InMain(() => Option(t.Prompts.Last(), endurance, "Evoke") is { } o ? Cast(endurance, option: o.Id) : null));
        NoProblems(t);
        Assert.True(t.Alice.Has(ZoneType.Exile, "Young Wolf"));
        Assert.Equal(20 - 1 - 5, t.Alice.LifeTotal);
    }

    // Roiling Vortex: "{R}: Your opponents can't gain life this turn."
    [Fact]
    public async Task RoilingVortex_Activated_OpponentCannotGainLife()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Nature's Claim"], Battlefield: ["Roiling Vortex", "Mountain", "Forest"]),
            new Seat(Battlefield: ["Dredger's Insight"]));
        t.PreferTargets.Add(t.Bf(t.Bob, "Dredger's Insight").InstanceId);
        await t.RunAsync(t.InMain(
            () => Act(t.Bf(t.Alice, "Roiling Vortex")),
            () => Cast(t.Hand(t.Alice, "Nature's Claim"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Dredger's Insight"));
        Assert.Equal(20, t.Bob.LifeTotal);
    }

    // Smash to Smithereens: "Destroy target artifact. Smash to Smithereens deals 3
    // damage to that artifact's controller."
    [Fact]
    public async Task SmashToSmithereens_DestroysArtifact_HitsItsController()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Smash to Smithereens"], Battlefield: ["Mountain", "Mountain"]), new Seat(Battlefield: ["Agatha's Soul Cauldron"]));
        await t.RunAsync(t.InMain(() => Cast(t.Hand(t.Alice, "Smash to Smithereens"))));
        NoProblems(t);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Agatha's Soul Cauldron"));
        Assert.Equal(17, t.Bob.LifeTotal);
    }

    // Wear // Tear: "Wear: Destroy target artifact." / "Tear: Destroy target
    // enchantment." / Fuse (CR 702.102: cast both halves from hand, paying both costs).
    [Fact]
    public async Task WearTear_Fused_DestroysArtifactAndEnchantment()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Wear // Tear"], Battlefield: ["Mountain", "Mountain", "Sacred Foundry"]),
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Dredger's Insight"]));
        var card = t.Hand(t.Alice, "Wear // Tear");
        string? fuse = null;
        await t.RunAsync(t.InMain(() => { fuse = Option(t.Prompts.Last(), card, "Fuse")?.Id; return fuse is null ? null : Cast(card, option: fuse); }));
        NoProblems(t);
        Assert.NotNull(fuse);
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Agatha's Soul Cauldron"));
        Assert.True(t.Bob.Has(ZoneType.Graveyard, "Dredger's Insight"));
    }
}
