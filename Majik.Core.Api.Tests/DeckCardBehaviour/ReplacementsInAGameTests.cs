using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4006 / #3979 — a card's replacement effects work in a real game: cards
/// built by the deck path, both seats answered as a client answers. Before
/// this, the factories registered them only when a test handed them a bus;
/// the deck build never did. One proof per kind of replacement: counters
/// (doubling, plus one, minus one), "exile instead", enters tapped, damage
/// doubled, prevented and floored, a draw replaced, life gain stopped, tokens
/// doubled. A permanent's static replacement does nothing from the library or
/// the graveyard (CR 611.3a). Also the replacement lines of the Burn and
/// Yawgmoth lists' lands.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ReplacementsInAGameTests
{
    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    /// <summary>Alice sacrifices Young Wolf to Viscera Seer; undying returns it
    /// with a +1/+1 counter (CR 702.93a) through the game's replacements.</summary>
    private static async Task<(LiveTable T, ICard Wolf)> SacrificeYoungWolf(Seat alice)
    {
        var t = LiveTable.Create(alice, new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        await t.RunAsync(t.InMain(() =>
        {
            t.PreferTargets.Insert(0, wolf.InstanceId);
            return Activate(seer);
        }));
        t.Problems.Should().BeEmpty();
        return (t, wolf);
    }

    private static int PlusOnes(ICard card) => ((Permanent)card).Counters.Count(CounterType.PlusOnePlusOne);

    // =====================================================================
    // counters
    // =====================================================================

    [Fact]
    public async Task DoublingSeason_TheUndyingCounter_IsDoubled()
    {
        var (_, wolf) = await SacrificeYoungWolf(new Seat(Battlefield: ["Viscera Seer", "Young Wolf", "Doubling Season"]));
        wolf.Zone.Should().Be(ZoneType.Battlefield);
        PlusOnes(wolf).Should().Be(2, "Doubling Season puts twice that many counters on a permanent Alice controls (CR 614.1a)");
    }

    [Fact]
    public async Task DoublingSeason_InTheLibrary_DoesNothing()
    {
        var (_, wolf) = await SacrificeYoungWolf(new Seat(Battlefield: ["Viscera Seer", "Young Wolf"], Library: ["Doubling Season"]));
        PlusOnes(wolf).Should().Be(1, "a static ability works only on the battlefield (CR 611.3a)");
    }

    [Fact]
    public async Task WindingConstrictor_TheUndyingCounter_GetsOneMore()
    {
        var (_, wolf) = await SacrificeYoungWolf(new Seat(Battlefield: ["Viscera Seer", "Young Wolf", "Winding Constrictor"]));
        PlusOnes(wolf).Should().Be(2, "Winding Constrictor: that many plus one");
    }

    [Fact]
    public async Task VizierOfRemedies_PersistReturnsKitchenFinks_WithNoMinusOneCounter()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Kitchen Finks", "Vizier of Remedies"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var finks = t.In(t.Alice, ZoneType.Battlefield, "Kitchen Finks");
        await t.RunAsync(t.InMain(() =>
        {
            t.PreferTargets.Insert(0, finks.InstanceId);
            return Activate(seer);
        }));

        t.Problems.Should().BeEmpty();
        finks.Zone.Should().Be(ZoneType.Battlefield, "persist returned it (CR 702.79a)");
        ((Permanent)finks).Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0,
            "Vizier of Remedies: that many minus one -1/-1 counters are put on it instead");
    }

    // =====================================================================
    // exile instead
    // =====================================================================

    [Fact]
    public async Task ContainmentPriest_TheUndyingReturn_IsExiledInstead()
    {
        var (_, wolf) = await SacrificeYoungWolf(new Seat(Battlefield: ["Viscera Seer", "Young Wolf", "Containment Priest"]));
        wolf.Zone.Should().Be(ZoneType.Exile,
            "a nontoken creature entering without being cast is exiled instead (Containment Priest)");
    }

    [Fact]
    public async Task ContainmentPriest_InTheGraveyard_DoesNothing()
    {
        var (_, wolf) = await SacrificeYoungWolf(new Seat(Battlefield: ["Viscera Seer", "Young Wolf"], Graveyard: ["Containment Priest"]));
        wolf.Zone.Should().Be(ZoneType.Battlefield);
        PlusOnes(wolf).Should().Be(1);
    }

    [Fact]
    public async Task MagmaSpray_ThenLightningBolt_TheHillGiantIsExiled_NotPutIntoTheGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Magma Spray", "Lightning Bolt"], Battlefield: ["Mountain", "Mountain"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var spray = t.In(t.Alice, ZoneType.Hand, "Magma Spray");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spray), () => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        spray.Zone.Should().Be(ZoneType.Graveyard);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        giant.Zone.Should().Be(ZoneType.Exile,
            "Magma Spray: if that creature would die this turn, exile it instead (5 damage on a 3/3)");
        t.Bob.Zones.Graveyard.GetCards().Should().NotContain(c => c.Name == "Hill Giant");
    }

    [Fact]
    public async Task RestInPeace_DredgersInsight_TheMilledCardsAreExiled_AndNoneCanBePicked()
    {
        // Mill 4 into an exiling graveyard: the cards were not milled
        // (CR 701.13a, 614.6), so none of them can be put into the hand
        // "from among the milled cards", and none is in two zones.
        var t = LiveTable.Create(
            new Seat(Hand: ["Dredger's Insight"], Battlefield: ["Forest", "Forest", "Rest in Peace"]),
            new Seat());
        var insight = t.In(t.Alice, ZoneType.Hand, "Dredger's Insight");
        var hand = t.Alice.Zones.Hand.Count;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(insight)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        insight.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Exile.Count.Should().Be(4, "Rest in Peace exiled the four cards instead");
        t.Alice.Zones.Hand.Count.Should().Be(hand - 1, "no milled card reached the graveyard to be picked");
        var all = new[] { ZoneType.Hand, ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield }
            .SelectMany(z => t.Alice.Zones.GetZone(z).GetCards()).ToList();
        all.Should().OnlyHaveUniqueItems("a card is in one zone (CR 400.1)");
    }

    // =====================================================================
    // enters tapped
    // =====================================================================

    private static async Task<bool> PlayedTapped(Seat alice, string land)
    {
        var t = LiveTable.Create(alice, new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, land);
        bool? tapped = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(card.InstanceId), () => { tapped = ((Permanent)card).IsTapped; return null; }));
        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Battlefield);
        tapped.Should().NotBeNull();
        return tapped!.Value;
    }

    [Fact]
    public async Task CanopyVista_WithNoBasicLands_EntersTapped()
        => (await PlayedTapped(new Seat(Hand: ["Canopy Vista"]), "Canopy Vista")).Should().BeTrue();

    [Fact]
    public async Task CanopyVista_WithTwoBasicLands_EntersUntapped()
        => (await PlayedTapped(new Seat(Hand: ["Canopy Vista"], Battlefield: ["Forest", "Plains"]), "Canopy Vista")).Should().BeFalse();

    [Fact]
    public async Task GameTrail_WithNothingToReveal_EntersTapped()
        => (await PlayedTapped(new Seat(Hand: ["Game Trail"]), "Game Trail")).Should().BeTrue();

    [Fact]
    public async Task GameTrail_RevealingAMountain_EntersUntapped()
        => (await PlayedTapped(new Seat(Hand: ["Game Trail", "Mountain"]), "Game Trail")).Should().BeFalse();

    // "As this land enters, you may reveal a ... card from your hand. If you
    // don't, it enters tapped." (CR 614.1c, 614.10): the controller is asked
    // exactly once, and both answers are honoured. The six tribal and buddy
    // lands had decided the reveal for the player (#4006 review).
    [Theory]
    [InlineData("Game Trail", "Mountain", true)]
    [InlineData("Game Trail", "Mountain", false)]
    [InlineData("Choked Estuary", "Island", true)]
    [InlineData("Choked Estuary", "Island", false)]
    [InlineData("Fortified Village", "Forest", true)]
    [InlineData("Fortified Village", "Forest", false)]
    [InlineData("Frostboil Snarl", "Island", true)]
    [InlineData("Frostboil Snarl", "Island", false)]
    [InlineData("Furycalm Snarl", "Mountain", true)]
    [InlineData("Furycalm Snarl", "Mountain", false)]
    [InlineData("Necroblossom Snarl", "Swamp", true)]
    [InlineData("Necroblossom Snarl", "Swamp", false)]
    [InlineData("Shineshadow Snarl", "Plains", true)]
    [InlineData("Shineshadow Snarl", "Plains", false)]
    [InlineData("Vineglimmer Snarl", "Forest", true)]
    [InlineData("Vineglimmer Snarl", "Forest", false)]
    [InlineData("Gilt-Leaf Palace", "Elvish Warmaster", true)]
    [InlineData("Gilt-Leaf Palace", "Elvish Warmaster", false)]
    [InlineData("Auntie's Hovel", "Goblin Guide", true)]
    [InlineData("Auntie's Hovel", "Goblin Guide", false)]
    [InlineData("Ancient Amphitheater", "Primeval Titan", true)]
    [InlineData("Ancient Amphitheater", "Primeval Titan", false)]
    [InlineData("Foreboding Ruins", "Mountain", true)]
    [InlineData("Foreboding Ruins", "Swamp", false)]
    [InlineData("Port Town", "Island", true)]
    [InlineData("Port Town", "Plains", false)]
    [InlineData("Secluded Glen", "Sprite Dragon", true)]
    [InlineData("Secluded Glen", "Sprite Dragon", false)]
    public async Task ARevealLand_AsksItsControllerOnce_AndHonoursTheAnswer(string land, string card, bool reveal)
    {
        var t = LiveTable.Create(new Seat(Hand: [land, card]), new Seat());
        t.YesNoAnswer = reveal;
        var played = t.In(t.Alice, ZoneType.Hand, land);
        bool? tapped = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(played.InstanceId), () => { tapped = ((Permanent)played).IsTapped; return null; }));
        t.Problems.Should().BeEmpty();
        played.Zone.Should().Be(ZoneType.Battlefield);
        RevealAsks(t).Should().Be(1, $"{land} asks its controller once whether to reveal");
        tapped.Should().Be(!reveal, reveal ? "she revealed a matching card" : "she declined to reveal");
    }

    [Theory]
    [InlineData("Game Trail")]
    [InlineData("Gilt-Leaf Palace")]
    [InlineData("Port Town")]
    public async Task ARevealLand_WithNothingToReveal_EntersTapped_WithoutAsking(string land)
    {
        var t = LiveTable.Create(new Seat(Hand: [land]), new Seat());
        var played = t.In(t.Alice, ZoneType.Hand, land);
        bool? tapped = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(played.InstanceId), () => { tapped = ((Permanent)played).IsTapped; return null; }));
        t.Problems.Should().BeEmpty();
        RevealAsks(t).Should().Be(0, "there is no matching card to reveal (CR 701.20a)");
        tapped.Should().BeTrue();
    }

    private static int RevealAsks(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Count(p => p.PlayerId == t.Alice.Id
                && ((p.YesNoView?.Question?.StartsWith("Reveal", StringComparison.Ordinal) ?? false)
                    || (p.ChoiceView?.Kind == "YesNo" && (p.Label?.StartsWith("Reveal", StringComparison.Ordinal) ?? false))));
    }

    [Fact]
    public async Task GatewayPlaza_EntersTapped()
    {
        // Its "enters tapped" is a replacement the deck build missed (the
        // binder read "unless you pay" in the next sentence).
        var t = LiveTable.Create(new Seat(Hand: ["Gateway Plaza"]), new Seat());
        var plaza = (Permanent)t.In(t.Alice, ZoneType.Hand, "Gateway Plaza");
        bool? tappedAsItEntered = null;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, plaza) && e.ToZone == ZoneType.Battlefield) tappedAsItEntered = plaza.IsTapped;
        });
        await t.RunAsync(t.InMain(() => new PlayLandCommand(plaza.InstanceId)), maxTurns: 1);
        tappedAsItEntered.Should().BeTrue("Gateway Plaza enters tapped (CR 614.1c)");
    }

    // =====================================================================
    // damage
    // =====================================================================

    [Fact]
    public async Task FurnaceOfRath_LightningBolt_DealsSix()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Furnace of Rath"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));
        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(14, "Furnace of Rath doubles the damage (CR 614.1a)");
    }

    // Prevention: Gisela on Bob's side prevents half (rounded up) of the
    // damage Alice's sources would deal him. (Solitary Confinement's shield
    // is registered too, but the damage that can reach its shrouded
    // controller, combat and untargeted spells, does not yet consult the
    // game's damage replacements: the damage funnel, #4049.)
    [Theory]
    [InlineData(true, 19)]
    [InlineData(false, 17)]
    public async Task Gisela_PreventsHalfOfABoltAtItsController(bool onTheBattlefield, int bobAfter)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]),
            onTheBattlefield ? new Seat(Battlefield: ["Gisela, Blade of Goldnight"]) : new Seat(Library: ["Gisela, Blade of Goldnight"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(bobAfter,
            onTheBattlefield ? "3 damage, 2 of it prevented (CR 615)" : "a static ability works only on the battlefield (CR 611.3a)");
    }

    [Fact]
    public async Task Worship_WithACreature_DamageLeavesItsControllerAtOne()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Worship", "Hill Giant"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.Alice.LoseLife(17);
        t.PreferTargets.Add(t.Alice.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));
        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(1, "damage that would reduce Alice's life below 1 reduces it to 1 instead");
        t.Alice.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task Worship_CastInTheGame_ThenBoltAtOneLife_LeavesItsControllerAtOne()
    {
        // #4217: Worship cast from hand registers its replacement on the
        // game's bus (before #4006 the game built it without one).
        var t = LiveTable.Create(new Seat(Hand: ["Worship", "Lightning Bolt"],
            Battlefield: ["Plains", "Plains", "Plains", "Plains", "Mountain", "Hill Giant"]), new Seat());
        var worship = t.In(t.Alice, ZoneType.Hand, "Worship");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.Alice.LoseLife(17);
        t.PreferTargets.Add(t.Alice.Id);
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (step == 0) { step = 1; return LiveTable.Cast(worship); }
            if (step == 1 && worship.Zone == ZoneType.Battlefield) { step = 2; return LiveTable.Cast(bolt); }
            return null;
        });
        t.Problems.Should().BeEmpty();
        worship.Zone.Should().Be(ZoneType.Battlefield);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(1, "damage that would reduce Alice's life below 1 reduces it to 1 instead");
        t.Alice.HasLost.Should().BeFalse();
    }

    // =====================================================================
    // draws, life gain, tokens
    // =====================================================================

    [Fact]
    public async Task LaboratoryManiac_DrawingFromAnEmptyLibrary_Wins()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Laboratory Maniac"], Wastes: 0), new Seat());
        await t.RunAsync(_ => null, maxTurns: 3);
        t.Bob.HasLost.Should().BeTrue("Alice drew from an empty library with Laboratory Maniac: she wins instead");
        t.Alice.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task StinkweedImp_Dredge_ReplacesTheDraw()
    {
        var t = LiveTable.Create(new Seat(Graveyard: ["Stinkweed Imp"]), new Seat());
        var imp = t.In(t.Alice, ZoneType.Graveyard, "Stinkweed Imp");
        var library = t.Alice.Zones.Library.Count;
        await t.RunAsync(_ => null, maxTurns: 3);
        t.Problems.Should().BeEmpty();
        imp.Zone.Should().Be(ZoneType.Hand, "Alice dredged 5 instead of drawing (CR 702.52a)");
        t.Alice.Zones.Library.Count.Should().Be(library - 5, "dredge milled five; no card was drawn");
    }

    [Fact]
    public async Task Skullcrack_ThenLightningHelix_TheCasterGainsNoLife()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Skullcrack", "Lightning Helix"], Battlefield: ["Mountain", "Mountain", "Mountain", "Plains"]),
            new Seat());
        var skullcrack = t.In(t.Alice, ZoneType.Hand, "Skullcrack");
        var helix = t.In(t.Alice, ZoneType.Hand, "Lightning Helix");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(skullcrack), () => LiveTable.Cast(helix)));
        t.Problems.Should().BeEmpty();
        helix.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(14);
        t.Alice.LifeTotal.Should().Be(20, "players can't gain life this turn (CR 119.7)");
    }

    [Fact]
    public async Task ParallelLives_DragonFodder_MakesFourGoblins()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Dragon Fodder"], Battlefield: ["Mountain", "Mountain", "Parallel Lives"]), new Seat());
        var fodder = t.In(t.Alice, ZoneType.Hand, "Dragon Fodder");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(fodder)));
        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name.Contains("Goblin")).Should().Be(4,
            "Parallel Lives: twice that many tokens");
    }

    // =====================================================================
    // the Burn and Yawgmoth lists' lands
    // =====================================================================

    [Fact]
    [Validates("Elegant Parlor", 1)]
    public async Task ElegantParlor_EntersTapped()
        => (await PlayedTapped(new Seat(Hand: ["Elegant Parlor"]), "Elegant Parlor")).Should().BeTrue();

    [Fact]
    [Validates("Underground Mortuary", 1)]
    public async Task UndergroundMortuary_EntersTapped()
        => (await PlayedTapped(new Seat(Hand: ["Underground Mortuary"]), "Underground Mortuary")).Should().BeTrue();

    [Fact]
    [Validates("Inspiring Vantage", 1)]
    public async Task InspiringVantage_WithTwoOtherLands_EntersUntapped()
        => (await PlayedTapped(new Seat(Hand: ["Inspiring Vantage"], Battlefield: ["Mountain", "Plains"]), "Inspiring Vantage")).Should().BeFalse();

    [Fact]
    [Validates("Inspiring Vantage", 1)]
    public async Task InspiringVantage_WithThreeOtherLands_EntersTapped()
        => (await PlayedTapped(new Seat(Hand: ["Inspiring Vantage"], Battlefield: ["Mountain", "Plains", "Mountain"]), "Inspiring Vantage")).Should().BeTrue();

    [Fact]
    [Validates("Spymaster's Vault", 1)]
    public async Task SpymastersVault_ControllingASwamp_EntersUntapped()
        => (await PlayedTapped(new Seat(Hand: ["Spymaster's Vault"], Battlefield: ["Swamp"]), "Spymaster's Vault")).Should().BeFalse();

    [Fact]
    [Validates("Spymaster's Vault", 1)]
    public async Task SpymastersVault_WithoutASwamp_EntersTapped()
        => (await PlayedTapped(new Seat(Hand: ["Spymaster's Vault"], Battlefield: ["Forest"]), "Spymaster's Vault")).Should().BeTrue();

    [Fact]
    [Validates("Sacred Foundry", 1)]
    public async Task SacredFoundry_PayingTwoLife_EntersUntapped()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Sacred Foundry"]), new Seat());
        var foundry = t.In(t.Alice, ZoneType.Hand, "Sacred Foundry");
        bool? tapped = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(foundry.InstanceId), () => { tapped = ((Permanent)foundry).IsTapped; return null; }));
        t.Problems.Should().BeEmpty();
        tapped.Should().BeFalse();
        t.Alice.LifeTotal.Should().Be(18);
    }

    [Fact]
    [Validates("Sacred Foundry", 1)]
    public async Task SacredFoundry_NotPaying_EntersTapped()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Sacred Foundry"]), new Seat());
        t.YesNoAnswer = false;
        var foundry = t.In(t.Alice, ZoneType.Hand, "Sacred Foundry");
        bool? tapped = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(foundry.InstanceId), () => { tapped = ((Permanent)foundry).IsTapped; return null; }));
        t.Problems.Should().BeEmpty();
        tapped.Should().BeTrue();
        t.Alice.LifeTotal.Should().Be(20);
    }

    // R1 (#4006 review): dredge replaces the draw step's draw on the game's
    // bus, so the person is asked every draw step; the answer is theirs
    // (CR 702.52a), not the bot heuristic's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LifeFromTheLoam_InTheGraveyard_ThePersonIsAskedToDredge(bool dredge)
    {
        var t = LiveTable.Create(new Seat(Graveyard: ["Life from the Loam"]), new Seat());
        var loam = t.In(t.Alice, ZoneType.Graveyard, "Life from the Loam");
        t.YesNoAnswer = dredge;
        var library = t.Alice.Zones.Library.Count;
        var hand = t.Alice.Zones.Hand.Count;
        await t.RunAsync(_ => null, maxTurns: 3);
        t.Problems.Should().BeEmpty();
        lock (t.Prompts)
            t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.YesNoView != null
                && p.YesNoView.SourceCardName == "Life from the Loam"
                && p.YesNoView.Question != null && p.YesNoView.Question.StartsWith("Dredge 3?"),
                "the person is offered the dredge, named after the card (#4190's ChooseOptionalAsync)");
        if (dredge)
        {
            loam.Zone.Should().Be(ZoneType.Hand, "she dredged 3 instead of drawing");
            t.Alice.Zones.Library.Count.Should().Be(library - 3);
        }
        else
        {
            loam.Zone.Should().Be(ZoneType.Graveyard, "she declined: Life from the Loam stays");
            t.Alice.Zones.Library.Count.Should().Be(library - 1, "she drew normally");
            t.Alice.Zones.Hand.Count.Should().Be(hand + 1);
        }
    }

    // F5: the CountersService fallback. Connive places its counter with no
    // bus of its own; the game's bus (its controller's) applies Hardened
    // Scales (CR 614.1a, 701.50a).
    [Fact]
    public async Task HardenedScales_MobLookoutConnives_TheCounterIsOneMore()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Mob Lookout"], Battlefield: ["Island", "Swamp", "Hardened Scales"], Library: ["Lightning Bolt", "Lightning Bolt", "Lightning Bolt"]),
            new Seat());
        var lookout = t.In(t.Alice, ZoneType.Hand, "Mob Lookout");
        t.PreferNames.Add("Lightning Bolt");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(lookout)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        lookout.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Lightning Bolt", "she discarded the drawn Bolt, a nonland card");
        PlusOnes(lookout).Should().Be(2, "one counter for the nonland discard, plus one from Hardened Scales");
    }

    // F5: TokenFactory's counted overload, called with no bus (Mirrex's
    // Mite, bound by the land binder): the game's bus applies Parallel Lives
    // (CR 614.1a, 111.1).
    [Fact]
    public async Task ParallelLives_MirrexMakesAMite_MakesTwo()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Mirrex", "Wastes", "Wastes", "Wastes", "Parallel Lives"]),
            new Seat());
        var mirrex = t.In(t.Alice, ZoneType.Battlefield, "Mirrex");
        var ability = ((Permanent)mirrex).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        await t.RunAsync(t.InMain(() => new ActivateAbilityCommand(mirrex.InstanceId, ability.Id)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Phyrexian Mite")
            .Should().Be(2, "Parallel Lives doubles the one Mite");
    }

    // Damage doubling and redirection to counters, on Alice's side.
    [Fact]
    public async Task AngrathsMarauders_LightningBolt_DealsSix()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Angrath's Marauders"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(14, "Angrath's Marauders doubles the damage (CR 614.1a)");
    }

    [Fact]
    public async Task Gisela_OnTheCastersSide_DoublesABoltAtAnOpponent()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain", "Gisela, Blade of Goldnight"]), new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(14, "Gisela doubles damage her controller's sources deal an opponent (CR 614.1a)");
    }

    [Fact]
    public async Task SoulScarMage_ShockAtACreature_PutsCountersInstead()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock"], Battlefield: ["Mountain", "Soul-Scar Mage"]),
            new Seat(Battlefield: ["Kalonian Tusker"]));
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var tusker = t.In(t.Bob, ZoneType.Battlefield, "Kalonian Tusker");
        t.PreferTargets.Add(tusker.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(shock)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        tusker.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)tusker).Counters.Count(CounterType.MinusOneMinusOne).Should().Be(2, "Soul-Scar Mage turns the 2 damage into -1/-1 counters");
        ((Creature)tusker).Damage.Should().Be(0, "no damage is dealt");
    }
}
