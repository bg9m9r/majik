using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 matrix rows 1, 2, 4 and 17 — layer 4 (type-changing effects, CR 613.1d) and
/// its interactions: dependency (613.8a), timestamp order (613.7), Blood Moon's
/// "set a basic land type" (305.7), and a layer 4 effect whose ability is removed
/// in layer 6 (613.6).
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class Cr613TypeLayerInAGameTests
{
    // ---- Row 1: Blood Moon + Urborg, both timestamp orders (CR 613.8a, 305.7) ----

    /// <summary>Urborg's effect depends on Blood Moon's (applying Blood Moon removes
    /// Urborg's ability, CR 613.8a(c)), so Blood Moon applies first whatever the
    /// timestamps: Urborg is a Mountain and no land is a Swamp (Urborg ruling).</summary>
    [Fact]
    public async Task Rule613_8a_BloodMoonCastAfterUrborg_UrborgIsAMountain_AndNoLandIsASwamp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon", "Urborg, Tomb of Yawgmoth"], Battlefield: ["Plains", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var urborg = t.In(t.Alice, ZoneType.Hand, "Urborg, Tomb of Yawgmoth");
        var plains = t.In(t.Alice, ZoneType.Battlefield, "Plains");
        CardSnapshotDto? u = null, p = null, uBefore = null, pBefore = null;
        await t.RunAsync(Look.InMain(t, 
            () => new PlayLandCommand(urborg.InstanceId),
            () => { uBefore = Look.At(t, urborg); pBefore = Look.At(t, plains); return LiveTable.Cast(moon); },
            () => { u = Look.At(t, urborg); p = Look.At(t, plains); return null; }));

        t.Problems.Should().BeEmpty();
        uBefore!.Subtypes.Should().Contain("Swamp", "Urborg works before Blood Moon arrives");
        pBefore!.Subtypes.Should().Contain("Swamp");
        moon.Zone.Should().Be(ZoneType.Battlefield);
        u!.Subtypes.Should().BeEquivalentTo(["Mountain"], "Blood Moon sets Urborg's land type (CR 305.7)");
        // Today Urborg's older timestamp applies first and the Plains stays a Swamp: no dependency order.
        ExpectedFailure.Because(LayerIssues.Dependency, () =>
            p!.Subtypes.Should().BeEquivalentTo(["Plains"], "Urborg lost its ability before it applied (CR 613.8a)"));
    }

    [Fact]
    public async Task Rule613_8a_UrborgPlayedAfterBloodMoon_UrborgIsAMountain_AndNoLandIsASwamp()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon", "Urborg, Tomb of Yawgmoth"], Battlefield: ["Plains", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var urborg = t.In(t.Alice, ZoneType.Hand, "Urborg, Tomb of Yawgmoth");
        var plains = t.In(t.Alice, ZoneType.Battlefield, "Plains");
        CardSnapshotDto? u = null, p = null;
        await t.RunAsync(Look.InMain(t, 
            () => LiveTable.Cast(moon),
            () => new PlayLandCommand(urborg.InstanceId),
            () => { u = Look.At(t, urborg); p = Look.At(t, plains); return null; }));

        t.Problems.Should().BeEmpty();
        urborg.Zone.Should().Be(ZoneType.Battlefield);
        // Today Urborg (newer) still applies after Blood Moon: Urborg is a Mountain Swamp and the Plains a Swamp.
        ExpectedFailure.Because(LayerIssues.Dependency, () =>
        {
            u!.Subtypes.Should().BeEquivalentTo(["Mountain"]);
            p!.Subtypes.Should().BeEquivalentTo(["Plains"], "Urborg has no ability under Blood Moon, whatever the order");
        });
    }

    /// <summary>A nonbasic land with basic land types of its own loses them for
    /// Mountain (CR 305.7). The shadow baseline's keyword row (#5019) is seen here.</summary>
    [Fact]
    public async Task Rule305_7_KetriaTriomeUnderBloodMoon_IsOnlyAMountain()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon"], Battlefield: ["Ketria Triome", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var triome = t.In(t.Alice, ZoneType.Battlefield, "Ketria Triome");
        CardSnapshotDto? seen = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(moon),
            () => { seen = Look.At(t, triome); return null; }));

        t.Problems.Should().BeEmpty();
        moon.Zone.Should().Be(ZoneType.Battlefield);
        seen!.Subtypes.Should().BeEquivalentTo(["Mountain"]);
    }

    // ---- Row 2: Dryad Arbor and a manland under Blood Moon (CR 305.7, 613.1d, 611.2c) ----

    /// <summary>Blood Moon replaces Dryad Arbor's land type only: it stays a green
    /// 1/1 Dryad creature (Dryad Arbor ruling, CR 305.7).</summary>
    [Fact]
    public async Task Rule305_7_DryadArborUnderBloodMoon_IsAGreenMountainDryadCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon"], Battlefield: ["Dryad Arbor", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var arbor = t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        CardSnapshotDto? a = null;
        await t.RunAsync(Look.InMain(t, () => LiveTable.Cast(moon), () => { a = Look.At(t, arbor); return null; }));

        t.Problems.Should().BeEmpty();
        arbor.Zone.Should().Be(ZoneType.Battlefield);
        a!.Types.Should().BeEquivalentTo(["Land", "Creature"]);
        a.Colors.Should().BeEquivalentTo(["Green"]);
        (a.Power, a.Toughness).Should().Be((1, 1));
        a.Subtypes.Should().BeEquivalentTo(["Mountain", "Dryad"]);
    }

    /// <summary>Mutavault animated by its resolved ability, then Blood Moon: the
    /// animation is not an ability of Mutavault's rules text, so Blood Moon does not
    /// end it (CR 305.7, 611.2c). Mutavault is a 2/2 Mountain creature until end of turn.</summary>
    [Fact]
    public async Task Rule305_7_MutavaultAnimatedThenBloodMoon_StaysA2x2CreatureThatIsAMountain()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Blood Moon"], Battlefield: ["Mutavault", "Mountain", "Mountain", "Mountain", "Wastes"]),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var animate = vault.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? during = null, after = null;
        await t.RunAsync(Look.InMain(t, 
            () => new ActivateAbilityCommand(vault.InstanceId, animate.Id),
            () => { during = Look.At(t, vault); return LiveTable.Cast(moon); },
            () => { after = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        during!.Types.Should().Contain("Creature");
        moon.Zone.Should().Be(ZoneType.Battlefield);
        after!.Types.Should().BeEquivalentTo(["Land", "Creature"]);
        after.Subtypes.Should().Contain("Mountain");
        (after.Power, after.Toughness).Should().Be((2, 2));
    }

    // ---- Row 4 (nearest equivalent): an ability removed in layer 6 keeps its layer 4 effect (CR 613.6) ----

    /// <summary>Humility and Opalescence are not in the engine; the nearest
    /// implemented pair for "an ability removed in layer 6 has already applied in
    /// layer 4" is Magus of the Moon + Dress Down. Magus ruling: "If Magus of the
    /// Moon loses its abilities, it continues to turn nonbasic lands into Mountains"
    /// (CR 613.6), whichever arrived first.</summary>
    // Refused while a game builds Magus of the Moon with less than its factory gives (#4789, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_6_DressDownAfterMagusOfTheMoon_NonbasicLandsAreStillMountains() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Magus of the Moon", Rule613_6_DressDownAfterMagusOfTheMoon_NonbasicLandsAreStillMountains_WhenCast);

    private async Task Rule613_6_DressDownAfterMagusOfTheMoon_NonbasicLandsAreStillMountains_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Magus of the Moon", "Dress Down"],
                Battlefield: ["Mutavault", "Mountain", "Mountain", "Mountain", "Island", "Island"]),
            new Seat());
        var magus = t.In(t.Alice, ZoneType.Hand, "Magus of the Moon");
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? underMagus = null, underBoth = null;
        var dressZone = ZoneType.Library;
        await t.RunAsync(Look.InMain(t, 
            () => LiveTable.Cast(magus),
            () => { underMagus = Look.At(t, vault); return LiveTable.Cast(dress); },
            () => { underBoth = Look.At(t, vault); dressZone = dress.Zone; return null; }));

        t.Problems.Should().BeEmpty();
        dressZone.Should().Be(ZoneType.Battlefield, "read before Dress Down's end-step sacrifice");
        // Today the deck-built Magus wires no effect at all (#3654), so neither read is a Mountain.
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
        {
            underMagus!.Subtypes.Should().BeEquivalentTo(["Mountain"]);
            underBoth!.Subtypes.Should().BeEquivalentTo(["Mountain"], "layer 4 applied before layer 6 removed Magus's ability (CR 613.6)");
        });
    }

    // Refused while a game builds Magus of the Moon with less than its factory gives (#4789, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_6_MagusOfTheMoonAfterDressDown_NonbasicLandsAreStillMountains() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Magus of the Moon", Rule613_6_MagusOfTheMoonAfterDressDown_NonbasicLandsAreStillMountains_WhenCast);

    private async Task Rule613_6_MagusOfTheMoonAfterDressDown_NonbasicLandsAreStillMountains_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Magus of the Moon", "Dress Down"],
                Battlefield: ["Mutavault", "Mountain", "Mountain", "Mountain", "Island", "Island"]),
            new Seat());
        var magus = t.In(t.Alice, ZoneType.Hand, "Magus of the Moon");
        var dress = t.In(t.Alice, ZoneType.Hand, "Dress Down");
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? underBoth = null;
        await t.RunAsync(Look.InMain(t, 
            () => LiveTable.Cast(dress),
            () => LiveTable.Cast(magus),
            () => { underBoth = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        magus.Zone.Should().Be(ZoneType.Battlefield);
        underBoth.Should().NotBeNull("the read step ran");
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            underBoth!.Subtypes.Should().BeEquivalentTo(["Mountain"], "CR 613.6: subtype effects apply before ability removal, in either order"));
    }

    // ---- Row 17 (nearest equivalent): two layer 4 effects in timestamp order (CR 613.7) ----

    /// <summary>Encroaching Mycosynth and Mycosynth Lattice are not in the engine.
    /// The nearest implemented layer 4 pair is Leyline of the Guildpact ("lands you
    /// control are every basic land type in addition") with Blood Moon. Neither
    /// depends on the other (Leyline is not a land), so timestamp order decides
    /// (CR 613.7): Blood Moon later overwrites the land types Leyline added.</summary>
    // Refused while a game builds Leyline of the Guildpact with less than its factory gives (#4788, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_7_BloodMoonAfterLeyline_ANonbasicLandIsOnlyAMountain() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Leyline of the Guildpact", Rule613_7_BloodMoonAfterLeyline_ANonbasicLandIsOnlyAMountain_WhenCast);

    private async Task Rule613_7_BloodMoonAfterLeyline_ANonbasicLandIsOnlyAMountain_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Leyline of the Guildpact", "Blood Moon"],
                Battlefield: ["Mutavault", "Forest", "Forest", "Forest", "Forest", "Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        t.YesNoAnswer = false; // the Leyline is cast, not begun with (CR 103.6)
        var leyline = t.In(t.Alice, ZoneType.Hand, "Leyline of the Guildpact");
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? underLeyline = null, underBoth = null;
        await t.RunAsync(Look.InMain(t, 
            () => LiveTable.Cast(leyline),
            () => { underLeyline = Look.At(t, vault); return LiveTable.Cast(moon); },
            () => { underBoth = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        underBoth!.Subtypes.Should().BeEquivalentTo(["Mountain"], "Blood Moon has the later timestamp (CR 613.7)");
        underLeyline!.Subtypes.Should().Contain(["Plains", "Island", "Swamp", "Mountain", "Forest"]);
    }

    // ---- a permanent that is no creature has no creature types (CR 205.3d, 613.1d; #5164) ----

    /// <summary>Enduring Tenacity returns as an enchantment only: not a Snake Glimmer.</summary>
    [Fact]
    public async Task Rule205_3d_AReturnedEnduringCreature_HasNoCreatureTypes()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Enduring Tenacity", "Mountain"]),
            new Seat());
        var tenacity = t.In(t.Alice, ZoneType.Battlefield, "Enduring Tenacity");
        t.PreferTargets.Add(tenacity.InstanceId);
        CardSnapshotDto? before = null, after = null;
        await t.RunAsync(Look.InMain(t,
            () => { before = Look.At(t, tenacity); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt")); },
            () => { after = Look.At(t, tenacity); return null; }));

        t.Problems.Should().BeEmpty();
        before!.Subtypes.Should().BeEquivalentTo(["Snake", "Glimmer"]);
        tenacity.Zone.Should().Be(ZoneType.Battlefield, "it returned");
        after!.Types.Should().BeEquivalentTo(["Enchantment"]);
        after.Subtypes.Should().BeEmpty("only a creature has creature types (CR 205.3d)");
    }

    /// <summary>A God below its devotion is neither a creature nor a God; the
    /// permanent that reaches the devotion makes it both (CR 700.5).</summary>
    [Theory]
    [InlineData("Heliod, Sun-Crowned", "Savannah Lions", 3, "Plains")]
    [InlineData("Klothys, God of Destiny", "Burning-Tree Emissary", 2, "Mountain")]
    public async Task Rule205_3d_AGodBelowItsDevotion_HasNeitherTheCreatureTypeNorGod(
        string god, string symbols, int already, string land)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [symbols], Battlefield: [god, land, land, .. Enumerable.Repeat(symbols, already)]),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Battlefield, god);
        CardSnapshotDto? below = null, reached = null;
        await t.RunAsync(Look.InMain(t,
            () => { below = Look.At(t, card); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, symbols)); },
            () => { reached = Look.At(t, card); return null; }));

        t.Problems.Should().BeEmpty();
        below!.Types.Should().BeEquivalentTo(["Enchantment"]);
        below.Subtypes.Should().BeEmpty("only a creature has creature types (CR 205.3d)");
        reached!.Types.Should().BeEquivalentTo(["Enchantment", "Creature"]);
        reached.Subtypes.Should().BeEquivalentTo(["God"]);
    }
}
