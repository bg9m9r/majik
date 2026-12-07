using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 matrix rows 3, 4, 10 and 18 — layer 6 (ability-adding and -removing
/// effects, CR 613.1f) and what it does to effects in other layers: Dress Down
/// ("Creatures lose all abilities") against a lord, a CDA, Death's Shadow and
/// counters; timestamp order inside layer 6 for an animated land (CR 613.7);
/// effects already created by an ability whose source then loses its abilities
/// (CR 613.6, 611.2); granted triggered abilities, Equipment keywords and
/// Agatha's Soul Cauldron grants.
/// </summary>
[Trait("Category", "LayerMatrix")]
public sealed class Cr613AbilityLayerInAGameTests
{
    private static IEnumerable<string> Keywords(CardSnapshotDto d) => (d.Keywords ?? []).Concat(d.UnprovenKeywords ?? []);

    // ---- Row 3: Dress Down + a lord, Tarmogoyf, Death's Shadow, counters (CR 613.1f, 613.4, 604.3) ----

    /// <summary>The lord loses "other Merfolk get +1/+1 and have islandwalk" in
    /// layer 6, so it makes no layer 6 or 7c effect; the Merfolk loses vigilance too.</summary>
    [Fact]
    public async Task Rule613_1f_DressDown_ALordLosesItsAnthem_AndTheMerfolkLosesItsKeywords()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down"], Battlefield: ["Lord of Atlantis", "Sentinel of the Nameless City", "Island", "Island"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var sentinel = t.In(t.Alice, ZoneType.Battlefield, "Sentinel of the Nameless City");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.InMain(t,
            () => { before = Look.At(t, sentinel); return LiveTable.Cast(dress); },
            () => { after = Look.At(t, sentinel); return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((4, 5), "Lord of Atlantis gives +1/+1");
        Keywords(before).Should().Contain("Islandwalk");
        // Today Dress Down does nothing in a real game (#3773).
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () =>
        {
            (after!.Power, after.Toughness).Should().Be((3, 4), "the lord's ability is gone, so is its bonus (CR 613.1f)");
            Keywords(after).Should().BeEmpty();
        });
    }

    /// <summary>Tarmogoyf's P/T is a characteristic-defining ability (CR 604.3); losing
    /// it in layer 6 leaves nothing for layer 7a, so it is its printed */1+*: 0/1.</summary>
    [Fact]
    public async Task Rule604_3_DressDown_TarmogoyfLosesItsCda_AndIs0x1()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down"], Battlefield: ["Tarmogoyf", "Island", "Island"], Graveyard: ["Lightning Bolt", "Mountain"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var goyf = t.In(t.Alice, ZoneType.Battlefield, "Tarmogoyf");
        CardSnapshotDto? before = null, after = null;
        var goyfZone = ZoneType.Library;
        await t.RunAsync(Look.InMain(t,
            () => { before = Look.At(t, goyf); return LiveTable.Cast(dress); },
            () => { goyfZone = goyf.Zone; if (goyfZone == ZoneType.Battlefield) after = Look.At(t, goyf); return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((2, 3), "instant and land in the graveyard");
        goyfZone.Should().Be(ZoneType.Battlefield, "a 0/1 survives");
        after.Should().NotBeNull();
        // Today Dress Down does nothing in a real game (#3773): Tarmogoyf keeps its CDA and is 2/3.
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () =>
            (after!.Power, after.Toughness).Should().Be((0, 1), "the CDA is lost in layer 6, so nothing sets 7a (CR 604.3, 613.1f)"));
    }

    /// <summary>Death's Shadow's "gets -X/-X" is a static ability (layer 7c), not a
    /// CDA; under Dress Down it is lost and the Shadow is a 13/13.</summary>
    [Fact]
    public async Task Rule613_1f_DeathsShadowCastUnderDressDown_IsA13x13()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down", "Death's Shadow"], Battlefield: ["Ornithopter", "Island", "Island", "Swamp"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var shadow = t.In(t.Alice, ZoneType.Hand, "Death's Shadow");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        CardSnapshotDto? after = null, control = null;
        var zone = ZoneType.Library;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(dress),
            () => LiveTable.Cast(shadow),
            () => { zone = shadow.Zone; control = Look.At(t, thopter); if (zone == ZoneType.Battlefield) after = Look.At(t, shadow); return null; }));

        t.Problems.Should().BeEmpty();
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () => Keywords(control!).Should().NotContain("Flying"));
        // The Shadow's -X/-X runs in a real game (#4476), so while Dress Down does nothing (#3773)
        // the Shadow dies at 20 life. (Losing all abilities from Merfolk Trickster is proved in
        // OwnPowerToughnessLayersInAGameTests.)
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () =>
        {
            zone.Should().Be(ZoneType.Battlefield, "with no -X/-X it does not die at 20 life");
            (after!.Power, after.Toughness).Should().Be((13, 13));
        });
    }

    /// <summary>+1/+1 counters are not abilities: under Dress Down they still apply in 7c (CR 613.4c).</summary>
    [Fact]
    public async Task Rule613_4c_DressDown_CountersStillApply()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thalia's Lieutenant", "Dress Down"], Battlefield: ["Champion of the Parish", "Ornithopter", "Plains", "Plains", "Island", "Island"]),
            new Seat());
        var lieutenant = t.In(t.Alice, ZoneType.Hand, "Thalia's Lieutenant");
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var champion = t.In(t.Alice, ZoneType.Battlefield, "Champion of the Parish");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        CardSnapshotDto? before = null, after = null, control = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(lieutenant),
            () => { before = Look.At(t, champion); return LiveTable.Cast(dress); },
            () => { after = Look.At(t, champion); control = Look.At(t, thopter); return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((3, 3), "two +1/+1 counters");
        (after!.Power, after.Toughness).Should().Be((3, 3), "counters are not abilities");
        // The 3/3 proves little while Dress Down does nothing (#3773); the control shows when it works.
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () => Keywords(control!).Should().NotContain("Flying"));
    }

    // ---- Row 4 (nearest equivalent of Humility + Opalescence): timestamp order in layer 6 (CR 613.7) ----

    /// <summary>Humility and Opalescence are not in the engine; the nearest
    /// timestamp-dependent pair is an animated land and Dress Down (Dress Down
    /// ruling). Inkmoth Nexus animated first: Dress Down is later in layer 6 and
    /// removes the flying and infect the animation gave it. This also tests the
    /// review's claim that an animated permanent is outside the "stripped" set.</summary>
    [Fact]
    public async Task Rule613_7_InkmothAnimatedBeforeDressDown_LosesFlyingAndInfect()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down"], Battlefield: ["Inkmoth Nexus", "Wastes", "Island", "Island"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        var animate = inkmoth.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(inkmoth.InstanceId, animate.Id),
            () => { before = Look.At(t, inkmoth); return LiveTable.Cast(dress); },
            () => { after = Look.At(t, inkmoth); return null; }));

        t.Problems.Should().BeEmpty();
        Keywords(before!).Should().Contain(["Flying", "Infect"]);
        after!.Types.Should().Contain("Creature");
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () =>
            Keywords(after).Should().BeEmpty("Dress Down has the later timestamp in layer 6 (CR 613.7)"));
    }

    /// <summary>Inkmoth animated after Dress Down keeps what the animation grants
    /// (Dress Down ruling: "it will still gain any abilities given to it by the
    /// effect that animated it").</summary>
    [Fact]
    public async Task Rule613_7_InkmothAnimatedAfterDressDown_KeepsFlyingAndInfect()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down"], Battlefield: ["Inkmoth Nexus", "Ornithopter", "Wastes", "Island", "Island"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var animate = inkmoth.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? after = null, control = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(dress),
            () => new ActivateAbilityCommand(inkmoth.InstanceId, animate.Id),
            () => { after = Look.At(t, inkmoth); control = Look.At(t, thopter); return null; }));

        t.Problems.Should().BeEmpty();
        // The keywords below prove little while Dress Down does nothing (#3773); the control shows when it works.
        ExpectedFailure.Because(LayerIssues.DressDownDoesNothing, () => Keywords(control!).Should().NotContain("Flying"));
        after!.Types.Should().Contain("Creature");
        (after.Power, after.Toughness).Should().Be((1, 1));
        Keywords(after).Should().Contain(["Flying", "Infect"], "the animation is later than Dress Down (CR 613.7)");
    }

    // ---- Review claims (section 2.3 item 4): an ability removed in layer 6 vs effects it already made ----
    // Dress Down does nothing in a real game (#3773) and Oko is not in the Modern pool, so these use
    // Bob's Merfolk Trickster (flash; "it loses all abilities until end of turn"), which registers the
    // engine's LoseAllAbilitiesEffect, the effect the "stripped set" is built from.

    /// <summary>Bob flashes in Merfolk Trickster targeting <paramref name="target"/> once
    /// <paramref name="ready"/> holds, in Alice's main phase with an empty stack.</summary>
    private static Func<Majik.Core.Api.Dtos.PromptDto, GameCommand?> BobTricksters(LiveTable t, Func<ICard> target, Func<bool> ready)
    {
        var sent = false;
        return p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p) || !ready()) return null;
            sent = true;
            t.TargetOrder.Enqueue(target().InstanceId);
            return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Merfolk Trickster"));
        };
    }

    private static readonly Seat BobWithTrickster = new(Hand: ["Merfolk Trickster"], Battlefield: ["Grizzly Bears", "Island", "Island"]);

    /// <summary>Claim 1, layer 2. Zealous Conscripts' trigger resolved and made a
    /// control effect. Merfolk Trickster then makes the Conscripts lose all
    /// abilities; that does not end an effect a resolved ability created (CR 611.2a,
    /// 613.6), so Alice keeps Bob's Bears until end of turn.</summary>
    [Fact]
    public async Task Rule613_6_ControlFromAResolvedTrigger_OutlastsItsSourceLosingItsAbilities()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts"], Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain"]),
            BobWithTrickster);
        var conscripts = t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts");
        var bears = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.TargetOrder.Enqueue(bears.InstanceId);
        Guid? before = null, after = null;
        await t.RunAsync(
            Look.InMain(t,
                () => LiveTable.Cast(conscripts),
                () => { before = t.Facade.ContinuousEffects.EffectiveController(bears).Id; return null; },
                () => { after = t.Facade.ContinuousEffects.EffectiveController(bears).Id; return null; }),
            BobTricksters(t, () => conscripts, () => conscripts.Zone == ZoneType.Battlefield && before is not null));

        t.Problems.Should().BeEmpty();
        before.Should().Be(t.Alice.Id, "the Conscripts' trigger took the Bears");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Merfolk Trickster", "Bob flashed in the Trickster");
        ((Permanent)conscripts).IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Conscripts");
        // The control effect has no Source, so the stripped-set special case cannot drop it.
        after.Should().Be(t.Alice.Id, "an effect from a resolved ability is independent of its source (CR 611.2a, 613.6)");
    }

    /// <summary>Claim 1, layer 1. A token Kiki-Jiki made is a copy. Merfolk Trickster
    /// then makes Kiki-Jiki lose all abilities; the copy effect stays (CR 613.6, 707.2).</summary>
    [Fact]
    public async Task Rule613_6_KikiJikisTokenStaysACopy_WhenKikiLosesItsAbilities()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Kiki-Jiki, Mirror Breaker", "Memnite"]), BobWithTrickster);
        var kiki = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Kiki-Jiki, Mirror Breaker");
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var copy = kiki.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        t.TargetOrder.Enqueue(memnite.InstanceId);
        ICard? token = null;
        CardSnapshotDto? before = null, after = null;
        ICard? Token() => t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Memnite" && c.InstanceId != memnite.InstanceId);
        await t.RunAsync(
            Look.InMain(t,
                () => new ActivateAbilityCommand(kiki.InstanceId, copy.Id),
                () => { token = Token(); if (token is not null) before = Look.At(t, token); return null; },
                () => { if (token is { Zone: ZoneType.Battlefield }) after = Look.At(t, token); return null; }),
            BobTricksters(t, () => kiki, () => before is not null));

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull("Kiki-Jiki made a token copy of Memnite");
        (before!.Power, before.Toughness).Should().Be((1, 1));
        kiki.IsTapped.Should().BeTrue();
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Merfolk Trickster", "Bob flashed in the Trickster");
        after.Should().NotBeNull("the token is still on the battlefield");
        after!.Name.Should().Be("Memnite");
        (after.Power, after.Toughness).Should().Be((1, 1), "the copy effect is layer 1 and does not depend on Kiki's abilities");
    }

    /// <summary>Claim 2. Animated Inkmoth Nexus is an artifact creature but not a C#
    /// <c>Creature</c>. Merfolk Trickster makes it lose all abilities: no flying, no infect.</summary>
    [Fact]
    public async Task Rule613_1f_AnAnimatedLandThatLosesAllAbilities_HasNoFlyingOrInfect()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Inkmoth Nexus", "Wastes"]), BobWithTrickster);
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        var animate = inkmoth.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? animated = null, after = null;
        await t.RunAsync(
            Look.InMain(t,
                () => new ActivateAbilityCommand(inkmoth.InstanceId, animate.Id),
                () => { animated = Look.At(t, inkmoth); return null; },
                () => { after = Look.At(t, inkmoth); return null; }),
            BobTricksters(t, () => inkmoth, () => animated is not null));

        t.Problems.Should().BeEmpty();
        Keywords(animated!).Should().Contain(["Flying", "Infect"]);
        inkmoth.IsTapped.Should().BeTrue("the Trickster's trigger resolved on Inkmoth");
        after!.Types.Should().Contain("Creature");
        ExpectedFailure.Because(LayerIssues.StrippedSetIsCreatureClassOnly, () =>
            Keywords(after).Should().BeEmpty("the Trickster's layer 6 effect is later than the animation's grants (CR 613.7)"));
    }

    // ---- Row 10: granted abilities (CR 613.1f, 113.6) ----

    /// <summary>Kataki grants every artifact an upkeep trigger. With no mana to pay,
    /// Alice's Witch's Oven is sacrificed at her upkeep.</summary>
    [Fact]
    public async Task Rule613_1f_KatakisGrantedUpkeepTrigger_Fires()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Kataki, War's Wage", "Witch's Oven"]), new Seat());
        var oven = t.In(t.Alice, ZoneType.Battlefield, "Witch's Oven");
        await t.RunAsync(_ => null, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        t.BobHadATurn.Should().BeTrue("the game reached Alice's next upkeep");
        ExpectedFailure.Because(LayerIssues.GrantedTriggersNeverFire, () =>
            oven.Zone.Should().Be(ZoneType.Graveyard, "the granted trigger asked for {1} Alice could not pay"));
    }

    /// <summary>Shadowspear's "equipped creature gets +1/+1 and has trample and lifelink".</summary>
    [Fact]
    public async Task Rule613_1f_EquipmentGrantsItsKeywords()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Shadowspear", "Grizzly Bears", "Wastes", "Wastes"]), new Seat());
        var spear = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Shadowspear");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var equip = spear.Abilities.OfType<EquipActivatedAbility>().First();
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(spear.InstanceId, equip.Id),
            () => { after = Look.At(t, bears); return null; }));

        t.Problems.Should().BeEmpty();
        (after!.Power, after.Toughness).Should().Be((3, 3));
        Keywords(after).Should().Contain(["Trample", "Lifelink"]);
    }

    // ---- Row 18: Agatha's Soul Cauldron grant, then removal of the source (CR 613.1f, 607.2a) ----

    [Fact]
    public async Task Rule613_1f_SoulCauldronGrant_EndsWhenTheCauldronIsDestroyed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ancient Grudge"], Battlefield: ["Agatha's Soul Cauldron", "Grizzly Bears", "Mountain", "Mountain"],
                Graveyard: ["Steel Overseer"]),
            new Seat());
        var cauldron = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var overseer = t.In(t.Alice, ZoneType.Graveyard, "Steel Overseer");
        var grudge = t.In(t.Alice, ZoneType.Hand, "Ancient Grudge");
        var exile = cauldron.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        t.PreferTargets.AddRange([overseer.InstanceId, bears.InstanceId, cauldron.InstanceId]);
        CardSnapshotDto? granted = null, afterRemoval = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(cauldron.InstanceId, exile.Id),
            () => { granted = Look.At(t, bears); return LiveTable.Cast(grudge); },
            () => { afterRemoval = Look.At(t, bears); return null; }));

        t.Problems.Should().BeEmpty();
        overseer.Zone.Should().Be(ZoneType.Exile);
        granted!.Counters.Should().ContainKey("+1/+1");
        granted.Abilities.Should().Contain(a => a.GrantedFromCardName == "Steel Overseer");
        cauldron.Zone.Should().Be(ZoneType.Graveyard);
        afterRemoval!.Abilities.Should().NotContain(a => a.GrantedFromCardName == "Steel Overseer");
    }
}
