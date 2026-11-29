using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// The class "if a [kind of] card (or token) would be put into a[n owner's]
/// graveyard from anywhere, exile it instead" (CR 614.1a, 614.6), in real
/// games with deck-built cards: Rest in Peace, Leyline of the Void, Dryad
/// Militant. A replacement applies while its source is on the battlefield; a
/// creature exiled instead never dies, so "when this dies" abilities (undying,
/// CR 702.93) do not trigger.
/// </summary>
public sealed class GraveyardExileInAGameTests
{
    /// <summary>Alice casts Lightning Bolt at Bob's Grizzly Bears with
    /// <paramref name="alicesPermanent"/> on her battlefield.</summary>
    private static async Task<LiveTable> BoltTheBears(string alicesPermanent, string bobsCreature = "Grizzly Bears")
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: [alicesPermanent, "Mountain"]),
            new Seat(Battlefield: [bobsCreature]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, bobsCreature).InstanceId);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));
        t.Problems.Should().BeEmpty();
        return t;
    }

    private static int Count(Majik.Core.Players.Player p, ZoneType zone, string name) =>
        p.Zones.GetZone(zone).GetCards().Count(c => c.Name == name);

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ADestroyedCreatureAndTheResolvedSpell_AreExiled_NotPutIntoAGraveyard()
    {
        var t = await BoltTheBears("Rest in Peace");

        Count(t.Bob, ZoneType.Exile, "Grizzly Bears").Should().Be(1, "the Bears would go to Bob's graveyard: exiled instead");
        Count(t.Alice, ZoneType.Exile, "Lightning Bolt").Should().Be(1, "a resolved spell would go to its owner's graveyard: exiled instead");
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Bob.Zones.Graveyard.Count.Should().Be(0);
    }

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_AnUndyingCreature_IsExiled_AndDoesNotReturn()
    {
        var t = await BoltTheBears("Rest in Peace", bobsCreature: "Young Wolf");

        Count(t.Bob, ZoneType.Exile, "Young Wolf").Should().Be(1);
        Count(t.Bob, ZoneType.Battlefield, "Young Wolf").Should().Be(0, "it never died, so undying did not trigger (CR 702.93a)");
    }

    [Fact]
    [Validates("Rest in Peace", 0)]
    [Validates("Rest in Peace", 1)]
    public async Task RestInPeace_WhenItEnters_EveryGraveyardIsExiled()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Rest in Peace"], Battlefield: ["Plains", "Mountain"], Graveyard: ["Lightning Bolt"]),
            new Seat(Graveyard: ["Grizzly Bears", "Young Wolf"]));
        var rip = t.In(t.Alice, ZoneType.Hand, "Rest in Peace");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(rip)));

        t.Problems.Should().BeEmpty();
        rip.Zone.Should().Be(ZoneType.Battlefield, "{1}{W}: a Plains for {W} and a Mountain for {1}");
        rip.Should().BeAssignableTo<Enchantment>();
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped);
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Bob.Zones.Graveyard.Count.Should().Be(0);
        Count(t.Alice, ZoneType.Exile, "Lightning Bolt").Should().Be(1);
        (Count(t.Bob, ZoneType.Exile, "Grizzly Bears") + Count(t.Bob, ZoneType.Exile, "Young Wolf")).Should().Be(2);
    }

    [Fact]
    [Validates("Rest in Peace", 0)]
    public async Task RestInPeace_TwoMountains_CannotPayItsWhite()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Rest in Peace"], Battlefield: ["Mountain", "Mountain"]),
            new Seat());
        var rip = t.In(t.Alice, ZoneType.Hand, "Rest in Peace");
        var offered = false;

        await t.RunAsync(p =>
        {
            if (t.AliceTurn && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == rip.InstanceId) == true) offered = true;
            return null;
        });

        t.Problems.Should().BeEmpty();
        offered.Should().BeFalse("its cost has {W}");
        rip.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task RestInPeace_InTheLibrary_ReplacesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"], Library: ["Rest in Peace"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        Count(t.Bob, ZoneType.Graveyard, "Grizzly Bears").Should().Be(1, "Rest in Peace applies only on the battlefield (CR 614.12)");
        Count(t.Alice, ZoneType.Graveyard, "Lightning Bolt").Should().Be(1);
    }

    [Fact]
    public async Task LeylineOfTheVoid_ExilesOnlyWhatWouldGoToAnOpponentsGraveyard()
    {
        var t = await BoltTheBears("Leyline of the Void");

        Count(t.Bob, ZoneType.Exile, "Grizzly Bears").Should().Be(1, "Bob is Alice's opponent");
        Count(t.Alice, ZoneType.Graveyard, "Lightning Bolt").Should().Be(1, "Alice's own graveyard is not affected");
    }

    [Fact]
    public async Task DryadMilitant_ExilesOnlyInstantAndSorceryCards()
    {
        var t = await BoltTheBears("Dryad Militant");

        Count(t.Alice, ZoneType.Exile, "Lightning Bolt").Should().Be(1, "an instant card would go to a graveyard");
        Count(t.Bob, ZoneType.Graveyard, "Grizzly Bears").Should().Be(1, "a creature card is not affected");
    }

    [Fact]
    public async Task Necrodominance_ExilesOnlyWhatWouldGoToItsControllersGraveyard()
    {
        var t = await BoltTheBears("Necrodominance");

        Count(t.Alice, ZoneType.Exile, "Lightning Bolt").Should().Be(1, "Alice's own graveyard is watched");
        Count(t.Bob, ZoneType.Graveyard, "Grizzly Bears").Should().Be(1, "Bob's graveyard is not");
    }

    [Fact]
    public async Task SanctifierEnVec_ExilesOnlyBlackOrRedObjects()
    {
        var t = await BoltTheBears("Sanctifier en-Vec");

        Count(t.Alice, ZoneType.Exile, "Lightning Bolt").Should().Be(1, "a red spell would go to a graveyard");
        Count(t.Bob, ZoneType.Graveyard, "Grizzly Bears").Should().Be(1, "a green creature is not affected");
    }
}
