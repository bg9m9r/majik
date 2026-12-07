using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 matrix rows 9, 11, 12, 13, 15 and 16 — control (layer 2) before the
/// layers that ask "you control" (CR 613.1b); "every creature type" against a
/// chosen type (702.73); characteristics outside the battlefield (604.3);
/// a modal double-faced card's back face (712.8); a Vehicle before and after
/// crewing (301.7).
/// </summary>
[Trait("Category", "LayerMatrix")]
public sealed class Cr613ControlAndZonesInAGameTests
{
    // ---- Row 9: control change, then a "you control" anthem and a granted ability (CR 613.1b, 613.1f) ----

    /// <summary>Alice takes Bob's Champion of the Parish with Zealous Conscripts:
    /// control is layer 2, so Alice's Honor of the Pure (white creatures you control,
    /// layer 7c) now applies to it, and it gains haste in layer 6.</summary>
    [Fact]
    public async Task Rule613_1b_AStolenCreature_GetsItsNewControllersAnthem_AndTheGrantedHaste()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Honor of the Pure", "Zealous Conscripts"],
                Battlefield: ["Plains", "Plains", "Mountain", "Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Champion of the Parish"]));
        var champion = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Champion of the Parish");
        t.PreferTargets.Add(champion.InstanceId);
        CardSnapshotDto? before = null, after = null;
        Guid? controller = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Honor of the Pure")),
            () => { before = Look.At(t, champion); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts")); },
            () => { after = Look.At(t, champion); controller = t.Facade.ContinuousEffects.EffectiveController(champion).Id; return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((1, 1), "Alice's anthem is not Bob's");
        controller.Should().Be(t.Alice.Id);
        (after!.Power, after.Toughness).Should().Be((2, 2), "layer 2 comes before 7c (CR 613.1b)");
        (after.Keywords ?? []).Concat(after.UnprovenKeywords ?? []).Should().Contain("Haste");
    }

    // ---- Row 11: changeling against Plague Engineer (CR 702.73, 613.1d) ----

    [Fact]
    public async Task Rule702_73_AChangeling_IsTheTypePlagueEngineerChose()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Plague Engineer"], Battlefield: ["Swamp", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Unsettled Mariner"]));
        var mariner = t.In(t.Bob, ZoneType.Battlefield, "Unsettled Mariner");
        t.PreferNames.Add("Elf");
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Plague Engineer")),
            () => { after = Look.At(t, mariner); return null; }));

        t.Problems.Should().BeEmpty();
        (after!.Power, after.Toughness).Should().Be((1, 1), "a changeling is an Elf (CR 702.73a)");
    }

    // ---- Row 12: Tarmogoyf counts Kindred and has its P/T in every zone (CR 604.3, 205.2a) ----

    /// <summary>Graveyards hold an instant, a land, a Kindred instant and a creature
    /// (Bob's Tarmogoyf): four card types. Every Tarmogoyf, in any zone, is 4/5.</summary>
    [Fact]
    public async Task Rule604_3_TarmogoyfHasItsPowerAndToughness_InEveryZone()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Tarmogoyf"], Battlefield: ["Forest", "Forest"], Graveyard: ["Lightning Bolt", "Mountain", "Tarfire"]),
            new Seat(Graveyard: ["Tarmogoyf"]));
        var inHand = t.In(t.Alice, ZoneType.Hand, "Tarmogoyf");
        var inGraveyard = t.In(t.Bob, ZoneType.Graveyard, "Tarmogoyf");
        CardSnapshotDto? hand = null, graveyard = null, battlefield = null;
        await t.RunAsync(Look.InMain(t,
            () => { hand = Look.At(t, inHand); graveyard = Look.At(t, inGraveyard); return LiveTable.Cast(inHand); },
            () => { battlefield = Look.At(t, inHand); return null; }));

        t.Problems.Should().BeEmpty();
        (battlefield!.Power, battlefield.Toughness).Should().Be((4, 5));
        (hand!.Power, hand.Toughness).Should().Be((4, 5), "a CDA works in every zone (CR 604.3)");
        (graveyard!.Power, graveyard.Toughness).Should().Be((4, 5), "it counts itself in the graveyard (Tarmogoyf ruling)");
    }

    // ---- Row 13: a characteristic-changing effect outside the battlefield (CR 604.3, 613.1d) ----

    /// <summary>Grist: "As long as Grist isn't on the battlefield, it's a 1/1 Insect
    /// creature in addition to its other types." In the hand and the graveyard.</summary>
    [Fact]
    public async Task Rule604_3_GristIsA1x1InsectCreature_InTheHandAndTheGraveyard()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Grist, the Hunger Tide"]), new Seat(Graveyard: ["Grist, the Hunger Tide"]));
        var hand = t.In(t.Alice, ZoneType.Hand, "Grist, the Hunger Tide");
        var yard = t.In(t.Bob, ZoneType.Graveyard, "Grist, the Hunger Tide");
        CardSnapshotDto? h = null, g = null;
        await t.RunAsync(Look.InMain(t, () => { h = Look.At(t, hand); g = Look.At(t, yard); return null; }));

        t.Problems.Should().BeEmpty();
        foreach (var d in new[] { h!, g! })
        {
            d.Types.Should().Contain(["Planeswalker", "Creature"]);
            d.Subtypes.Should().Contain("Insect");
            (d.Power, d.Toughness).Should().Be((1, 1));
        }
    }

    // ---- Row 15: a modal double-faced card's back face (CR 712.8) ----

    [Fact]
    public async Task Rule712_8_AnMdfcPlayedAsItsBackFace_HasOnlyTheBackFacesCharacteristics()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Sink into Stupor"], Battlefield: ["Island", "Island", "Island"]), new Seat());
        var mdfc = t.In(t.Alice, ZoneType.Hand, "Sink into Stupor");
        CardSnapshotDto? land = null;
        await t.RunAsync(Look.InMain(t,
            () =>
            {
                var option = t.Prompts.Last(p => p.PlayerId == t.Alice.Id)
                    .LegalActions?.CastOptions?.FirstOrDefault(o => o.Kind == "BackFace")
                    ?? throw new InvalidOperationException("no back face option: " + string.Join(", ", t.Prompts.Last(p => p.PlayerId == t.Alice.Id).LegalActions?.CastOptions?.Select(o => o.Kind + " " + o.Label) ?? []));
                return new CastSpellCommand(mdfc.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
            },
            () =>
            {
                // The land on the battlefield is the back face's object, found by what is there.
                land = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id).Battlefield.Cards
                    .FirstOrDefault(c => c.Name != "Island");
                return null;
            }));

        t.Problems.Should().BeEmpty();
        land.Should().NotBeNull("the back face was played as a land");
        land!.Name.Should().Be("Soporific Springs");
        land.Types.Should().BeEquivalentTo(["Land"]);
        land.ManaValue.Should().Be(0, "a modal DFC with its back face up has only the back face's characteristics, and the back face has no mana cost (CR 712.8d; the front-face mana value of 712.8e is for transforming DFCs)");
        (land.Colors ?? []).Should().BeEmpty();
    }

    // ---- Row 16: a Vehicle, uncrewed and crewed (CR 301.7, 702.122a, 613.1d) ----

    /// <summary>A crewed Vehicle is an artifact creature with its printed power and
    /// toughness (CR 301.7b).</summary>
    [Fact]
    public async Task Rule702_122a_ACrewedVehicleIsAnArtifactCreature()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Smuggler's Copter", "Grizzly Bears"]), new Seat());
        var copter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Smuggler's Copter");
        var crew = copter.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().Single();
        CardSnapshotDto? crewed = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(copter.InstanceId, crew.Id),
            () => { crewed = Look.At(t, copter); return null; }));

        t.Problems.Should().BeEmpty();
        crewed!.Types.Should().BeEquivalentTo(["Artifact", "Creature"]);
        (crewed.Power, crewed.Toughness).Should().Be((3, 3));
    }

    /// <summary>An uncrewed Vehicle is an artifact, not a creature (CR 301.7).</summary>
    [Fact]
    public async Task Rule301_7_AnUncrewedVehicleIsNotACreature()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Smuggler's Copter"], Battlefield: ["Grizzly Bears", "Wastes", "Wastes"]), new Seat());
        var copter = (Permanent)t.In(t.Alice, ZoneType.Hand, "Smuggler's Copter");
        CardSnapshotDto? uncrewed = null;
        bool? creature = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(copter),
            () => { uncrewed = Look.At(t, copter); creature = copter.IsEffectivelyCreature(); return null; }));

        t.Problems.Should().BeEmpty();
        uncrewed.Should().NotBeNull("the Copter was cast and resolved");
        copter.Zone.Should().Be(ZoneType.Battlefield);
        ExpectedFailure.Because(LayerIssues.UncrewedVehicleIsACreature, () =>
        {
            uncrewed!.Types.Should().BeEquivalentTo(["Artifact"]);
            creature.Should().BeFalse();
        });
    }
}
