using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 matrix row 8 — copy effects (layer 1, CR 613.1a) copy only the copiable
/// values (CR 707.2): printed characteristics plus other copy effects and the
/// copy's own "except" (707.9), never counters, animation or other effects.
/// Thespian's Stage has its own real-game tests (ThespiansStageInAGameTests).
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class Cr707CopyInAGameTests
{
    /// <summary>Phantasmal Image copying a Champion of the Parish with two +1/+1
    /// counters: it is a 1/1 Human Soldier Illusion, with no counters of its own.</summary>
    // Refused while a game builds Phantasmal Image with less than its factory gives (#4789, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule707_2_ACopyOfACreatureWithCounters_HasNoneOfTheCounters() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Phantasmal Image", Rule707_2_ACopyOfACreatureWithCounters_HasNoneOfTheCounters_WhenCast);

    private async Task Rule707_2_ACopyOfACreatureWithCounters_HasNoneOfTheCounters_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thalia's Lieutenant", "Phantasmal Image"], Battlefield: ["Champion of the Parish", "Plains", "Plains", "Island", "Island"]),
            new Seat());
        var image = t.In(t.Alice, ZoneType.Hand, "Phantasmal Image");
        var champion = t.In(t.Alice, ZoneType.Battlefield, "Champion of the Parish");
        t.PreferNames.Add("Champion of the Parish");
        CardSnapshotDto? original = null, copy = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Thalia's Lieutenant")),
            () => { original = Look.At(t, champion); return LiveTable.Cast(image); },
            () => { copy = Look.At(t, image); return null; }));

        t.Problems.Should().BeEmpty();
        (original!.Power, original.Toughness).Should().Be((3, 3));
        (copy!.Counters ?? new Dictionary<string, int>()).Should().BeEmpty("counters are not copiable values (CR 707.2)");
        (copy.Power, copy.Toughness).Should().Be((1, 1));
        // Today the copy takes the P/T but keeps its own name and subtypes (#3960).
        ExpectedFailure.Because(LayerIssues.CopyNameAndTypes, () =>
        {
            copy.Name.Should().Be("Champion of the Parish");
            copy.Subtypes.Should().BeEquivalentTo(["Human", "Soldier", "Illusion"], "the Image's own exception (CR 707.9b)");
        });
    }

    /// <summary>Phyrexian Metamorph copying an animated Mutavault copies the printed
    /// land: the animation is not a copiable value (CR 707.2), so the copy is an
    /// artifact land and not a creature.</summary>
    [Fact]
    public async Task Rule707_2_ACopyOfAnAnimatedManland_IsAnArtifactLandThatIsNotACreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Phyrexian Metamorph"], Battlefield: ["Mutavault", "Island", "Wastes", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var metamorph = t.In(t.Alice, ZoneType.Hand, "Phyrexian Metamorph");
        var animate = vault.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        t.PreferNames.Add("Mutavault");
        CardSnapshotDto? copy = null;
        var zone = ZoneType.Library;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(vault.InstanceId, animate.Id),
            () => LiveTable.Cast(metamorph),
            () => { zone = metamorph.Zone; if (zone == ZoneType.Battlefield) copy = Look.At(t, metamorph); return null; }));

        t.Problems.Should().BeEmpty();
        zone.Should().NotBe(ZoneType.Library, "the read step ran");
        metamorph.Zone.Should().NotBe(ZoneType.Hand, "the Metamorph was cast");
        // Today the Metamorph stays a 0/0 creature and dies.
        ExpectedFailure.Because(LayerIssues.CopyExceptions, () =>
        {
            zone.Should().Be(ZoneType.Battlefield, "a copy of a land is not a 0/0 creature");
            copy!.Name.Should().Be("Mutavault");
            copy.Types.Should().BeEquivalentTo(["Artifact", "Land"]);
            copy.Power.Should().BeNull();
        });
    }

    /// <summary>Spark Double copying a legendary creature: "it isn't legendary" is part
    /// of the copy effect (CR 707.9b), so both stay; it enters with an extra +1/+1 counter.</summary>
    [Fact]
    public async Task Rule707_9b_SparkDoubleOfALegend_IsNotLegendary_AndBothStay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Spark Double"], Battlefield: ["Kataki, War's Wage", "Island", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        var kataki = t.In(t.Alice, ZoneType.Battlefield, "Kataki, War's Wage");
        var dbl = t.In(t.Alice, ZoneType.Hand, "Spark Double");
        t.PreferNames.Add("Kataki, War's Wage");
        CardSnapshotDto? copy = null;
        var zones = (ZoneType.Library, ZoneType.Library);
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(dbl),
            () => { zones = (kataki.Zone, dbl.Zone); if (dbl.Zone == ZoneType.Battlefield) copy = Look.At(t, dbl); return null; }));

        t.Problems.Should().BeEmpty();
        zones.Should().Be((ZoneType.Battlefield, ZoneType.Battlefield), "the copy is not legendary (CR 704.5j does not apply)");
        (copy!.Supertypes ?? []).Should().NotContain("Legendary");
        ExpectedFailure.Because(LayerIssues.CopyNameAndTypes, () => copy.Name.Should().Be("Kataki, War's Wage"));
        // Today the "except it enters with an additional +1/+1 counter" is dropped: 2/1.
        ExpectedFailure.Because(LayerIssues.CopyExceptions, () =>
            (copy.Power, copy.Toughness).Should().Be((3, 2), "2/1 with one +1/+1 counter"));
    }
}
