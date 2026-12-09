using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using static Majik.Core.Api.Tests.LayerMatrix.BoardMoves;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #5166 — "loses all abilities" (Merfolk Trickster) leaves alone every effect
/// that is not a static ability of the creature (CR 611.2). Its static ability
/// that applied before layer 6 (CR 613.6) has no creature a real game builds
/// yet (#3654); LostAbilitiesGuardTests asks that of every layer. #5193 — a face-down permanent starts the layers as the
/// 2/2 of CR 708.2a, whatever card is under it (CR 613.2b), and that is what a
/// copy of it takes (CR 707.2).
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class Cr613LostAbilitiesAndFaceDownInAGameTests
{
    private static ActivatedAbility NonMana(Permanent p) => p.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    // ---- #5166: what "loses all abilities" does not take ----

    [Fact]
    public async Task Rule611_2_ACreatureLiquimetalCoatingMadeAnArtifact_StaysOneWhenItLosesAllAbilities()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Liquimetal Coating", "Grizzly Bears"]),
            BobWithTrickster);
        var coating = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Liquimetal Coating");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var coated = false;
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(
            Look.InMain(t,
                () =>
                {
                    t.TargetOrder.Enqueue(bears.InstanceId);
                    return new ActivateAbilityCommand(coating.InstanceId, NonMana(coating).Id);
                },
                () => { before = Look.At(t, bears); coated = true; return null; },
                () => { after = Look.At(t, bears); return null; }),
            BobTricksters(t, () => bears, () => coated));

        t.Problems.Should().BeEmpty();
        bears.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Bears");
        before!.Types.Should().Contain("Artifact");
        after!.Types.Should().Contain("Artifact", "the effect is not an ability of the Bears (CR 611.2)");
    }

    [Fact]
    public async Task Rule613_7_ALandCreatureAnimatedAfterItLostAllAbilities_HasTheAnimationsHasteAndBasePt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub"], Battlefield: ["Dryad Arbor", "Forest", "Forest"]),
            BobWithTrickster);
        var arbor = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        t.PreferTargets.Add(arbor.InstanceId);
        var ready = false;
        CardSnapshotDto? after = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { ready = true; return null; },
                () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Badgermole Cub")),
                () => { after = Look.At(t, arbor); return null; }),
            BobTricksters(t, () => arbor, () => ready));

        t.Problems.Should().BeEmpty();
        KeywordsOf(after!).Should().Contain("Haste", "earthbend's haste is later than the removal (CR 613.7)");
        (after!.Power, after.Toughness).Should().Be((1, 1), "base 0/0 from the earthbend and one +1/+1 counter");
    }

    // ---- #5193: a face-down permanent ----

    [Fact]
    public async Task Rule708_2a_AManifestedLegend_HasNoNameSupertypeSubtypeOrManaCost_UntilTurnedFaceUp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Shift"], Battlefield: ["Memnite", "Island", "Island", "Plains", "Plains"],
                Library: ["Thalia, Guardian of Thraben"]),
            new Seat());
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId);
        Permanent? faceDown = null;
        (string Name, string Cost, int Value, int Supertypes, int Subtypes, int Colors)? down = null;
        IReadOnlyList<LayerShadow.Difference>? shadow = null;
        await t.RunAsync(Look.InMain(t,
            () => Manifest(t, "Thalia, Guardian of Thraben"),
            () =>
            {
                faceDown = FaceDown(t.Alice)!;
                down = (faceDown.GetEffectiveName(), faceDown.GetEffectiveManaCost(), faceDown.GetEffectiveManaValue(),
                    faceDown.GetEffectiveSupertypes().Count, faceDown.GetEffectiveSubtypes().Count,
                    faceDown.GetEffectiveColors().Count);
                shadow = Look.Shadow(t);
                return new ActivateAbilityCommand(faceDown.InstanceId, NonMana(faceDown).Id);
            },
            () => null));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        down.Should().Be(("", "", 0, 0, 0, 0));
        var thalia = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Should().ContainSingle(c => c.Name == "Thalia, Guardian of Thraben").Subject;
        thalia.GetEffectiveName().Should().Be("Thalia, Guardian of Thraben");
        thalia.GetEffectiveSupertypes().Should().Contain(CardSupertype.Legendary);
        thalia.GetEffectiveSubtypes().Should().Contain(CardSubtype.Human);
        thalia.GetEffectiveManaValue().Should().Be(2);
    }

    [Fact]
    public async Task Rule708_2a_AManifestedLand_IsACreatureAndNotALand_AndAnEffectAppliesToIts2x2()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Heartless Summoning", "Reality Shift"],
                Battlefield: ["Grizzly Bears", "Swamp", "Swamp", "Island", "Island"], Library: ["Forest"]),
            new Seat());
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        CardSnapshotDto? down = null;
        IReadOnlySet<CardType>? types = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Heartless Summoning")),
            () => Manifest(t, "Forest"),
            () =>
            {
                var faceDown = FaceDown(t.Alice)!;
                types = faceDown.ActiveEffects!.EffectiveTypes(faceDown);
                down = Look.At(t, faceDown);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        types.Should().BeEquivalentTo([CardType.Creature]);
        (down!.Power, down.Toughness).Should().Be((1, 1), "-1/-1 applies in layer 7c to the face-down 2/2 (CR 613.2b, 613.4c)");
    }

    [Fact]
    public async Task Rule201_2a_TwoFaceDownCreatures_DoNotShareAName()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Shift", "Reality Shift", "Echoing Truth"],
                Battlefield: ["Memnite", "Ornithopter", "Island", "Island", "Island", "Island", "Island", "Island"],
                Library: ["Forest", "Forest"]),
            new Seat());
        var shifts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Reality Shift").ToArray();
        t.TargetOrder.Enqueue(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId);
        t.TargetOrder.Enqueue(t.In(t.Alice, ZoneType.Battlefield, "Ornithopter").InstanceId);
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(shifts[0]),
            () => LiveTable.Cast(shifts[1]),
            () =>
            {
                t.TargetOrder.Enqueue(t.Alice.Zones.Battlefield.GetCards().OfType<ManifestedCreature>().First().InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Echoing Truth"));
            },
            () => null));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().OfType<ManifestedCreature>().Should().ContainSingle(
            "only the target is returned: a nameless object has the same name as none");
    }

    [Fact]
    public async Task Rule707_2_ACopyOfAFaceDownCreature_TakesTheFaceDownValues()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Shift", "Spark Double"],
                Battlefield: ["Memnite", "Island", "Island", "Island", "Wastes", "Wastes", "Wastes"],
                Library: ["Thalia, Guardian of Thraben"]),
            new Seat());
        var dbl = (Permanent)t.In(t.Alice, ZoneType.Hand, "Spark Double");
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId);
        (string Name, int Supertypes, int Subtypes)? copy = null;
        IReadOnlyList<LayerShadow.Difference>? shadow = null;
        await t.RunAsync(Look.InMain(t,
            () => Manifest(t, "Thalia, Guardian of Thraben"),
            () => { t.PreferTargets.Add(FaceDown(t.Alice)!.InstanceId); return LiveTable.Cast(dbl); },
            () =>
            {
                copy = (dbl.GetEffectiveName(), dbl.GetEffectiveSupertypes().Count, dbl.GetEffectiveSubtypes().Count);
                shadow = Look.Shadow(t);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        dbl.Zone.Should().Be(ZoneType.Battlefield);
        shadow.Should().BeEmpty();
        copy.Should().Be(("", 0, 0));
        ((Creature)dbl).GetPower().Should().BeOneOf([2, 3], "2/2, plus Spark Double's counter once #4483 gives it");
    }

    private static GameCommand Manifest(LiveTable t, string top)
    {
        PutOnTopOfLibrary(t, t.Alice, top);
        return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Reality Shift"));
    }
}
