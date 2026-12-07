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
/// #4583 — the dependency families: one effect must be applied before another
/// because the second asks about what the first changes (CR 613.8a inside one
/// layer, CR 613.1 across layers). Three families: type-changing before "all
/// creatures"; ability-removing before ability-reading; control before "you
/// control". The asking effect is on the battlefield before the change it asks
/// about is made.
///
/// <para>No implemented card has a layer 4 effect over "creatures" (Xenograft,
/// Maskwood Nexus, Arcane Adaptation are not in the engine), and none has a layer 6
/// effect over creatures with an ability, so those same-layer shapes are covered
/// by the land-type pairs (<see cref="Cr613TypeLayerInAGameTests"/>) and by the
/// existence of a lord's effect.</para>
/// </summary>
[Trait("Category", "LayerMatrix")]
public sealed class Cr613DependencyInAGameTests
{
    private static ActivatedAbility NonMana(Permanent p) => p.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    // ---- Family 1: a type-changing effect before "all creatures" ----

    /// <summary>Anthem of Champions asks which permanents are creatures after layer 4:
    /// Mutavault animated afterwards gets +1/+1.</summary>
    [Fact]
    public async Task Rule613_1d_AnAnthemOlderThanAnAnimation_ReachesTheAnimatedLand()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Anthem of Champions", "Mutavault", "Wastes"]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(vault.InstanceId, NonMana(vault).Id),
            () => { after = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        after!.Types.Should().Contain("Creature");
        ExpectedFailure.Because(LayerIssues.CreatureByClass, () =>
            (after.Power, after.Toughness).Should().Be((3, 3), "layer 4 comes before 7c (CR 613.1)"));
    }

