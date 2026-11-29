using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3827: Skewer the Critics' characteristics, "{2}{R} Sorcery", in real games
/// with the deck-built card. Spectacle (line 1) and the damage (line 2) are
/// proved in <c>SpectacleInAGameTests</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SkewerTheCriticsValidationTests
{
    [Fact]
    [Validates("Skewer the Critics", 0)]
    [Validates("Skewer the Critics", 2)]
    public async Task ForItsManaCost_ThreeMountains_CastItInAliceMainPhase_AndItDealsThree()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Skewer the Critics"], Battlefield: ["Mountain", "Mountain", "Mountain"]), new Seat());
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        t.PreferTargets.Add(t.Bob.Id);
        var offeredOutsideHerMain = false;

        await t.RunAsync(p =>
        {
            var offered = p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == skewer.InstanceId) == true;
            if (offered && (!t.AliceTurn || !t.IsMain || t.StackCount > 0)) offeredOutsideHerMain = true;
            return offered && t.AliceTurn && t.IsMain && t.StackCount == 0 ? LiveTable.Cast(skewer) : null;
        });

        t.Problems.Should().BeEmpty();
        offeredOutsideHerMain.Should().BeFalse("a sorcery is cast only in its controller's main phase with an empty stack (CR 307.1)");
        t.Bob.LifeTotal.Should().Be(17, "it deals 3 damage to any target");
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped, "{2}{R} takes all three Mountains");
        skewer.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Skewer the Critics", 0)]
    public async Task ForItsManaCost_TwoMountains_CannotCastIt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Skewer the Critics"], Battlefield: ["Mountain", "Mountain"]), new Seat());
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        var offered = false;

        await t.RunAsync(p =>
        {
            offered |= t.AliceTurn && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == skewer.InstanceId) == true;
            return null;
        });

        t.Problems.Should().BeEmpty();
        offered.Should().BeFalse("{2}{R} needs three mana, and no opponent lost life for spectacle");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [Validates("Skewer the Critics", 0)]
    public async Task ForItsManaCost_ThreePlains_CannotCastIt_ItNeedsRed()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Skewer the Critics"], Battlefield: ["Plains", "Plains", "Plains"]), new Seat());
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        var offered = false;

        await t.RunAsync(p =>
        {
            offered |= t.AliceTurn && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == skewer.InstanceId) == true;
            return null;
        });

        t.Problems.Should().BeEmpty();
        offered.Should().BeFalse("{2}{R} needs one red mana");
    }

    [Fact]
    [Validates("Skewer the Critics", 0)]
    [Validates("Skewer the Critics", 2)]
    public async Task ForItsManaCost_PlainsPlainsMountain_CastIt_AndThreeDamageKillsAThreeToughnessCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Skewer the Critics"], Battlefield: ["Plains", "Plains", "Mountain"]),
            new Seat(Battlefield: ["Centaur Courser"]));
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        var courser = t.In(t.Bob, ZoneType.Battlefield, "Centaur Courser");
        t.PreferTargets.Add(courser.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(skewer)));

        t.Problems.Should().BeEmpty();
        skewer.Zone.Should().Be(ZoneType.Graveyard, "the generic {2} is paid with two Plains and {R} with the Mountain");
        courser.Zone.Should().Be(ZoneType.Graveyard, "any target: 3 damage to a 3/3 creature destroys it");
        t.Bob.LifeTotal.Should().Be(20);
    }
}
