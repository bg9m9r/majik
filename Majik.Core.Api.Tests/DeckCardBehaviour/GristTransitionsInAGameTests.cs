using FluentAssertions;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4171 review: Grist, the Hunger Tide is a creature only off the battlefield (CR 113.6c, 604.3).
/// Entering, it is looked at as it exists on the battlefield (CR 603.10, 614.12): not a creature.
/// Leaving, it is looked back at as it was on the battlefield (CR 603.6c, 603.10a): not a creature,
/// so it does not "die" as a creature.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class GristTransitionsInAGameTests
{
    private const string Grist = "Grist, the Hunger Tide";

    [Fact]
    public async Task GristEntering_IsNotACreatureEntering_SoulWardenGainsNothing()
    {
        var t = LiveTable.Create(new Seat(Hand: [Grist], Battlefield: ["Soul Warden", "Swamp", "Forest", "Wastes"]), new Seat());
        var grist = t.In(t.Alice, ZoneType.Hand, Grist);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(grist)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        grist.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.LifeTotal.Should().Be(20, "Grist enters as a planeswalker, not a creature (CR 603.10, 614.12)");
    }

    [Fact]
    public async Task ControlOnTheBattlefield_ABearsEntering_DoesGainLife()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Grizzly Bears"], Battlefield: ["Soul Warden", "Forest", "Forest"]), new Seat());
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Grizzly Bears"))), maxTurns: 1);
        t.Alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public async Task GristDyingAsAPlaneswalker_IsNotACreatureDying_MidnightReaperDoesNothing()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Midnight Reaper", Grist, "Mountain"]), new Seat());
        var grist = t.In(t.Alice, ZoneType.Battlefield, Grist);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(grist.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        grist.Zone.Should().Be(ZoneType.Graveyard, "the Bolt took its loyalty");
        t.Alice.LifeTotal.Should().Be(20, "it was a planeswalker, not a creature, when it died (CR 603.10a)");
    }

    [Fact]
    public async Task ControlOnTheBattlefield_ABearsDying_DoesTriggerMidnightReaper()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Midnight Reaper", "Grizzly Bears", "Mountain"]), new Seat());
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(bears.InstanceId);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);
        t.Alice.LifeTotal.Should().Be(19);
    }

    // "creatures died this turn" tally (TurnDriver.RecordCreatureDied), read by Tragic Slip's morbid.
    private static async Task<ZoneType> BobsBearsAfterBoltingThenSlipping(string victim)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Tragic Slip"], Battlefield: [victim, "Mountain", "Swamp"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var target = t.In(t.Alice, ZoneType.Battlefield, victim);
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var slip = t.In(t.Alice, ZoneType.Hand, "Tragic Slip");
        await t.RunAsync(t.InMain(
            () => { t.PreferTargets.Clear(); t.PreferTargets.Add(target.InstanceId); return LiveTable.Cast(bolt); },
            () => { t.PreferTargets.Clear(); t.PreferTargets.Add(bears.InstanceId); return LiveTable.Cast(slip); }), maxTurns: 1);
        t.Problems.Should().BeEmpty();
        target.Zone.Should().Be(ZoneType.Graveyard);
        return bears.Zone;
    }

    [Fact]
    public async Task GristDying_IsNotACreatureDying_TragicSlipIsNotMorbid()
        => (await BobsBearsAfterBoltingThenSlipping(Grist)).Should().Be(ZoneType.Battlefield, "no creature died: only -1/-1 (CR 603.10a)");

    [Fact]
    public async Task ControlOnTheBattlefield_ABearsDying_MakesTragicSlipMorbid()
        => (await BobsBearsAfterBoltingThenSlipping("Grizzly Bears")).Should().Be(ZoneType.Graveyard, "a creature died: -13/-13");
}
