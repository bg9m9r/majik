using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Api.Tests.LayerMatrix.BoardMoves;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4583 — CR 613.6: an effect with parts in more than one layer applies each part
/// in its own layer, to one set of objects. One cell per layer.
///
/// <para>Layers with no cell of their own shape, because no card in the pool has it:</para>
/// <list type="bullet">
/// <item>Layer 1: every "except" of the pool's copy effects is part of the copiable
/// values (CR 707.9), so no effect has a layer 1 part and a part elsewhere. The cell
/// is the nearest: what a copy effect gives in layer 1 then applies in 7a.</item>
/// <item>Layer 3: no implemented card changes text (CR 612).</item>
/// <item>Layer 7a: no characteristic-defining ability in the pool sets power or
/// toughness and also a characteristic of another layer. See layer 1's cell.</item>
/// <item>Layer 7d: the one switching effect (Wandering Fumarole's) has no other
/// part; its order against 7c is in <see cref="Cr613PowerToughnessInAGameTests"/>.</item>
/// </list>
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class Cr613TwoLayerEffectsInAGameTests
{
    private static ActivatedAbility NonMana(Permanent p) => p.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    /// <summary>Layers 1 and 7a. Phyrexian Metamorph enters as a copy of Tarmogoyf: it
    /// is an artifact creature (copiable values, layer 1) whose copied
    /// characteristic-defining ability sets its power and toughness in 7a.</summary>
    [Fact]
    public async Task Rule613_4a_ACopyOfTarmogoyf_AppliesTheCopiedCdaInLayer7a()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Phyrexian Metamorph"], Battlefield: ["Tarmogoyf", "Island", "Wastes", "Wastes", "Wastes", "Wastes"],
                Graveyard: ["Lightning Bolt", "Mountain"]),
            new Seat());
        var metamorph = t.In(t.Alice, ZoneType.Hand, "Phyrexian Metamorph");
        t.PreferNames.Add("Tarmogoyf");
        CardSnapshotDto? copy = null;
        var zone = ZoneType.Library;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(metamorph),
            () => { zone = metamorph.Zone; if (zone == ZoneType.Battlefield) copy = Look.At(t, metamorph); return null; }));

        t.Problems.Should().BeEmpty();
        zone.Should().Be(ZoneType.Battlefield);
        copy!.Types.Should().BeEquivalentTo(["Artifact", "Creature"]);
        (copy.Power, copy.Toughness).Should().Be((2, 3), "an instant and a land are in the graveyard (CR 613.4a, 707.2)");
    }

    /// <summary>Layers 2, 6 and 7c. Malevolent Whispers: "gain control ... It gets +2/+0
    /// and gains haste until end of turn." All three apply to the one creature, and all
    /// end at cleanup.</summary>
    [Fact]
    public async Task Rule613_6_ControlHasteAndPump_ApplyToOneCreature_AndEndTogether()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Whispers"], Battlefield: [.. Look.Of("Mountain", 4)]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var bears = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? during = null, after = null;
        Guid? controllerDuring = null, controllerAfter = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn && step == 1 && t.IsMain && t.StackCount == 0 && Look.Ready(t, p))
            {
                step++;
                after = Look.At(t, bears);
                controllerAfter = t.Facade.ContinuousEffects.EffectiveController(bears).Id;
                return null;
            }
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p)) return null;
            if (step == 0)
            {
                step++;
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Whispers"));
            }
            during ??= Look.At(t, bears);
            controllerDuring ??= t.Facade.ContinuousEffects.EffectiveController(bears).Id;
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        controllerDuring.Should().Be(t.Alice.Id);
        (during!.Power, during.Toughness).Should().Be((4, 2));
        // #4648 — the card binds by its own builder, which grants the haste
        // (CR 702.10), now that no template accounts for its whole text (#4730).
        KeywordsOf(during).Should().Contain("Haste");
        controllerAfter.Should().Be(t.Bob.Id);
        (after!.Power, after.Toughness).Should().Be((2, 2));
        KeywordsOf(after).Should().NotContain("Haste");
    }

    /// <summary>Layers 4 and 7b. Karn's +1 makes a noncreature artifact an artifact
    /// creature with power and toughness equal to its mana value. After the layer 4
    /// part it is no longer noncreature; the 7b part still applies to it (CR 613.6).</summary>
    [Fact]
    public async Task Rule613_6_KarnsAnimation_StaysOnTheSameArtifactInBothLayers()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Karn, the Great Creator"], Battlefield: ["Witch's Oven", .. Look.Wastes(4)]),
            new Seat());
        var oven = t.In(t.Alice, ZoneType.Battlefield, "Witch's Oven");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        t.PreferTargets.Add(oven.InstanceId);
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(karn),
            () => new ActivateLoyaltyAbilityCommand(karn.InstanceId, karn.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == 1).Id),
            () => { after = Look.At(t, oven); return null; }));

        t.Problems.Should().BeEmpty();
        after!.Types.Should().BeEquivalentTo(["Artifact", "Creature"]);
        (after.Power, after.Toughness).Should().Be((1, 1));
    }

    /// <summary>Layers 4, 5, 6 and 7b. Celestial Colonnade's animation: a 4/4 white and
    /// blue Elemental creature with flying and vigilance that is still a land.</summary>
    [Fact]
    public async Task Rule613_6_ColonnadesAnimation_AppliesTypeColorAbilitiesAndPowerToughness()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Celestial Colonnade", "Plains", "Island", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        var colonnade = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Celestial Colonnade");
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(colonnade.InstanceId, NonMana(colonnade).Id),
            () => { after = Look.At(t, colonnade); return null; }));

        t.Problems.Should().BeEmpty();
        after!.Types.Should().BeEquivalentTo(["Land", "Creature"]);
        after.Subtypes.Should().Contain("Elemental");
        after.Colors.Should().BeEquivalentTo(["White", "Blue"]);
        KeywordsOf(after).Should().Contain(["Flying", "Vigilance"]);
        (after.Power, after.Toughness).Should().Be((4, 4));
    }

    /// <summary>Layers 6 and 7c. Colossus Hammer's "+10/+10 and loses flying", on an
    /// Ornithopter under Empyrean Eagle: the creature loses flying, so the Eagle's
    /// bonus for flyers is gone while the Hammer's stays.</summary>
    [Fact]
    public async Task Rule613_6_ColossusHammer_RemovesFlyingAndAddsPowerToughness()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Colossus Hammer", "Empyrean Eagle", "Ornithopter", .. Look.Wastes(8)]),
            new Seat());
        var hammer = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Colossus Hammer");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        t.PreferTargets.Add(thopter.InstanceId);
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(hammer.InstanceId, hammer.Abilities.OfType<EquipActivatedAbility>().First().Id),
            () => { after = Look.At(t, thopter); return null; }));

        t.Problems.Should().BeEmpty();
        hammer.AttachedTo.Should().NotBeNull();
        KeywordsOf(after!).Should().NotContain("Flying");
        after!.Power.Should().Be(10, "0 +10, and no +1/+1 for a creature without flying");
        ExpectedFailure.Because(LayerIssues.ColossusHammerToughness, () =>
            after.Toughness.Should().Be(12, "2 +10, and no +1/+1 for a creature without flying"));
    }

    /// <summary>Layers 4 and 6 of a static ability's effect, from a source that loses
    /// its abilities. Harbinger of the Seas has only a layer 4 part: it has applied
    /// before layer 6 removes the ability, so the lands stay Islands (CR 613.6).</summary>
    [Fact]
    public async Task Rule613_6_ALayer4EffectOfAStaticAbility_SurvivesTheSourceLosingItInLayer6()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Harbinger of the Seas", "Mutavault"]), BobWithTrickster);
        var harbinger = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Harbinger of the Seas");
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { before = Look.At(t, vault); return null; },
                () => { after = Look.At(t, vault); return null; }),
            BobTricksters(t, () => harbinger, () => before is not null));

        t.Problems.Should().BeEmpty();
        harbinger.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Harbinger");
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
        {
            before!.Subtypes.Should().BeEquivalentTo(["Island"]);
            after!.Subtypes.Should().BeEquivalentTo(["Island"], "layer 4 applied before layer 6 removed the ability (CR 613.6)");
        });
    }
}
