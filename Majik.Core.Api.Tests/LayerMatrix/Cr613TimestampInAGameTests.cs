using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4583 — CR 613.7, the timestamp system, one rule at a time. Each cell puts two
/// effects of one layer (or sublayer) on the board so that the order they apply
/// in changes a characteristic, then reads that characteristic.
///
/// <para>Rules with no cell, because no card in the pool can show them:</para>
/// <list type="bullet">
/// <item>613.7g (a transforming permanent gets a new timestamp). The only
/// implemented transformed face with a static ability that makes a continuous
/// effect is Wedding Festivity ("creatures you control get +1/+1"), a layer 7c
/// addition that gives the same result in either order. That the stamp is new
/// is proved on the permanent itself in the engine's <c>TimestampsInAGameTests</c>.</item>
/// <item>613.7h, i, j, k (planes, phenomena, schemes, vanguards, conspiracies,
/// stickers): no playable card is one, see
/// <see cref="Rule613_7h_to_k_ThePoolHasNoCardThoseRulesApplyTo"/>.</item>
/// </list>
/// </summary>
[Trait("Category", "LayerMatrix")]
public sealed class Cr613TimestampInAGameTests
{
    private static ActivatedAbility NonMana(Permanent p) => p.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    private static readonly string[] EveryBasicType = ["Plains", "Island", "Swamp", "Mountain", "Forest"];

    // ---- 613.7a: a static ability's effect has its object's timestamp ----

