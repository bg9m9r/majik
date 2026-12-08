using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4466 matrix rows 5, 6, 7 and 14 — layer 7 (CR 613.4): 7b set-base by
/// timestamp, 7c modifications and counters, 7d switching; an animated land with
/// an anthem and counters; Equipment leaving a land that stops being a creature
/// (704.5n); "until end of turn" pumps locked to the creatures there (611.2c)
/// against a static anthem (611.3a).
/// </summary>
[Trait("Category", "LayerMatrix")]
[LayerShadowed]
public sealed class Cr613PowerToughnessInAGameTests
{
    private static ActivatedAbility Animation(Permanent land) =>
        land.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);

    // ---- Row 5: animated land + anthem + counters; Equipment falls off (CR 613.1d, 613.4, 704.5n) ----

    /// <summary>Mutavault animated has every creature type, so it is a Merfolk and
    /// Lord of Atlantis gives it +1/+1 and islandwalk.</summary>
    [Fact]
    public async Task Rule613_4c_AnimatedMutavault_IsAMerfolk_ForLordOfAtlantis()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mutavault", "Lord of Atlantis", "Wastes"]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        CardSnapshotDto? during = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(vault.InstanceId, Animation(vault).Id),
            () => { during = Look.At(t, vault); return null; }));

        t.Problems.Should().BeEmpty();
        during!.Types.Should().Contain("Creature");
        (during.Power, during.Toughness).Should().Be((3, 3));
        (during.Keywords ?? []).Concat(during.UnprovenKeywords ?? []).Should().Contain("Islandwalk");
    }

    /// <summary>Steel Overseer puts a +1/+1 counter on animated Inkmoth Nexus (an
    /// artifact creature). The counter stays on the land after the animation ends,
    /// and applies again when it is animated the next turn.</summary>
    [Fact]
    public async Task Rule613_4c_ACounterOnAnAnimatedLand_StaysAndAppliesWhenItIsACreatureAgain()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Inkmoth Nexus", "Steel Overseer", "Wastes"]), new Seat());
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        var overseer = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Steel Overseer");
        var put = overseer.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? turn1 = null, between = null, turn3 = null;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p)) return null;
            switch (step)
            {
                case 0: step++; return new ActivateAbilityCommand(inkmoth.InstanceId, Animation(inkmoth).Id);
                case 1: step++; return new ActivateAbilityCommand(overseer.InstanceId, put.Id);
                case 2: step++; turn1 = Look.At(t, inkmoth); return null;
                case 3 when t.BobHadATurn: step++; between = Look.At(t, inkmoth); return new ActivateAbilityCommand(inkmoth.InstanceId, Animation(inkmoth).Id);
                case 4: step++; turn3 = Look.At(t, inkmoth); return null;
                default: return null;
            }
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        turn1.Should().NotBeNull("the first animation and Steel Overseer resolved");
        turn3.Should().NotBeNull("Inkmoth was animated again on Alice's next turn");
        between!.Types.Should().NotContain("Creature");
        // Today Steel Overseer does not see animated Inkmoth as an artifact creature (class read, #4317).
        ExpectedFailure.Because(LayerIssues.CreatureByClass, () =>
        {
            (turn1!.Power, turn1.Toughness).Should().Be((2, 2));
            between.Counters.Should().ContainKey("+1/+1");
            (turn3!.Power, turn3.Toughness).Should().Be((2, 2), "1/1 from the animation plus the counter");
        });
    }

    /// <summary>Bonesplitter on animated Mutavault: when the animation ends the land
    /// is not a creature and the Equipment becomes unattached (CR 704.5n).</summary>
    [Fact]
    public async Task Rule704_5n_EquipmentOnAnAnimatedLand_FallsOffWhenItStopsBeingACreature()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mutavault", "Bonesplitter", "Wastes", "Wastes"]), new Seat());
        var vault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var splitter = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Bonesplitter");
        var equip = splitter.Abilities.OfType<ActivatedAbility>().First(a => a is not IManaAbility && a.TargetRequests.Count > 0);
        t.PreferTargets.Add(vault.InstanceId);
        CardSnapshotDto? equipped = null;
        Permanent? attachedNextTurn = vault;
        var step = 0;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || !Look.Ready(t, p)) return null;
            switch (step)
            {
                case 0: step++; return new ActivateAbilityCommand(vault.InstanceId, Animation(vault).Id);
                case 1: step++; return new ActivateAbilityCommand(splitter.InstanceId, equip.Id);
                case 2: step++; equipped = Look.At(t, vault); return null;
                case 3 when t.BobHadATurn: step++; attachedNextTurn = splitter.AttachedTo; return null;
                default: return null;
            }
        }, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        (equipped!.Power, equipped.Toughness).Should().Be((4, 2));
        attachedNextTurn.Should().BeNull("an Equipment attached to a noncreature permanent becomes unattached (CR 704.5n)");
    }

    // ---- Row 6: two set-base effects by timestamp (CR 613.4b, 613.7) ----

    /// <summary>Ensoul Artifact and Tezzeret's Touch are Auras (not castable, #4895);
    /// the nearest implemented 7b pair is Karn's +1 and Tezzeret, Agent of Bolas's -1.
    /// Karn first (Witch's Oven 1/1), then Tezzeret (5/5): the later one wins.</summary>
    [Fact]
    public async Task Rule613_7_KarnThenTezzeret_TheLaterSetBaseWins_5x5()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Karn, the Great Creator", "Tezzeret, Agent of Bolas"],
                Battlefield: ["Witch's Oven", .. Look.Wastes(6), "Island", "Swamp"]),
            new Seat());
        var oven = t.In(t.Alice, ZoneType.Battlefield, "Witch's Oven");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        var tez = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Tezzeret, Agent of Bolas");
        t.PreferTargets.Add(oven.InstanceId);
        CardSnapshotDto? afterKarn = null, afterBoth = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(karn),
            () => LiveTable.Cast(tez),
            () => new ActivateLoyaltyAbilityCommand(karn.InstanceId, karn.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == 1).Id),
            () => { afterKarn = Look.At(t, oven); return new ActivateLoyaltyAbilityCommand(tez.InstanceId, tez.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == -1).Id); },
            () => { afterBoth = Look.At(t, oven); return null; }));

        t.Problems.Should().BeEmpty();
        (afterKarn!.Power, afterKarn.Toughness).Should().Be((1, 1));
        (afterBoth!.Power, afterBoth.Toughness).Should().Be((5, 5));
    }

    /// <summary>The other order: Tezzeret's -1 makes animated Inkmoth Nexus a 5/5;
    /// animating Inkmoth again afterwards is later and sets it to 1/1.</summary>
    [Fact]
    public async Task Rule613_7_TezzeretThenAnimation_TheLaterSetBaseWins_1x1()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Tezzeret, Agent of Bolas"], Battlefield: ["Inkmoth Nexus", .. Look.Wastes(4), "Island", "Swamp"]),
            new Seat());
        var inkmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Inkmoth Nexus");
        var tez = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Tezzeret, Agent of Bolas");
        t.PreferTargets.Add(inkmoth.InstanceId);
        CardSnapshotDto? afterTez = null, afterReanimate = null;
        // Sent only when the prompt lists it, as a client would (#4940).
        GameCommand? Minus()
        {
            var id = tez.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == -1).Id;
            return t.Prompts[^1].LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == tez.InstanceId && a.AbilityId == id)
                ? new ActivateLoyaltyAbilityCommand(tez.InstanceId, id)
                : null;
        }
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(tez),
            () => new ActivateAbilityCommand(inkmoth.InstanceId, Animation(inkmoth).Id),
            Minus,
            () => { afterTez = Look.At(t, inkmoth); return new ActivateAbilityCommand(inkmoth.InstanceId, Animation(inkmoth).Id); },
            () => { afterReanimate = Look.At(t, inkmoth); return null; }));

        t.Problems.Should().BeEmpty();
        (afterReanimate!.Power, afterReanimate.Toughness).Should().Be((1, 1), "the second animation has the later timestamp (CR 613.7)");
        // Today Tezzeret's -1 cannot target the animated Inkmoth: "target artifact" reads
        // printed types (#4482), so it is not offered and the later set is never made.
        ExpectedFailure.Because(LayerIssues.SetBaseTimestamp, () =>
            (afterTez!.Power, afterTez.Toughness).Should().Be((5, 5), "Tezzeret's -1 is later than the animation (CR 613.7)"));
    }

    // ---- Row 7: pump, switch, pump (CR 613.4c, 613.4d) ----

    /// <summary>Wandering Fumarole animated (1/4), Mutagenic Growth (+2/+2), switch,
    /// Mutagenic Growth again: all 7c effects apply before the 7d switch, so it is
    /// 1/4 + 4/4 = 5/8, switched: 8/5. (No implemented card puts an asymmetric
    /// counter, so the "switch with a -0/-1 counter" half of the row has no card.)</summary>
    [Fact]
    public async Task Rule613_4d_PumpSwitchPump_AllModificationsApplyBeforeTheSwitch()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Mutagenic Growth", "Mutagenic Growth"],
                Battlefield: ["Wandering Fumarole", "Island", "Mountain", "Wastes", "Wastes", "Forest", "Forest"]),
            new Seat());
        var fumarole = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Wandering Fumarole");
        var growths = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Mutagenic Growth").ToList();
        t.PreferTargets.Add(fumarole.InstanceId);
        CardSnapshotDto? animated = null, final = null;
        await t.RunAsync(Look.InMain(t,
            () => new ActivateAbilityCommand(fumarole.InstanceId, Animation(fumarole).Id),
            () => { animated = Look.At(t, fumarole); return LiveTable.Cast(growths[0]); },
            () =>
            {
                var sw = t.Prompts.Last(p => p.PlayerId == t.Alice.Id && p.LegalActions is not null).LegalActions!.ActivatableAbilities
                    .First(a => a.PermanentInstanceId == fumarole.InstanceId && a.AbilityId != Animation(fumarole).Id);
                return new ActivateAbilityCommand(fumarole.InstanceId, sw.AbilityId);
            },
            () => LiveTable.Cast(growths[1]),
            () => { final = Look.At(t, fumarole); return null; }));

        t.Problems.Should().BeEmpty();
        (animated!.Power, animated.Toughness).Should().Be((1, 4));
        (final!.Power, final.Toughness).Should().Be((8, 5));
    }

    // ---- Row 14: "until end of turn" locks its set; a static does not (CR 611.2c, 611.3a) ----

    /// <summary>Goblin Surprise's first mode ("creatures you control get +2/+0 until
    /// end of turn") affects only the creatures there when it resolved: Grizzly Bears
    /// cast afterwards is a 2/2 (CR 611.2c). (Zealous Persecution is not implemented;
    /// Rabbit Response is refused, #4232.)</summary>
    [Fact]
    public async Task Rule611_2c_APumpUntilEndOfTurn_DoesNotReachACreatureCastAfterIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Goblin Surprise", "Grizzly Bears"], Battlefield: ["Memnite", "Mountain", "Wastes", "Wastes", "Forest", "Forest"]),
            new Seat());
        var memnite = t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        t.ModeAnswer = 0;
        CardSnapshotDto? m = null, b = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Goblin Surprise")),
            () => LiveTable.Cast(bears),
            () => { m = Look.At(t, memnite); b = Look.At(t, bears); return null; }));

        t.Problems.Should().BeEmpty();
        (m!.Power, m.Toughness).Should().Be((3, 1));
        (b!.Power, b.Toughness).Should().Be((2, 2), "the set was locked when the spell resolved (CR 611.2c)");
    }

    /// <summary>A static anthem (Honor of the Pure) applies to a creature that
    /// arrives later (CR 611.3a).</summary>
    [Fact]
    public async Task Rule611_3a_AStaticAnthem_ReachesACreatureCastAfterIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Honor of the Pure", "Champion of the Parish"], Battlefield: ["Plains", "Plains", "Plains"]),
            new Seat());
        var champion = t.In(t.Alice, ZoneType.Hand, "Champion of the Parish");
        CardSnapshotDto? c = null;
        await t.RunAsync(Look.InMain(t,
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Honor of the Pure")),
            () => LiveTable.Cast(champion),
            () => { c = Look.At(t, champion); return null; }));

        t.Problems.Should().BeEmpty();
        (c!.Power, c.Toughness).Should().Be((2, 2));
    }
}
