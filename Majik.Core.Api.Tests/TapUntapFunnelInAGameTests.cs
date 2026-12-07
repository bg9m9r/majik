using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4616: tapping and untapping go through one funnel (Fx.Tap / Fx.Untap), and
/// "put onto the battlefield tapped" is the status a permanent enters with, not
/// a tap. Each test is a behaviour the raw mutators got wrong, or one the change
/// must keep, in a real game through the facade.
/// </summary>
public sealed class TapUntapFunnelInAGameTests
{
    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static ICard Prefer(LiveTable t, ZoneType zone, string name)
    {
        var card = t.In(t.Alice, zone, name);
        t.PreferTargets.Add(card.InstanceId);
        return card;
    }

    /// <summary>CR 110.5b, 603.6a: a land fetched "tapped" enters tapped, so
    /// Amulet of Vigor sees it and untaps it. It was tapped after it had
    /// entered, and Amulet saw an untapped land.</summary>
    [Fact]
    public async Task ALandPutOntoTheBattlefieldTapped_EntersTapped_SoAmuletOfVigorUntapsIt()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Amulet of Vigor", "Evolving Wilds"], Library: ["Forest"]),
            new Seat());
        var wilds = t.In(t.Alice, ZoneType.Battlefield, "Evolving Wilds");
        var forest = (Permanent)Prefer(t, ZoneType.Library, "Forest");

        await t.RunAsync(t.InMain(() => Activate(wilds)));

        t.Problems.Should().BeEmpty();
        forest.Zone.Should().Be(ZoneType.Battlefield);
        forest.IsTapped.Should().BeFalse("Amulet of Vigor untaps a permanent that entered tapped");
    }

    /// <summary>CR 603.2e: City of Brass put onto the battlefield tapped did
    /// not become tapped, so it deals no damage.</summary>
    [Fact]
    public async Task ALandPutOntoTheBattlefieldTapped_DidNotBecomeTapped()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Elvish Reclaimer", "Wastes", "Wastes", "Forest"], Library: ["City of Brass"]),
            new Seat());
        var reclaimer = t.In(t.Alice, ZoneType.Battlefield, "Elvish Reclaimer");
        var city = (Permanent)Prefer(t, ZoneType.Library, "City of Brass");
        Prefer(t, ZoneType.Battlefield, "Forest");
        var taps = new List<ICard>();
        t.Facade.EventBus.Subscribe<PermanentTappedEvent>(e => taps.Add(e.Permanent));

        await t.RunAsync(t.InMain(() => Activate(reclaimer)));

        t.Problems.Should().BeEmpty();
        city.Zone.Should().Be(ZoneType.Battlefield);
        city.IsTapped.Should().BeTrue();
        taps.Should().NotContain(city);
        t.Alice.LifeTotal.Should().Be(20, "\"whenever this land becomes tapped\" has not happened");
    }

    /// <summary>CR 614.1c: paying 2 life avoids a shock land's own "enters
    /// tapped", not the effect that puts it onto the battlefield tapped.</summary>
    [Fact]
    public async Task AShockLandPutOntoTheBattlefieldTapped_StaysTapped_EvenIfLifeIsPaid()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Elvish Reclaimer", "Wastes", "Wastes", "Forest"], Library: ["Breeding Pool"]),
            new Seat());
        var reclaimer = t.In(t.Alice, ZoneType.Battlefield, "Elvish Reclaimer");
        var pool = (Permanent)Prefer(t, ZoneType.Library, "Breeding Pool");
        Prefer(t, ZoneType.Battlefield, "Forest");
        t.YesNoAnswer = true;

        await t.RunAsync(t.InMain(() => Activate(reclaimer)));

        t.Problems.Should().BeEmpty();
        pool.Zone.Should().Be(ZoneType.Battlefield);
        pool.IsTapped.Should().BeTrue();
    }

    /// <summary>CR 614.1d, 616.1: "Lands you control enter untapped" applies to
    /// a land an effect puts onto the battlefield tapped. The tap after the
    /// move ignored it.</summary>
    [Fact]
    public async Task Spelunking_AppliesToALandPutOntoTheBattlefieldTapped()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Spelunking", "Evolving Wilds"], Library: ["Forest"]),
            new Seat());
        var wilds = t.In(t.Alice, ZoneType.Battlefield, "Evolving Wilds");
        var forest = (Permanent)Prefer(t, ZoneType.Library, "Forest");

        await t.RunAsync(t.InMain(() => Activate(wilds)));

        t.Problems.Should().BeEmpty();
        forest.Zone.Should().Be(ZoneType.Battlefield);
        forest.IsTapped.Should().BeFalse();
    }

    /// <summary>CR 110.5b: Lumra returns a land that already enters tapped by
    /// its own text. The second "tap" threw "already tapped".</summary>
    [Fact]
    public async Task Lumra_ReturnsALandThatEntersTappedByItself()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Lumra, Bellow of the Woods"],
                Battlefield: ["Forest", "Forest", "Forest", "Forest", "Forest", "Forest"],
                Graveyard: ["Bloodfell Caves"]),
            new Seat());
        var lumra = t.In(t.Alice, ZoneType.Hand, "Lumra, Bellow of the Woods");
        var caves = (Permanent)t.In(t.Alice, ZoneType.Graveyard, "Bloodfell Caves");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(lumra)));

        t.Problems.Should().BeEmpty();
        caves.Zone.Should().Be(ZoneType.Battlefield);
        caves.IsTapped.Should().BeTrue();
    }

    /// <summary>CR 122.1d: a stun counter replaces any untap, not only the
    /// untap step's. Arbor Elf's untap removes a counter and the Forest stays
    /// tapped.</summary>
    [Fact]
    public async Task AStunCounter_ReplacesAnEffectsUntap()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Arbor Elf", "Forest"]),
            new Seat());
        var elf = t.In(t.Alice, ZoneType.Battlefield, "Arbor Elf");
        var forest = (Permanent)Prefer(t, ZoneType.Battlefield, "Forest");
        forest.Tap();
        // One for the untap step of turn 1, one for the Elf.
        forest.Counters.Add(CounterType.Stun, 2);
        var untaps = new List<ICard>();
        t.Facade.EventBus.Subscribe<PermanentUntappedEvent>(e => untaps.Add(e.Permanent));
        var stunAtActivation = -1;

        await t.RunAsync(t.InMain(() =>
        {
            stunAtActivation = forest.Counters.Count(CounterType.Stun);
            return Activate(elf);
        }));

        t.Problems.Should().BeEmpty();
        stunAtActivation.Should().Be(1, "the untap step removed one (CR 502.3)");
        forest.Counters.Count(CounterType.Stun).Should().Be(0);
        forest.IsTapped.Should().BeTrue();
        untaps.Should().NotContain(forest, "it did not become untapped");
    }

    /// <summary>CR 603.2: "whenever you tap an untapped creature an opponent
    /// controls" sees a spell its controller taps with. The tap named no
    /// player.</summary>
    [Fact]
    public async Task ASpellThatTaps_IsItsCastersTap()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chilling Grasp"], Battlefield: ["Solitary Sanctuary", "Elvish Mystic", "Island", "Island", "Island"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var grasp = t.In(t.Alice, ZoneType.Hand, "Chilling Grasp");
        var mystic = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Elvish Mystic");
        var bears = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        t.PreferTargets.Add(mystic.InstanceId);
        // "Up to two": the Bears alone.
        t.TargetAnswer = p => p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))
            && p.Candidates?.Any(c => c.InstanceId == bears.InstanceId) == true
                ? new ChooseTargetsCommand(new[] { bears.InstanceId })
                : null;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(grasp)));

        t.Problems.Should().BeEmpty();
        bears.IsTapped.Should().BeTrue();
        mystic.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "Solitary Sanctuary saw you tap it");
    }

    /// <summary>CR 110.5b, 603.6a: Path to Exile's land enters tapped. It was
    /// added straight to the battlefield and tapped, so nothing saw it
    /// enter.</summary>
    [Fact]
    public async Task PathToExilesLand_EntersThroughTheZoneService()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Path to Exile"], Battlefield: ["Plains"]),
            new Seat(Battlefield: ["Grizzly Bears", "Amulet of Vigor"], Library: ["Forest"]));
        var path = t.In(t.Alice, ZoneType.Hand, "Path to Exile");
        var forest = (Permanent)t.In(t.Bob, ZoneType.Library, "Forest");
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        t.PreferTargets.Add(forest.InstanceId);
        var entered = 0;
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, forest) && e.ToZone == ZoneType.Battlefield) entered++;
        });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(path)));

        t.Problems.Should().BeEmpty();
        forest.Zone.Should().Be(ZoneType.Battlefield);
        entered.Should().Be(1);
        forest.IsTapped.Should().BeFalse("Amulet of Vigor saw it enter tapped");
    }

    /// <summary>CR 614.1a, 110.5b: every token a doubler adds to "create tapped
    /// tokens" enters tapped.</summary>
    [Fact]
    public async Task DoubledTappedTokens_AllEnterTapped()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["From Under the Floorboards"],
                Battlefield: ["Parallel Lives", "Swamp", "Swamp", "Swamp", "Swamp", "Swamp"]),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, "From Under the Floorboards");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));

        t.Problems.Should().BeEmpty();
        var zombies = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().ToList();
        zombies.Should().HaveCount(6);
        zombies.Should().OnlyContain(z => z.IsTapped);
    }

    /// <summary>CR 110.5d, 608.2h: "Tap it" does nothing to a Wicked Wolf that
    /// has left the battlefield; a card in a graveyard is never tapped.</summary>
    [Fact]
    public async Task WickedWolf_DeadBeforeItsAbilityResolves_IsNotTapped()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Wicked Wolf", "Gingerbrute"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var wolf = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Wicked Wolf");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(wolf.InstanceId);
        var taps = new List<ICard>();
        t.Facade.EventBus.Subscribe<PermanentTappedEvent>(e => taps.Add(e.Permanent));
        var bolted = false;

        await t.RunAsync(
            t.InMain(() => Activate(wolf)),
            _ =>
            {
                if (bolted || t.StackCount == 0) return null;
                bolted = true;
                return LiveTable.Cast(bolt);
            });

        t.Problems.Should().BeEmpty();
        wolf.Zone.Should().Be(ZoneType.Graveyard);
        wolf.IsTapped.Should().BeFalse();
        taps.Should().NotContain(wolf);
    }

    /// <summary>CR 106.12, 502.3, 701.26: a land tapped for mana becomes
    /// tapped once and, in its controller's next untap step, untapped
    /// once.</summary>
    [Fact]
    public async Task TappingForManaAndTheUntapStep_AnnounceEachOnce()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Llanowar Elves"], Battlefield: ["Forest"]),
            new Seat());
        var elves = t.In(t.Alice, ZoneType.Hand, "Llanowar Elves");
        var forest = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Forest");
        var taps = 0;
        var untaps = 0;
        t.Facade.EventBus.Subscribe<PermanentTappedEvent>(e => { if (ReferenceEquals(e.Permanent, forest)) taps++; });
        t.Facade.EventBus.Subscribe<PermanentUntappedEvent>(e => { if (ReferenceEquals(e.Permanent, forest)) untaps++; });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(elves)), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        taps.Should().Be(1);
        untaps.Should().Be(1);
        forest.IsTapped.Should().BeFalse();
    }
}