    /// <summary>Merfolk Trickster's "loses all abilities" first, Lord of Atlantis cast
    /// after it: the Lord's layer 6 grant has the Lord's later timestamp (CR 613.7a),
    /// so the Drowner loses vigilance and then gains islandwalk.</summary>
    [Fact]
    public async Task Rule613_7a_ALordCastAfterTheAbilityRemoval_GrantsItsKeywordAfterIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lord of Atlantis"], Battlefield: ["Floodpits Drowner", "Island", "Island"]),
            BoardMoves.BobWithTrickster);
        var drowner = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Floodpits Drowner");
        var lord = t.In(t.Alice, ZoneType.Hand, "Lord of Atlantis");
        CardSnapshotDto? stripped = null, after = null;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { return null; },
                () => { stripped = Look.At(t, drowner); return LiveTable.Cast(lord); },
                () => { after = Look.At(t, drowner); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => drowner, () => true));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        BoardMoves.KeywordsOf(stripped!).Should().NotContain("Vigilance", "the Trickster's effect applies");
        lord.Zone.Should().Be(ZoneType.Battlefield);
        BoardMoves.KeywordsOf(after!).Should().NotContain("Vigilance");
        BoardMoves.KeywordsOf(after!).Should().Contain("Islandwalk", "the Lord's timestamp is later than the removal (CR 613.7a)");
        (after!.Power, after.Toughness).Should().Be((3, 2));
    }

    /// <summary>The other order: the Lord is older than the removal, so the removal
    /// applies after the grant and takes islandwalk away. The +1/+1 is layer 7c and
    /// the Lord keeps its ability.</summary>
    [Fact]
    public async Task Rule613_7a_ALordOlderThanTheAbilityRemoval_GrantsItsKeywordBeforeIt()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Floodpits Drowner", "Lord of Atlantis"]), BoardMoves.BobWithTrickster);
        var drowner = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Floodpits Drowner");
        CardSnapshotDto? before = null, after = null;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { before = Look.At(t, drowner); return null; },
                () => { after = Look.At(t, drowner); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => drowner, () => before is not null));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        BoardMoves.KeywordsOf(before!).Should().Contain(["Vigilance", "Islandwalk"]);
        drowner.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Drowner");
        BoardMoves.KeywordsOf(after!).Should().NotContain("Vigilance", "the Trickster's effect applies");
        (after!.Power, after.Toughness).Should().Be((3, 2), "the Lord keeps its ability, so the 7c bonus stays");
        // The grant is in layer 7c today; once in layer 6 it is ordered by the stamp of the Lord itself (CR 613.7a).
        ExpectedFailure.Because(LayerIssues.LordKeywordsInLayer7c, () =>
            BoardMoves.KeywordsOf(after!).Should().BeEmpty("the removal has the later timestamp (CR 613.7)"));
    }

    /// <summary>CR 613.7a, second half: a static ability an effect created has the
    /// timestamp of that effect when it is later than the object's. Shifting Woodland
    /// (the older object) becomes a copy of Blood Moon after Dryad of the Ilysian
    /// Grove entered, so Blood Moon's effect is the later one: Mutavault is only a
    /// Mountain, though the Woodland itself is older than the Dryad.</summary>
    // Refused while a game builds Dryad of the Ilysian Grove with less than its factory gives (#4786, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_7a_AnAbilityGainedFromACopyEffect_HasTheCopyEffectsTimestamp() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Dryad of the Ilysian Grove", Rule613_7a_AnAbilityGainedFromACopyEffect_HasTheCopyEffectsTimestamp_WhenCast);

    private async Task Rule613_7a_AnAbilityGainedFromACopyEffect_HasTheCopyEffectsTimestamp_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dryad of the Ilysian Grove"],
                Battlefield: ["Shifting Woodland", "Mutavault", .. Look.Of("Forest", 7)],
                Graveyard: ["Blood Moon", "Lightning Bolt", "Mountain", "Memnite"]),
            new Seat());
        var woodland = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Shifting Woodland");
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var moon = t.In(t.Alice, ZoneType.Graveyard, "Blood Moon");
        t.PreferTargets.Add(moon.InstanceId);
        CardSnapshotDto? underDryad = null, after = null, copy = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Dryad of the Ilysian Grove")),
            () =>
            {
                underDryad = Look.At(t, vault);
                return new ActivateAbilityCommand(woodland.InstanceId, NonMana(woodland).Id);
            },
            () => { after = Look.At(t, vault); copy = Look.At(t, woodland); return null; }));

        t.Problems.Should().BeEmpty();
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            underDryad!.Subtypes.Should().Contain(EveryBasicType));
        copy!.Types.Should().BeEquivalentTo(["Enchantment"], "the Woodland is a copy of Blood Moon (CR 707.2)");
        ExpectedFailure.Because(LayerIssues.CopyLacksRegistrations, () =>
            after!.Subtypes.Should().BeEquivalentTo(["Mountain"], "the copy effect is later than the Dryad (CR 613.7a)"));
    }

    // ---- 613.7b: an effect of a resolved spell or ability is stamped when created ----

    /// <summary>Kindled Heroism ("+1/+0 and gains first strike") resolves, then Merfolk
    /// Trickster's trigger: the removal is the later effect, so no first strike.</summary>
    [Fact]
    public async Task Rule613_7b_AGrantResolvedBeforeTheRemoval_IsRemoved()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Kindled Heroism"], Battlefield: ["Grizzly Bears", "Mountain"]),
            BoardMoves.BobWithTrickster);
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? granted = null, after = null;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Kindled Heroism")),
                () => { granted = Look.At(t, bears); return null; },
                () => { after = Look.At(t, bears); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => bears, () => granted is not null));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        BoardMoves.KeywordsOf(granted!).Should().Contain("First strike");
        bears.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Bears");
        BoardMoves.KeywordsOf(after!).Should().BeEmpty("the removal has the later timestamp (CR 613.7b)");
        (after!.Power, after.Toughness).Should().Be((3, 2));
    }

    /// <summary>The other order: the Trickster resolves first, Kindled Heroism after, so
    /// the grant is later and stays.</summary>
    [Fact]
    public async Task Rule613_7b_AGrantResolvedAfterTheRemoval_Stays()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Kindled Heroism"], Battlefield: ["Grizzly Bears", "Mountain"]),
            BoardMoves.BobWithTrickster);
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? after = null;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { return null; },
                () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Kindled Heroism")),
                () => { after = Look.At(t, bears); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => bears, () => true));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        bears.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Bears");
        BoardMoves.KeywordsOf(after!).Should().Contain("First strike", "the grant is the later effect (CR 613.7b)");
        (after!.Power, after.Toughness).Should().Be((3, 2));
    }

    // ---- 613.7c: a counter is stamped as it is put on the object ----

    /// <summary>Guide of Souls' attack trigger puts a flying counter (a layer 6 keyword
    /// counter, CR 122.1b) on the attacker. Merfolk Trickster resolves in response, so
    /// the counter is later than the removal and the attacker flies. The attacker has
    /// vigilance of its own, which shows that the removal applied to it.</summary>
    [Fact]
    public async Task Rule613_7c_AFlyingCounterPutAfterTheAbilityRemoval_GivesFlying()
    {
        var (t, drowner) = GuideOfSoulsAttack();
        CardSnapshotDto? after = null;
        await t.RunAsync(
            GuideOfSoulsEnergy(t, () => after = Look.At(t, drowner)),
            BoardMoves.BobTricksters(t, () => drowner,
                () => t.Facade.CurrentPhase == StepStateType.DeclareAttackers, step: StepStateType.DeclareAttackers, stackMayBeBusy: true));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Memnite").Should().Be(3, "three creatures entered for three energy");
        after.Should().NotBeNull("combat was reached");
        drowner.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Drowner");
        BoardMoves.KeywordsOf(after!).Should().NotContain("Vigilance", "the Trickster's effect applies");
        ExpectedFailure.Because(LayerIssues.GuideOfSoulsOtherText, () =>
        {
            after!.Counters.Should().ContainKey("flying");
            BoardMoves.KeywordsOf(after!).Should().Contain("Flying", "the counter's timestamp is later than the removal (CR 613.7c)");
        });
    }

    private static (LiveTable, Permanent) GuideOfSoulsAttack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Memnite", "Memnite", "Memnite"], Battlefield: ["Guide of Souls", "Floodpits Drowner"]),
            BoardMoves.BobWithTrickster);
        var drowner = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Floodpits Drowner");
        t.PreferTargets.Add(drowner.InstanceId);
        t.Attack.Add(drowner.InstanceId);
        return (t, drowner);
    }

    private static Func<PromptDto, GameCommand?> GuideOfSoulsEnergy(LiveTable t, Action inCombat)
    {
        var memnites = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Memnite").ToList();
        var main = Look.InMain(t, memnites.Select(m => (Func<GameCommand?>)(() => LiveTable.Cast(m))).ToArray());
        var read = false;
        return p =>
        {
            if (!read && t.AliceTurn && t.Facade.CurrentPhase == StepStateType.DeclareBlockers && t.StackCount == 0 && Look.Ready(t, p))
            {
                read = true;
                inCombat();
            }
            return main(p);
        };
    }

    // ---- 613.7d: an object is stamped as it enters a zone ----

    /// <summary>Harbinger of the Seas, then Blood Moon: both set the land type of
    /// nonbasic lands and neither depends on the other, so the later one wins. The
    /// hand lists Blood Moon first, so the order the cards were built in says the
    /// opposite of the order they entered in.</summary>
    // Refused while a game builds Harbinger of the Seas with less than its factory gives (#4788, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_7d_BloodMoonEnteringAfterHarbinger_MakesNonbasicLandsMountains() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Harbinger of the Seas", Rule613_7d_BloodMoonEnteringAfterHarbinger_MakesNonbasicLandsMountains_WhenCast);

    private async Task Rule613_7d_BloodMoonEnteringAfterHarbinger_MakesNonbasicLandsMountains_WhenCast()
    {
        var t = LandSetters(["Blood Moon", "Harbinger of the Seas"]);
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? first = null, both = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Harbinger of the Seas")),
            () => { first = Look.At(t, vault); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Blood Moon")); },
            () => { both = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            first!.Subtypes.Should().BeEquivalentTo(["Island"]));
        both!.Subtypes.Should().BeEquivalentTo(["Mountain"], "Blood Moon entered later (CR 613.7d)");
    }

    // Refused while a game builds Harbinger of the Seas with less than its factory gives (#4788, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_7d_HarbingerEnteringAfterBloodMoon_MakesNonbasicLandsIslands() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Harbinger of the Seas", Rule613_7d_HarbingerEnteringAfterBloodMoon_MakesNonbasicLandsIslands_WhenCast);

    private async Task Rule613_7d_HarbingerEnteringAfterBloodMoon_MakesNonbasicLandsIslands_WhenCast()
    {
        var t = LandSetters(["Harbinger of the Seas", "Blood Moon"]);
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? first = null, both = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Blood Moon")),
            () => { first = Look.At(t, vault); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Harbinger of the Seas")); },
            () => { both = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        first!.Subtypes.Should().BeEquivalentTo(["Mountain"]);
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            both!.Subtypes.Should().BeEquivalentTo(["Island"], "Harbinger entered later (CR 613.7d)"));
    }

    /// <summary>Ephemerate returns Harbinger as a new object (CR 400.7), which is
    /// stamped as it enters again: it is now later than Blood Moon.</summary>
    // Refused while a game builds Harbinger of the Seas with less than its factory gives (#4788, #4887); runs as written once it is built in full.
    [Fact]
    public Task Rule613_7d_AFlickeredHarbinger_GetsANewTimestamp() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Harbinger of the Seas", Rule613_7d_AFlickeredHarbinger_GetsANewTimestamp_WhenCast);

    private async Task Rule613_7d_AFlickeredHarbinger_GetsANewTimestamp_WhenCast()
    {
        var t = LandSetters(["Harbinger of the Seas", "Blood Moon", "Ephemerate"]);
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var harbinger = t.In(t.Alice, ZoneType.Hand, "Harbinger of the Seas");
        t.PreferTargets.Add(harbinger.InstanceId);
        CardSnapshotDto? both = null, after = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(harbinger),
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Blood Moon")),
            () => { both = Look.At(t, vault); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate")); },
            () => { after = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        both!.Subtypes.Should().BeEquivalentTo(["Mountain"]);
        harbinger.Zone.Should().Be(ZoneType.Battlefield);
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            after!.Subtypes.Should().BeEquivalentTo(["Island"], "the returned Harbinger entered after Blood Moon (CR 613.7d)"));
    }

    private static LiveTable LandSetters(string[] hand) => LiveTable.Create(
        new Seat(Hand: hand,
            Battlefield: ["Mutavault", .. Look.Of("Island", 3), .. Look.Of("Mountain", 3), "Plains"]),
        new Seat());

    // ---- 613.7e: an Equipment is stamped again each time it becomes attached ----

    /// <summary>Shadowspear is on the battlefield, older than Merfolk Trickster's
    /// removal. Equipping it afterwards gives it a new timestamp, so its trample and
    /// lifelink apply after the removal.</summary>
    [Fact]
    public async Task Rule613_7e_EquippingAfterTheAbilityRemoval_GrantsTheKeywords()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Shadowspear", "Grizzly Bears", "Wastes", "Wastes"]), BoardMoves.BobWithTrickster);
        var spear = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Shadowspear");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? after = null;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () => { return null; },
                () => new ActivateAbilityCommand(spear.InstanceId, spear.Abilities.OfType<EquipActivatedAbility>().First().Id),
                () => { after = Look.At(t, bears); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => bears, () => true));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        bears.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Bears");
        spear.AttachedTo.Should().BeSameAs(bears);
        (after!.Power, after.Toughness).Should().Be((3, 3));
        BoardMoves.KeywordsOf(after!).Should().Contain(["Trample", "Lifelink"], "attaching gave the Spear a later timestamp (CR 613.7e)");
    }

    /// <summary>The control order: equipped first, removal after, so no keywords:
    /// the Spear's effect has the stamp the Spear was given as it became attached
    /// (CR 613.7a, 613.7e), which is older than the removal.</summary>
    [Fact]
    public async Task Rule613_7e_EquippedBeforeTheAbilityRemoval_LosesTheKeywords()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Shadowspear", "Grizzly Bears", "Wastes", "Wastes"]), BoardMoves.BobWithTrickster);
        var spear = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Shadowspear");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        CardSnapshotDto? equipped = null, after = null;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () => new ActivateAbilityCommand(spear.InstanceId, spear.Abilities.OfType<EquipActivatedAbility>().First().Id),
                () => { equipped = Look.At(t, bears); return null; },
                () => { after = Look.At(t, bears); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => bears, () => equipped is not null));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        BoardMoves.KeywordsOf(equipped!).Should().Contain(["Trample", "Lifelink"]);
        bears.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Bears");
        (after!.Power, after.Toughness).Should().Be((3, 3));
        BoardMoves.KeywordsOf(after!).Should().BeEmpty("the removal has the later timestamp (CR 613.7e)");
    }

    // ---- 613.7f: a permanent turned face up or down is stamped again ----

    /// <summary>Lord of Atlantis is manifested, then Merfolk Trickster strips the
    /// Drowner, then the Lord is turned face up. Turning it up gave it a new
    /// timestamp, so its islandwalk applies after the removal.</summary>
    [Fact]
    public async Task Rule613_7f_ALordTurnedFaceUpAfterTheAbilityRemoval_GrantsItsKeywordAfterIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Shift"],
                Battlefield: ["Floodpits Drowner", "Memnite", "Island", "Island", "Island", "Island"],
                Library: ["Lord of Atlantis"]),
            BoardMoves.BobWithTrickster);
        var drowner = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Floodpits Drowner");
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        t.PreferTargets.Add(memnite.InstanceId);
        Permanent? faceDown = null;
        CardSnapshotDto? stripped = null, after = null;
        var manifested = false;
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(
            Look.InMain(t,
                () =>
                {
                    BoardMoves.PutOnTopOfLibrary(t, t.Alice, "Lord of Atlantis");
                    return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Reality Shift"));
                },
                () => { faceDown = BoardMoves.FaceDown(t.Alice); manifested = true; return null; },
                () => { stripped = Look.At(t, drowner); return new ActivateAbilityCommand(faceDown!.InstanceId, NonMana(faceDown).Id); },
                () => { after = Look.At(t, drowner); shadow = Look.Shadow(t); return null; }),
            BoardMoves.BobTricksters(t, () => drowner, () => manifested));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        faceDown.Should().NotBeNull("Reality Shift manifested the top card");
        drowner.IsTapped.Should().BeTrue("the Trickster's trigger resolved on the Drowner");
        BoardMoves.KeywordsOf(stripped!).Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Lord of Atlantis", "the Lord was turned face up");
        BoardMoves.KeywordsOf(after!).Should().Contain("Islandwalk", "turning face up gave the Lord a later timestamp (CR 613.7f)");
        (after!.Power, after.Toughness).Should().Be((3, 2));
    }

    // ---- 613.7m: objects entering at once are stamped in APNAP order ----

    /// <summary>Living End puts Alice's Dryad of the Ilysian Grove and Bob's Harbinger
    /// of the Seas onto the battlefield at once on Alice's turn: Alice is the active
    /// player, so her Dryad is stamped first and Bob's Harbinger later. Alice's
    /// Mutavault is only an Island.</summary>
    [Fact]
    public async Task Rule613_7m_OnAlicesTurn_AlicesObjectIsStampedFirst()
    {
        var t = LivingEnd("Dryad of the Ilysian Grove", "Harbinger of the Seas");
        var vault = t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? after = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Violent Outburst")),
            () => { after = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Dryad of the Ilysian Grove");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Harbinger of the Seas");
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            after!.Subtypes.Should().BeEquivalentTo(["Island"], "Bob's Harbinger has the later timestamp (CR 613.7m)"));
    }

    /// <summary>The same on Bob's turn: Bob is the active player, so his Dryad is
    /// stamped first and Alice's Harbinger later. Bob's Mutavault is only an Island.</summary>
    [Fact]
    public async Task Rule613_7m_OnBobsTurn_BobsObjectIsStampedFirst()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Violent Outburst"], Battlefield: ["Forest", "Mountain", "Wastes"],
                Graveyard: ["Harbinger of the Seas"], Library: ["Living End"]),
            new Seat(Battlefield: ["Mutavault"], Graveyard: ["Dryad of the Ilysian Grove"]));
        var vault = t.In(t.Bob, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? after = null;
        var cast = false;
        await t.RunAsync(p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p)) return null;
            if (!cast)
            {
                cast = true;
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Violent Outburst"));
            }
            after ??= Look.At(t, vault);
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Harbinger of the Seas");
        t.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Dryad of the Ilysian Grove");
        ExpectedFailure.Because(LayerIssues.LongerOverloadNotDispatched, () =>
            after!.Subtypes.Should().BeEquivalentTo(["Island"], "Alice's Harbinger has the later timestamp (CR 613.7m)"));
    }

    /// <summary>The stamps themselves, with creatures that work today. Living End puts
    /// two creature cards of Alice's and one of Bob's onto the battlefield at once. On
    /// Alice's turn hers are stamped first, in the order they were put, then Bob's.</summary>
    [Fact]
    public async Task Rule613_7m_OnAlicesTurn_TheStampsAreAlicesThenBobs()
    {
        var t = LivingEndWithBears();
        var (alices, bobs) = BearsOf(t);
        var before = alices.Concat(bobs).Max(c => c.Timestamp);
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Violent Outburst")),
            () => { shadow = Look.Shadow(t); return null; }));

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        alices.Concat(bobs).Should().OnlyContain(c => c.Zone == ZoneType.Battlefield && c.Timestamp > before, "Living End returned them as new objects");
        alices.Should().OnlyContain(a => a.Timestamp < bobs[0].Timestamp, "Alice is the active player (CR 613.7m, 101.4)");
        (alices[0].Timestamp < alices[1].Timestamp).Should().BeTrue();
    }

    /// <summary>The same on Bob's turn. The effect still puts Alice's cards first (it is
    /// her spell and she is the first seat), but Bob is the active player: his object
    /// has the earliest stamp of the three.</summary>
    [Fact]
    public async Task Rule613_7m_OnBobsTurn_TheStampsAreBobsThenAlices()
    {
        var t = LivingEndWithBears();
        var (alices, bobs) = BearsOf(t);
        var before = alices.Concat(bobs).Max(c => c.Timestamp);
        IReadOnlyList<LayerViewAgainstLegacy.Difference>? shadow = null;
        var cast = false;
        await t.RunAsync(p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p)) return null;
            if (!cast)
            {
                cast = true;
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Violent Outburst"));
            }
            shadow ??= Look.Shadow(t);
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        shadow.Should().BeEmpty("the layer engine's view gives the game's answer");
        alices.Concat(bobs).Should().OnlyContain(c => c.Zone == ZoneType.Battlefield && c.Timestamp > before, "Living End returned them as new objects");
        alices.Should().OnlyContain(a => a.Timestamp > bobs[0].Timestamp, "Bob is the active player (CR 613.7m, 101.4)");
        (alices[0].Timestamp < alices[1].Timestamp).Should().BeTrue("Alice's own keep the order they were put in");
    }

    private static LiveTable LivingEndWithBears() => LiveTable.Create(
        new Seat(Hand: ["Violent Outburst"], Battlefield: ["Forest", "Mountain", "Wastes"],
            Graveyard: ["Grizzly Bears", "Memnite"], Library: ["Living End"]),
        new Seat(Graveyard: ["Grizzly Bears"]));

    private static (Card[] Alices, Card[] Bobs) BearsOf(LiveTable t) => (
        t.Alice.Zones.Graveyard.GetCards().Cast<Card>().ToArray(),
        t.Bob.Zones.Graveyard.GetCards().Cast<Card>().ToArray());

    /// <summary>When the active player's objects enter at once, that player chooses
    /// their relative order. Alice returns Harbinger and Dryad together on her turn,
    /// so Alice is asked about the two of them.</summary>
    [Fact]
    public async Task Rule613_7m_TheActivePlayerChoosesTheOrderOfTheirOwnObjects()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Violent Outburst"], Battlefield: ["Forest", "Mountain", "Wastes", "Mutavault"],
                Graveyard: ["Harbinger of the Seas", "Dryad of the Ilysian Grove"], Library: ["Living End"]),
            new Seat());
        var ids = t.Alice.Zones.Graveyard.GetCards().Select(c => c.InstanceId).ToHashSet();
        await t.RunAsync(Look.InMain(t, () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Violent Outburst"))));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain(["Harbinger of the Seas", "Dryad of the Ilysian Grove"]);
        ExpectedFailure.Because(LayerIssues.SimultaneousEntryOrderChoice, () =>
            t.Prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && BoardMoves.Offers(p, ids),
                "the active player orders the timestamps of objects entering at once (CR 613.7m)"));
    }

    private static LiveTable LivingEnd(string alices, string bobs) => LiveTable.Create(
        new Seat(Hand: ["Violent Outburst"], Battlefield: ["Forest", "Mountain", "Wastes", "Mutavault"],
            Graveyard: [alices], Library: ["Living End"]),
        new Seat(Graveyard: [bobs]));

    // ---- 613.7h to 613.7k: card kinds no game can use ----

    /// <summary>Planes, phenomena and schemes (613.7h), vanguards (613.7i),
    /// conspiracies (613.7j) and stickers (613.7k): the Legacy and Vintage pool (#4700)
    /// has rows for conspiracies and sticker cards, all refused as not playable, so no
    /// cell can reach them. One that becomes playable fails here and asks for the cell.</summary>
    [Fact]
    public void Rule613_7h_to_k_ThePoolHasNoCardThoseRulesApplyTo()
    {
        string[] types = ["Plane", "Phenomenon", "Scheme", "Vanguard", "Conspiracy"];
        var found = new Majik.Core.CardData.EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(c => c.TypeLine.Split([' ', '—'], StringSplitOptions.RemoveEmptyEntries).Intersect(types).Any()
                || (c.OracleText ?? "").Contains("sticker", StringComparison.OrdinalIgnoreCase))
            .Where(c => c.JoinedPool is null || Majik.Core.CardData.CardImplementation.IsImplementedInFull(c.Name, out _))
            .Select(c => c.Name)
            .ToList();

        found.Should().BeEmpty("add a CR 613.7h-k cell for any such card");
    }
}
