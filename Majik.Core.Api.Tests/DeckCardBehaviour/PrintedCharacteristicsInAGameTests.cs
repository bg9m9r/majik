using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3840 / #3829 — a card's mana cost, types and power/toughness are the
/// printed ones from the card data (CR 202.1, 205, 208), not the ones its
/// factory typed. On main Vindicate cost {W}{B}{B}, Bloodghast {1}{B}, Anger
/// of the Gods {2}{R}.
/// </summary>
public class PrintedCharacteristicsInAGameTests
{
    /// <summary>CR 202.1 — Vindicate costs {1}{W}{B}: Plains, Swamp and
    /// Mountain cast it (its factory's {W}{B}{B} could not be paid).</summary>
    [Fact]
    public async Task Vindicate_CostsOneWhiteBlack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Vindicate"], Battlefield: ["Plains", "Swamp", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var vindicate = t.In(t.Alice, ZoneType.Hand, "Vindicate");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(vindicate)));

        t.Problems.Should().BeEmpty();
        vindicate.ManaCost.Should().Be("{1}{W}{B}");
        bears.Zone.Should().Be(ZoneType.Graveyard);
        vindicate.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 202.1 — Bloodghast costs {B}{B}: a Swamp and a Mountain do
    /// not cast it (its factory's {1}{B} could be).</summary>
    [Fact]
    public async Task Bloodghast_IsNotCast_WithOneBlackSource()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bloodghast"], Battlefield: ["Swamp", "Mountain"]),
            new Seat());
        var ghast = t.In(t.Alice, ZoneType.Hand, "Bloodghast");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ghast)));

        ghast.Zone.Should().Be(ZoneType.Hand, "{B}{B} cannot be paid with one black source");
        ghast.ManaCost.Should().Be("{B}{B}");
    }

    /// <summary>CR 202.1, 305.6 — Bloodghast is cast with two black sources.
    /// One is Barren Moor, which the card data types as a plain land (its
    /// factory added a Swamp subtype it does not print): it still taps for
    /// {B} with its own printed ability.</summary>
    [Fact]
    public async Task Bloodghast_IsCast_WithTwoBlackSources_OneOfThemBarrenMoor()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bloodghast"], Battlefield: ["Swamp", "Barren Moor"]),
            new Seat());
        var ghast = t.In(t.Alice, ZoneType.Hand, "Bloodghast");
        var moor = t.In(t.Alice, ZoneType.Battlefield, "Barren Moor");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ghast)));

        t.Problems.Should().BeEmpty();
        ghast.Zone.Should().Be(ZoneType.Battlefield);
        moor.Subtypes.Should().BeEmpty("Barren Moor prints no land type");
        ((Permanent)moor).IsTapped.Should().BeTrue("it paid one {B}");
    }

    /// <summary>CR 202.1 — Anger of the Gods costs {1}{R}{R}: a Mountain and
    /// two Swamps do not cast it; two Mountains and a Swamp do. (Its damage to
    /// the opponent's creatures in a real game is #3886.)</summary>
    [Fact]
    public async Task AngerOfTheGods_NeedsTwoRed()
    {
        var oneRed = LiveTable.Create(
            new Seat(Hand: ["Anger of the Gods"], Battlefield: ["Mountain", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var anger1 = oneRed.In(oneRed.Alice, ZoneType.Hand, "Anger of the Gods");
        await oneRed.RunAsync(oneRed.InMain(() => LiveTable.Cast(anger1)));
        anger1.Zone.Should().Be(ZoneType.Hand, "{1}{R}{R} cannot be paid with one red source");
        oneRed.In(oneRed.Bob, ZoneType.Battlefield, "Grizzly Bears").Should().NotBeNull();

        var twoRed = LiveTable.Create(
            new Seat(Hand: ["Anger of the Gods"], Battlefield: ["Mountain", "Mountain", "Swamp"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var anger2 = twoRed.In(twoRed.Alice, ZoneType.Hand, "Anger of the Gods");
        await twoRed.RunAsync(twoRed.InMain(() => LiveTable.Cast(anger2)));
        twoRed.Problems.Should().BeEmpty();
        anger2.Zone.Should().Be(ZoneType.Graveyard, "it was cast with {1}{R}{R} and resolved");
        twoRed.Alice.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsTapped: true }).Should().Be(3);
    }

    /// <summary>CR 107.4f, 202.1 — Dismember costs {1}{B/P}{B/P}: each
    /// Phyrexian pip is paid with {B} or 2 life. A Mountain and 4 life
    /// cast it.</summary>
    [Fact]
    public async Task Dismember_KeepsItsPhyrexianPips()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dismember"], Battlefield: ["Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var dismember = t.In(t.Alice, ZoneType.Hand, "Dismember");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var mountain = t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        t.ManaAnswer = _ => new Majik.Core.Api.Commands.ChooseManaCommand(new[] { mountain.InstanceId }, new[] { 0, 1 });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(dismember)));

        t.Problems.Should().BeEmpty();
        dismember.ManaCost.Should().Be("{1}{B/P}{B/P}");
        t.Alice.LifeTotal.Should().Be(16, "both Phyrexian pips were paid with 2 life each");
        dismember.Zone.Should().Be(ZoneType.Graveyard, "it was cast and resolved");
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>CR 202.1, 205 — Roiling Vortex is a {1}{R} enchantment: one
    /// Mountain does not cast it; a Mountain and a Swamp do, and it is an
    /// enchantment on the battlefield.</summary>
    [Fact]
    [Validates("Roiling Vortex", 0)]
    public async Task RoilingVortex_CostsOneRed_AndIsAnEnchantment()
    {
        var short1 = LiveTable.Create(
            new Seat(Hand: ["Roiling Vortex"], Battlefield: ["Mountain"]),
            new Seat());
        var vortex1 = short1.In(short1.Alice, ZoneType.Hand, "Roiling Vortex");
        await short1.RunAsync(short1.InMain(() => LiveTable.Cast(vortex1)));
        vortex1.Zone.Should().Be(ZoneType.Hand, "{1}{R} needs two mana");

        var t = LiveTable.Create(
            new Seat(Hand: ["Roiling Vortex"], Battlefield: ["Mountain", "Swamp"]),
            new Seat());
        var vortex = t.In(t.Alice, ZoneType.Hand, "Roiling Vortex");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(vortex)));

        t.Problems.Should().BeEmpty();
        vortex.Zone.Should().Be(ZoneType.Battlefield);
        vortex.ManaCost.Should().Be("{1}{R}");
        vortex.HasType(CardType.Enchantment).Should().BeTrue();
        vortex.HasType(CardType.Creature).Should().BeFalse();
    }
}
