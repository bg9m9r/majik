using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3929 — a card a keyword, a binder or a card definition puts into exile or
/// onto the battlefield by adding it directly is moved by the zone service:
/// replacements consulted (CR 614), one zone change, announced once with its
/// last-known controller (CR 603.6a, 603.10a). Real games, deck-built cards,
/// spells cast and abilities activated, not placed.
/// <list type="bullet">
///   <item>Undying and persist returns are announced Graveyard to
///   Battlefield once and trigger enters abilities: Soul Warden, Kitchen
///   Finks's own, Prized Amalgam's "entered from your graveyard".</item>
///   <item>Enters-with-counters apply once (Arcbound Worker returned by Unearth;
///   Hardened Scales on an undying return).</item>
///   <item>A permanent a card definition exiles directly fires its leaves
///   trigger (Path to Exile on Thragtusk).</item>
///   <item>A land a spell puts onto the battlefield is seen by landfall.</item>
///   <item>A shock land fetched by a fetch land still asks (Burn's lands).</item>
/// </list>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ZoneFunnelInAGameTests
{
    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static Func<GameCommand?> Sacrifice(LiveTable t, ICard outlet, Func<ICard> victim) => () =>
    {
        t.PreferTargets.Insert(0, victim().InstanceId);
        return Activate(outlet);
    };

    private static List<CardMovedEvent> Moves(LiveTable t)
    {
        var moves = new List<CardMovedEvent>();
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => { lock (moves) moves.Add(e); });
        return moves;
    }

    private static int Returns(List<CardMovedEvent> moves, ICard card) =>
        moves.Count(m => ReferenceEquals(m.Card, card) && m.FromZone == ZoneType.Graveyard && m.ToZone == ZoneType.Battlefield);

    // =====================================================================
    // undying and persist: the return is a move the game sees
    // =====================================================================

    [Fact]
    public async Task Undying_YoungWolfsReturn_IsAnnouncedOnce_AndSoulWardenSeesItEnter()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Young Wolf", "Soul Warden"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var moves = Moves(t);

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => wolf)));

        t.Problems.Should().BeEmpty();
        wolf.Zone.Should().Be(ZoneType.Battlefield, "undying returns it (CR 702.93a)");
        ((Permanent)wolf).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        Returns(moves, wolf).Should().Be(1, "the return is announced exactly once");
        t.Alice.LifeTotal.Should().Be(21, "Soul Warden: another creature entered (CR 603.6a)");
    }

    [Fact]
    public async Task Persist_KitchenFinksReturns_WithAMinusOneCounter_AndItsOwnEntersTriggerGainsTwo()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Kitchen Finks"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var finks = t.In(t.Alice, ZoneType.Battlefield, "Kitchen Finks");
        var moves = Moves(t);

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => finks)));

        t.Problems.Should().BeEmpty();
        finks.Zone.Should().Be(ZoneType.Battlefield, "persist returns it (CR 702.79a)");
        ((Permanent)finks).Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1);
        Returns(moves, finks).Should().Be(1);
        t.Alice.LifeTotal.Should().Be(22, "placed, it never entered; returned by persist, it entered: gain 2 once");
    }

    [Fact]
    public async Task Undying_WithHardenedScales_TheReturnGetsTwoCounters()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Young Wolf", "Hardened Scales"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var moves = Moves(t);

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => wolf)));

        t.Problems.Should().BeEmpty();
        wolf.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)wolf).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2,
            "one +1/+1 counter from undying, one more from Hardened Scales (CR 614.1), applied once");
        Returns(moves, wolf).Should().Be(1);
    }

    [Fact]
    public async Task PrizedAmalgam_ACreatureReturnedFromYourGraveyard_ReturnsItAtTheEndStep()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Young Wolf"], Graveyard: ["Prized Amalgam"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var amalgam = t.In(t.Alice, ZoneType.Graveyard, "Prized Amalgam");

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => wolf)));

        t.Problems.Should().BeEmpty();
        wolf.Zone.Should().Be(ZoneType.Battlefield);
        amalgam.Zone.Should().Be(ZoneType.Battlefield,
            "Young Wolf entered from Alice's graveyard: Amalgam returns at the beginning of the next end step");
        ((Permanent)amalgam).IsTapped.Should().BeTrue("returned tapped");
    }

    [Fact]
    public async Task PrizedAmalgam_ACreatureCastFromYourHand_DoesNotReturnIt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Forest", "Forest"], Graveyard: ["Prized Amalgam"]), new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var amalgam = t.In(t.Alice, ZoneType.Graveyard, "Prized Amalgam");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bears)));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Battlefield);
        amalgam.Zone.Should().Be(ZoneType.Graveyard, "Grizzly Bears was cast from a hand, not a graveyard");
    }

    // =====================================================================
    // enters-with-counters, once
    // =====================================================================

    [Fact]
    public async Task Unearth_ArcboundWorker_EntersWithItsOneCounter_Once()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Unearth"], Battlefield: ["Swamp"], Graveyard: ["Arcbound Worker"]), new Seat());
        var unearth = t.In(t.Alice, ZoneType.Hand, "Unearth");
        var worker = t.In(t.Alice, ZoneType.Graveyard, "Arcbound Worker");
        t.PreferTargets.Add(worker.InstanceId);
        var moves = Moves(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(unearth)));

        t.Problems.Should().BeEmpty();
        worker.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)worker).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1,
            "modular 1: it enters with one +1/+1 counter (CR 702.43a, 614.1c), applied once");
        Returns(moves, worker).Should().Be(1);
    }

    // =====================================================================
    // a direct exile is a leave the game sees
    // =====================================================================

    [Fact]
    public async Task PathToExile_OnThragtusk_ItsLeavesTriggerMakesABeast()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Path to Exile"], Battlefield: ["Plains"]), new Seat(Battlefield: ["Thragtusk"]));
        var path = t.In(t.Alice, ZoneType.Hand, "Path to Exile");
        var thragtusk = t.In(t.Bob, ZoneType.Battlefield, "Thragtusk");
        t.PreferTargets.Add(thragtusk.InstanceId);
        var moves = Moves(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(path)));

        t.Problems.Should().BeEmpty();
        thragtusk.Zone.Should().Be(ZoneType.Exile);
        moves.Count(m => ReferenceEquals(m.Card, thragtusk) && m.FromZone == ZoneType.Battlefield && m.ToZone == ZoneType.Exile)
            .Should().Be(1, "the exile is announced once");
        t.Bob.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsToken: true } && c.Name.Contains("Beast"))
            .Should().Be(1, "When Thragtusk leaves the battlefield, create a 3/3 Beast (CR 603.6c)");
    }

    // =====================================================================
    // a land a spell puts onto the battlefield enters
    // =====================================================================

    [Fact]
    public async Task RampantGrowth_TheLandItPutsOntoTheBattlefield_TriggersLandfall()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Rampant Growth"], Battlefield: ["Forest", "Forest", "Steppe Lynx"], Library: ["Forest"]), new Seat());
        var growth = t.In(t.Alice, ZoneType.Hand, "Rampant Growth");
        var lynx = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Steppe Lynx");
        int? power = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(growth),
            () => { power = lynx.Power; return null; }));

        t.Problems.Should().BeEmpty();
        growth.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Battlefield.GetCards().Count(c => c is Land).Should().Be(3, "Rampant Growth put a land onto the battlefield");
        power.Should().Be(2, "landfall: Steppe Lynx gets +2/+2 when a land enters under your control (CR 603.6a)");
    }

    // =====================================================================
    // a shock land fetched by a fetch land still asks (Burn's mana base)
    // =====================================================================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BloodstainedMire_FetchingSacredFoundry_AsksToPayTwoLife_AndHonoursTheAnswer(bool pay)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Bloodstained Mire"], Library: ["Sacred Foundry"]), new Seat());
        var mire = t.In(t.Alice, ZoneType.Battlefield, "Bloodstained Mire");
        var foundry = t.In(t.Alice, ZoneType.Library, "Sacred Foundry");
        t.YesNoAnswer = pay;

        await t.RunAsync(t.InMain(() => Activate(mire)));

        t.Problems.Should().BeEmpty();
        t.ChoiceSkips.Should().BeEmpty("the fetch moves the land through the asking path");
        foundry.Zone.Should().Be(ZoneType.Battlefield);
        ((Permanent)foundry).IsTapped.Should().Be(!pay, "As this land enters, you may pay 2 life. If you don't, it enters tapped.");
        t.Alice.LifeTotal.Should().Be(pay ? 17 : 19, "1 for the fetch, 2 more if paid");
    }
}
