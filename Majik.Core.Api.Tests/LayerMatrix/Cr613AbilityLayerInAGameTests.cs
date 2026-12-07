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
        await t.RunAsync(Look.Main(t,
            () => { before = Look.At(t, sentinel); return LiveTable.Cast(dress); },
            () => { after = Look.At(t, sentinel); return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((4, 5), "Lord of Atlantis gives +1/+1");
        Keywords(before).Should().Contain("Islandwalk");
        (after!.Power, after.Toughness).Should().Be((3, 4), "the lord's ability is gone, so is its bonus (CR 613.1f)");
        Keywords(after).Should().BeEmpty();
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
        await t.RunAsync(Look.Main(t,
            () => { before = Look.At(t, goyf); return LiveTable.Cast(dress); },
            () => { goyfZone = goyf.Zone; if (goyfZone == ZoneType.Battlefield) after = Look.At(t, goyf); return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((2, 3), "instant and land in the graveyard");
        goyfZone.Should().Be(ZoneType.Battlefield, "a 0/1 survives");
        (after!.Power, after.Toughness).Should().Be((0, 1));
    }

    /// <summary>Death's Shadow's "gets -X/-X" is a static ability (layer 7c), not a
    /// CDA; under Dress Down it is lost and the Shadow is a 13/13.</summary>
    [Fact]
    public async Task Rule613_1f_DeathsShadowCastUnderDressDown_IsA13x13()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down", "Death's Shadow"], Battlefield: ["Island", "Island", "Swamp"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var shadow = t.In(t.Alice, ZoneType.Hand, "Death's Shadow");
        CardSnapshotDto? after = null;
        var zone = ZoneType.Library;
        await t.RunAsync(Look.Main(t,
            () => LiveTable.Cast(dress),
            () => LiveTable.Cast(shadow),
            () => { zone = shadow.Zone; if (zone == ZoneType.Battlefield) after = Look.At(t, shadow); return null; }));

        t.Problems.Should().BeEmpty();
        zone.Should().Be(ZoneType.Battlefield, "with no -X/-X it does not die at 20 life");
        (after!.Power, after.Toughness).Should().Be((13, 13));
    }

    /// <summary>+1/+1 counters are not abilities: under Dress Down they still apply in 7c (CR 613.4c).</summary>
    [Fact]
    public async Task Rule613_4c_DressDown_CountersStillApply()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thalia's Lieutenant", "Dress Down"], Battlefield: ["Champion of the Parish", "Plains", "Plains", "Island", "Island"]),
            new Seat());
        var lieutenant = t.In(t.Alice, ZoneType.Hand, "Thalia's Lieutenant");
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var champion = t.In(t.Alice, ZoneType.Battlefield, "Champion of the Parish");
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.Main(t,
            () => LiveTable.Cast(lieutenant),
            () => { before = Look.At(t, champion); return LiveTable.Cast(dress); },
            () => { after = Look.At(t, champion); return null; }));

        t.Problems.Should().BeEmpty();
        (before!.Power, before.Toughness).Should().Be((3, 3), "two +1/+1 counters");
        (after!.Power, after.Toughness).Should().Be((3, 3), "counters are not abilities");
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
        await t.RunAsync(Look.Main(t,
            () => new ActivateAbilityCommand(inkmoth.InstanceId, animate.Id),
            () => { before = Look.At(t, inkmoth); return LiveTable.Cast(dress); },
            () => { after = Look.At(t, inkmoth); return null; }));

        t.Problems.Should().BeEmpty();
        Keywords(before!).Should().Contain(["Flying", "Infect"]);
        after!.Types.Should().Contain("Creature");
        Keywords(after).Should().BeEmpty("Dress Down has the later timestamp in layer 6 (CR 613.7)");
    }

    /// <summary>Inkmoth animated after Dress Down keeps what the animation grants
    /// (Dress Down ruling: "it will still gain any abilities given to it by the
    /// effect that animated it").</summary>
    [Fact]
    public async Task Rule613_7_InkmothAnimatedAfterDressDown_KeepsFlyingAndInfect()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down"], Battlefield: ["Inkmoth Nexus", "Wastes", "Island", "Island"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        var animate = inkmoth.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.Main(t,
            () => LiveTable.Cast(dress),
            () => new ActivateAbilityCommand(inkmoth.InstanceId, animate.Id),
            () => { after = Look.At(t, inkmoth); return null; }));

        t.Problems.Should().BeEmpty();
        after!.Types.Should().Contain("Creature");
        (after.Power, after.Toughness).Should().Be((1, 1));
        Keywords(after).Should().Contain(["Flying", "Infect"], "the animation is later than Dress Down (CR 613.7)");
    }

    // ---- Review claim: an effect already made by a source that then loses its abilities stays (CR 613.6, 611.2) ----

    /// <summary>Zealous Conscripts' trigger resolved and made a layer 2 effect.
    /// Dress Down later removes the Conscripts' abilities; that does not end an
    /// effect a resolved ability created (CR 611.2a), so Alice keeps the Bears.</summary>
    [Fact]
    public async Task Rule611_2_ControlFromAResolvedTrigger_OutlastsDressDownOnItsSource()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts", "Dress Down"],
                Battlefield: ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain", "Island", "Island"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var conscripts = t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts");
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var bears = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        Guid? before = null, after = null;
        await t.RunAsync(Look.Main(t,
            () => LiveTable.Cast(conscripts),
            () => { before = t.Facade.ContinuousEffects.EffectiveController(bears).Id; return LiveTable.Cast(dress); },
            () => { after = t.Facade.ContinuousEffects.EffectiveController(bears).Id; return null; }));

        t.Problems.Should().BeEmpty();
        before.Should().Be(t.Alice.Id, "the Conscripts' trigger took the Bears");
        after.Should().Be(t.Alice.Id, "an effect from a resolved ability is independent of its source (CR 611.2a, 613.6)");
    }

    /// <summary>A token Kiki-Jiki made is a copy (layer 1). Dress Down on Kiki-Jiki
    /// afterwards does not undo the copy effect.</summary>
    [Fact]
    public async Task Rule707_2_KikiJikisTokenStaysACopy_WhenKikiLosesItsAbilities()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dress Down"], Battlefield: ["Kiki-Jiki, Mirror Breaker", "Grizzly Bears", "Island", "Island"]),
            new Seat());
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var kiki = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Kiki-Jiki, Mirror Breaker");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var copy = kiki.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        t.PreferTargets.Add(bears.InstanceId);
        ICard? token = null;
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.Main(t,
            () => new ActivateAbilityCommand(kiki.InstanceId, copy.Id),
            () =>
            {
                token = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Grizzly Bears" && c.InstanceId != bears.InstanceId);
                if (token is not null) before = Look.At(t, token);
                return LiveTable.Cast(dress);
            },
            () => { if (token is { Zone: ZoneType.Battlefield }) after = Look.At(t, token); return null; }));

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull("Kiki-Jiki made a token copy of the Bears");
        (before!.Power, before.Toughness).Should().Be((2, 2));
        after.Should().NotBeNull("the token is still on the battlefield");
        after!.Name.Should().Be("Grizzly Bears");
        (after.Power, after.Toughness).Should().Be((2, 2), "the copy effect is layer 1 and does not depend on Kiki's abilities");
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
        oven.Zone.Should().Be(ZoneType.Graveyard, "the granted trigger asked for {1} Alice could not pay");
    }

    /// <summary>Shadowspear's "equipped creature gets +1/+1 and has trample and lifelink".</summary>
    [Fact]
    public async Task Rule613_1f_EquipmentGrantsItsKeywords()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Shadowspear", "Grizzly Bears", "Wastes", "Wastes"]), new Seat());
        var spear = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Shadowspear");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var equip = spear.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility && a.TargetRequests.Count > 0);
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.Main(t,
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
        await t.RunAsync(Look.Main(t,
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