    /// <summary>The same for a layer 6 "creatures you control have trample" (Garruk's
    /// Uprising).</summary>
    [Fact]
    public async Task Rule613_1d_AKeywordGrantToCreatures_ReachesTheAnimatedLand()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Garruk's Uprising", "Mutavault", "Wastes"]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.InMain(t,
            () => { before = Look.At(t, vault); return new ActivateAbilityCommand(vault.InstanceId, NonMana(vault).Id); },
            () => { after = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        KeywordsOf(before!).Should().NotContain("Trample");
        after!.Types.Should().Contain("Creature");
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            KeywordsOf(after).Should().Contain("Trample", "layer 4 comes before layer 6 (CR 613.1)"));
    }

    /// <summary>A resolving "creatures you control get +2/+0" takes the set of creatures
    /// as the layers have them (CR 611.2c), so an animated land is in it.</summary>
    [Fact]
    public async Task Rule611_2c_APumpOfCreaturesYouControl_IncludesAnAnimatedLand()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Goblin Surprise"], Battlefield: ["Mutavault", "Mountain", "Wastes", "Wastes", "Wastes"]),
            new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        t.ModeAnswer = 0;
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(vault.InstanceId, NonMana(vault).Id),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Goblin Surprise")),
            () => { after = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        after!.Types.Should().Contain("Creature");
        (after.Power, after.Toughness).Should().Be((4, 2), "the animated land was a creature when the spell resolved (CR 611.2c)");
    }

    // ---- Family 2: an ability-removing effect before an effect that reads abilities ----

    /// <summary>Lord of Atlantis is older than Merfolk Trickster's removal, but its
    /// layer 6 grant depends on the removal (applying it takes away the Lord's effect,
    /// CR 613.8a(b)), so the removal applies first and the Lord's effect never starts:
    /// no islandwalk and no +1/+1. The clocks are pinned so the Lord's stamp is the
    /// older one: timestamp order alone would apply the grant first and keep it, so
    /// only the dependency gives this answer.</summary>
    [Fact]
    public async Task Rule613_8a_ALordThatLosesItsAbilities_NeverStartsItsEffect()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Lord of Atlantis", "Floodpits Drowner"]), BobWithTrickster);
        GameStampsAreLarger(t);
        var lord = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Lord of Atlantis");
        var drowner = t.In(t.Alice, ZoneType.Battlefield, "Floodpits Drowner");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { before = Look.At(t, drowner); return null; },
                () => { after = Look.At(t, drowner); return null; }),
            BobTricksters(t, () => lord, () => before is not null));

        t.Problems.Should().BeEmpty();
        KeywordsOf(before!).Should().Contain("Islandwalk");
        (before!.Power, before.Toughness).Should().Be((3, 2));
        lord.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Lord");
        KeywordsOf(after!).Should().BeEquivalentTo(["Flash", "Vigilance"], "only the Drowner's own abilities (CR 613.8a)");
        (after!.Power, after.Toughness).Should().Be((2, 1));
    }

    /// <summary>Empyrean Eagle ("creatures you control with flying get +1/+1") reads
    /// flying after layer 6: an Ornithopter that loses all abilities gets nothing.</summary>
    [Fact]
    public async Task Rule613_1f_ACreatureThatLosesFlying_LosesTheBonusForFlyers()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Empyrean Eagle", "Ornithopter"]), BobWithTrickster);
        var thopter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { before = Look.At(t, thopter); return null; },
                () => { after = Look.At(t, thopter); return null; }),
            BobTricksters(t, () => thopter, () => before is not null));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((1, 3));
        thopter.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Ornithopter");
        KeywordsOf(after!).Should().NotContain("Flying");
        (after!.Power, after.Toughness).Should().Be((0, 2), "layer 6 comes before 7c (CR 613.1)");
    }

    /// <summary>The adding side of the same family: Inkmoth Nexus gets flying from its
    /// animation (layer 6), so the Eagle gives it +1/+1.</summary>
    [Fact]
    public async Task Rule613_1f_ACreatureThatGainsFlying_GetsTheBonusForFlyers()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Empyrean Eagle", "Inkmoth Nexus", "Wastes"]), new Seat());
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(inkmoth.InstanceId, NonMana(inkmoth).Id),
            () => { after = Look.At(t, inkmoth); return null; }));

        t.Problems.Should().BeEmpty();
        KeywordsOf(after!).Should().Contain("Flying");
        (after!.Power, after.Toughness).Should().Be((2, 2), "layer 6 comes before 7c (CR 613.1)");
    }

    // ---- Family 3: a control-changing effect before "you control" ----

    /// <summary>Alice takes Bob's Anthem of Champions with Zealous Conscripts: layer 2
    /// is first, so "creatures you control" is now Alice's creatures.</summary>
    [Fact]
    public async Task Rule613_1b_AStolenAnthem_BoostsItsNewControllersCreatures()
    {
        var (t, mine, theirs) = Conscripts("Anthem of Champions");
        CardSnapshotDto? a0 = null, b0 = null, a1 = null, b1 = null;
        await t.RunAsync(Look.InMain(t,
            () => { a0 = Look.At(t, mine); b0 = Look.At(t, theirs); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts")); },
            () => { a1 = Look.At(t, mine); b1 = Look.At(t, theirs); return null; }));

        t.Problems.Should().BeEmpty();
        (a0!.Power, b0!.Power).Should().Be((2, 3));
        (a1!.Power, a1.Toughness).Should().Be((3, 3), "Alice controls the Anthem (CR 613.1b)");
        (b1!.Power, b1.Toughness).Should().Be((2, 2));
    }

    /// <summary>The same into layer 6: Garruk's Uprising's trample moves with it.</summary>
    [Fact]
    public async Task Rule613_1b_AStolenKeywordGrant_MovesToItsNewControllersCreatures()
    {
        var (t, mine, theirs) = Conscripts("Garruk's Uprising");
        CardSnapshotDto? a1 = null, b1 = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts")),
            () => { a1 = Look.At(t, mine); b1 = Look.At(t, theirs); return null; }));

        t.Problems.Should().BeEmpty();
        KeywordsOf(b1!).Should().NotContain("Trample");
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            KeywordsOf(a1!).Should().Contain("Trample", "Alice controls the Uprising (CR 613.1b)"));
    }

    /// <summary>The same into layer 4: Alice takes Bob's Dryad of the Ilysian Grove, so
    /// her Mutavault is every basic land type and Bob's is none.</summary>
    [Fact]
    public async Task Rule613_1b_AStolenDryad_ChangesItsNewControllersLands()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts"], Battlefield: ["Mutavault", .. Look.Of("Mountain", 5)]),
            new Seat(Battlefield: ["Dryad of the Ilysian Grove", "Mutavault"]));
        var mine = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var theirs = t.In(t.Bob, ZoneType.Battlefield, "Mutavault");
        var dryad = t.In(t.Bob, ZoneType.Battlefield, "Dryad of the Ilysian Grove");
        t.PreferTargets.Add(dryad.InstanceId);
        CardSnapshotDto? a1 = null, b1 = null;
        Guid? controller = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts")),
            () =>
            {
                a1 = Look.At(t, mine);
                b1 = Look.At(t, theirs);
                controller = t.Facade.ContinuousEffects.EffectiveController((Permanent)dryad).Id;
                return null;
            }));

        t.Problems.Should().BeEmpty();
        controller.Should().Be(t.Alice.Id);
        (b1!.Subtypes ?? []).Should().BeEmpty();
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            a1!.Subtypes.Should().Contain(["Plains", "Island", "Swamp", "Mountain", "Forest"], "layer 2 comes before 4 (CR 613.1b)"));
    }

    private static (LiveTable, ICard Mine, ICard Theirs) Conscripts(string stolen)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts"], Battlefield: ["Grizzly Bears", .. Look.Of("Mountain", 5)]),
            new Seat(Battlefield: [stolen, "Grizzly Bears"]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, stolen).InstanceId);
        return (t, t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears"), t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears"));
    }
}
