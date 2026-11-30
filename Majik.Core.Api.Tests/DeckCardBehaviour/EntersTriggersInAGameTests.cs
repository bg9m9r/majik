using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3998 — an enters ability triggers when its permanent enters, and it
/// resolves even if the permanent has left the battlefield by then (CR 603.6a,
/// 603.10: enters abilities do not look back, and once triggered the ability
/// exists apart from its source, CR 113.7a). Only an effect that acts on the
/// permanent itself, or lasts "until it leaves the battlefield" (CR 610.3c),
/// does nothing once it has gone. Every proof is a real game: the cards are
/// cast from hand and leave through the rules (the legend rule, toughness 0).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EntersTriggersInAGameTests
{
    private static readonly string[] Lands =
    [
        "Mountain", "Mountain", "Mountain", "Mountain", "Swamp", "Swamp", "Swamp", "Swamp",
        "Forest", "Forest", "Forest", "Forest",
    ];

    private static int Count(Player p, string name) =>
        p.Zones.Battlefield.GetCards().Count(c => c.Name == name);

    [Fact]
    public async Task PiaNalaar_TwoPias_KeepingTheOldOne_MakeTwoThopters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pia Nalaar", "Pia Nalaar"], Battlefield: [.. Lands]),
            new Seat(Battlefield: [.. Lands]));
        var pias = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Pia Nalaar").ToList();
        var (first, second) = (pias[0], pias[1]);
        t.PreferTargets.Add(first.InstanceId); // the legend rule: keep the old one
        (ZoneType First, ZoneType Second, int Thopters)? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(first),
            () => LiveTable.Cast(second),
            () => { after = (first.Zone, second.Zone, Count(t.Alice, "Thopter")); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("both Pias resolved and the main phase went on");
        after!.Value.First.Should().Be(ZoneType.Battlefield, "the old Pia was kept (CR 704.5j)");
        after.Value.Second.Should().Be(ZoneType.Graveyard, "the new Pia went to the graveyard by the legend rule");
        after.Value.Thopters.Should().Be(2,
            "each Pia's enters ability triggered and resolved; the second one's source had left, but its effect does not act on it (CR 603.6a, 113.7a)");
    }

    [Fact]
    public async Task ElvishVisionary_DyingAtOnceToToughnessZero_StillDrawsACard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Elvish Visionary"], Battlefield: [.. Lands, "Heartless Summoning"]),
            new Seat(Battlefield: [.. Lands]));
        var visionary = t.In(t.Alice, ZoneType.Hand, "Elvish Visionary");
        (ZoneType Zone, int Hand)? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(visionary),
            () => { after = (visionary.Zone, t.Alice.Zones.Hand.GetCards().Count()); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("Elvish Visionary resolved and the main phase went on");
        after!.Value.Zone.Should().Be(ZoneType.Graveyard, "a 1/1 under Heartless Summoning is 0/0 and dies at once (CR 704.5f)");
        after.Value.Hand.Should().Be(1, "its enters ability still draws a card (CR 603.6a)");
    }

    [Fact]
    public async Task Yawgmoth_OrcishBowmasters_DyingAtOnce_StillDealsItsDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Orcish Bowmasters"], Battlefield: [.. Lands, "Heartless Summoning"]),
            new Seat(Battlefield: [.. Lands]));
        var bowmasters = t.In(t.Alice, ZoneType.Hand, "Orcish Bowmasters");
        t.PreferTargets.Add(t.Bob.Id);
        (ZoneType Zone, int BobLife)? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(bowmasters),
            () => { after = (bowmasters.Zone, t.Bob.LifeTotal); return null; }));

        t.Problems.Should().BeEmpty();
        after.Should().NotBeNull("Orcish Bowmasters resolved and the main phase went on");
        after!.Value.Zone.Should().Be(ZoneType.Graveyard, "a 1/1 under Heartless Summoning is 0/0 and dies at once");
        after.Value.BobLife.Should().Be(19, "its enters ability still deals 1 damage to the target (CR 603.6a)");
    }
}
