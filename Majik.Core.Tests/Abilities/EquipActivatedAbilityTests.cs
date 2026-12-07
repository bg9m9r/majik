using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// Unit tests for <see cref="EquipActivatedAbility"/> — the
/// first-class primitive for Equipment's "Equip {cost}: Attach to target
/// creature you control. Activate only as a sorcery." printed ability
/// (CR 702.6).
///
/// Coverage:
/// <list type="bullet">
///   <item><description>Mana-cost payment + attach-on-resolve.</description></item>
///   <item><description>Sorcery-speed gate (CR 117.1a / 307.5) — rejected
///   at instant speed by <see cref="ActionValidator"/>.</description></item>
///   <item><description>Re-equip moves the Equipment to a different creature.</description></item>
///   <item><description>Puresteel-Paladin-style zero-equip CostProvider —
///   ≥3 artifacts on controller → effective cost {0}; &lt;3 → printed cost.</description></item>
///   <item><description>LTB-of-bearer regression — Equipment unattaches
///   (existing surface, sanity-checked here so the primitive's resolve
///   path doesn't accidentally regress it).</description></item>
/// </list>
///
/// Process-global <see cref="ZeroEquipCostEffect"/> registry is cleared
/// per-test via <see cref="Dispose"/> — mirrors PuresteelPaladinTests.
/// </summary>
public class EquipActivatedAbilityTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public EquipActivatedAbilityTests()
    {
        ZeroEquipCostEffect.ResetForTests();
        EquipCostReductionEffect.ResetForTests();
    }

    public void Dispose()
    {
        ZeroEquipCostEffect.ResetForTests();
        EquipCostReductionEffect.ResetForTests();
    }

    // -----------------------------------------------------------------------
    // Construction shape
    // -----------------------------------------------------------------------

    [Fact]
    public void Construction_ExposesPrintedCost_And_TargetCreatureRequest()
    {
        var hammer = ColossusHammerFactory.Create(_alice);
        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();

        equip.EquipCost.Generic.Should().Be(8, "Colossus Hammer prints Equip {8}");
        equip.IsSorcerySpeed.Should().BeTrue("CR 702.6c — equip is sorcery-speed by default");
        equip.TargetCreature.MinTargets.Should().Be(1);
        equip.TargetCreature.MaxTargets.Should().Be(1);
        equip.TargetRequests.Should().ContainSingle()
            .Which.Should().BeSameAs(equip.TargetCreature);
    }

    [Fact]
    public void Construction_RetrofittedEquipments_ExposePrintedCosts()
    {
        // Sanity-check the cross-factory retrofit. If anyone adds an
        // equipment factory that hand-rolls equip, this test should grow.
        ColossusHammerFactory.Create(_alice)
            .Abilities.OfType<EquipActivatedAbility>().Single()
            .EquipCost.Generic.Should().Be(8);

        SkullclampFactory.Create(_alice)
            .Abilities.OfType<EquipActivatedAbility>().Single()
            .EquipCost.Generic.Should().Be(1);

        UmezawasJitteFactory.Create(_alice)
            .Abilities.OfType<EquipActivatedAbility>().Single()
            .EquipCost.Generic.Should().Be(2);

        SwordOfFireAndIceFactory.Create(_alice)
            .Abilities.OfType<EquipActivatedAbility>().Single()
            .EquipCost.Generic.Should().Be(2);

        SwordOfFeastAndFamineFactory.Create(_alice)
            .Abilities.OfType<EquipActivatedAbility>().Single()
            .EquipCost.Generic.Should().Be(2);

        var cori = CoriSteelCutterFactory.Create(_alice)
            .Abilities.OfType<EquipActivatedAbility>().Single();
        cori.EquipCost.Generic.Should().Be(1);
        cori.EquipCost.Red.Should().Be(1, "Cori-Steel Cutter is Equip {1}{R}");
    }

    // -----------------------------------------------------------------------
    // Cost payment + attach-on-resolve
    // -----------------------------------------------------------------------

    [Fact]
    public void Resolve_PaysCost_AndAttachesToControllerCreature()
    {
        var bear = _game.Place(_alice, new Creature("Grizzly Bears", "1G", 2, 2));

        var jitte = (Artifact)_game.Place(_alice, "Umezawa's Jitte");

        // Fund the equip cost ({2}).
        _alice.AddManaToPool(ManaCost.Parse("{2}"));

        var equip = jitte.Abilities.OfType<EquipActivatedAbility>().Single();
        var mana = equip.Costs.OfType<ManaCostCost>().Single();

        mana.CanPay(_alice).Should().BeTrue("Alice has {2} floating");
        mana.Pay(_alice);
        equip.Resolve();

        jitte.AttachedTo.Should().BeSameAs(bear,
            "resolve attaches the Equipment to the deterministic-first controller creature");
    }

    [Fact]
    public void Resolve_NoLegalTarget_IsNoOp()
    {
        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer");

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.Resolve();

        hammer.AttachedTo.Should().BeNull(
            "no controller-side creatures → equip resolution is a no-op (CR 608.2b)");
    }

    [Fact]
    public void Resolve_PrefersChosenTarget_OverDeterministicPicker()
    {
        var bear1 = _game.Place(_alice, new Creature("Bear One", "1G", 2, 2));
        var bear2 = _game.Place(_alice, new Creature("Bear Two", "1G", 2, 2));

        var jitte = (Artifact)_game.Place(_alice, "Umezawa's Jitte");

        var equip = jitte.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.SetChosenTargets(new[] { new object[] { bear2 } });

        equip.Resolve();

        jitte.AttachedTo.Should().BeSameAs(bear2,
            "agent-chosen target wins over the first-on-battlefield fallback");
    }

    // -----------------------------------------------------------------------
    // Sorcery-speed gate (CR 117.1a / 307.5)
    // -----------------------------------------------------------------------

    [Fact]
    public void Activation_AtSorcerySpeed_IsValid()
    {
        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer");

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        var action = new ActivateAbilityAction(equip, _alice, sorcerySpeedAvailable: true);

        var validator = new ActionValidator();
        var result = validator.ValidateAction(action);

        result.IsValid.Should().BeTrue("equip at sorcery speed is legal");
    }

    [Fact]
    public void Activation_AtInstantSpeed_IsRejected()
    {
        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer");

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        var action = new ActivateAbilityAction(equip, _alice, sorcerySpeedAvailable: false);

        var validator = new ActionValidator();
        var result = validator.ValidateAction(action);

        result.IsValid.Should().BeFalse(
            "CR 117.1a / 307.5 — 'Activate only as a sorcery' blocks off-turn / stack-non-empty activations");
    }

    // -----------------------------------------------------------------------
    // Re-equip
    // -----------------------------------------------------------------------

    [Fact]
    public void Resolve_ReEquip_MovesEquipmentToNewBearer()
    {
        var bear1 = _game.Place(_alice, new Creature("Bear One", "1G", 2, 2));
        var bear2 = _game.Place(_alice, new Creature("Bear Two", "1G", 2, 2));

        var jitte = (Artifact)_game.Place(_alice, "Umezawa's Jitte");
        jitte.AttachTo(bear1);
        jitte.AttachedTo.Should().BeSameAs(bear1);

        var equip = jitte.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.SetChosenTargets(new[] { new object[] { bear2 } });
        equip.Resolve();

        jitte.AttachedTo.Should().BeSameAs(bear2,
            "re-activating equip transfers the Equipment (CR 702.6e)");
        bear1.Attachments.Should().NotContain(jitte,
            "the previous bearer no longer has the Equipment");
    }

    // -----------------------------------------------------------------------
    // Puresteel Paladin zero-equip CostProvider
    // -----------------------------------------------------------------------

    [Fact]
    public void CostProvider_PuresteelActive_WithThreeArtifacts_OverridesToZero()
    {
        // Stand up Puresteel + 3 artifacts on Alice's battlefield to flip
        // the ZeroEquipCostEffect registry.
        var paladin = (Creature)_game.Place(_alice, "Puresteel Paladin");
        var zeroLifecycle = new ZeroEquipCostEffect(
            source: paladin,
            controller: _alice,
            eventBus: null);
        zeroLifecycle.Attach();

        // 3 artifacts on Alice's battlefield (NOT including Puresteel — it's
        // a creature).
        for (var i = 0; i < 3; i++)
        {
            _game.Place(_alice, new Artifact($"Sol Stand-In {i}", "{1}"));
        }

        // Hammer's printed equip is {8} — but with Puresteel active it
        // should resolve to {0}.
        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer");

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.EquipCost.Generic.Should().Be(8, "printed cost is unchanged");

        var mana = equip.Costs.OfType<ManaCostCost>().Single();

        // Alice has NO mana in pool — proves the effective cost is {0}.
        mana.CanPay(_alice).Should().BeTrue(
            "Puresteel + 3 artifacts → effective equip cost {0}; no mana needed");
        mana.Pay(_alice); // Should not throw.
        _alice.ManaPool.IsEmpty.Should().BeTrue("paying {0} costs nothing");
    }

    [Fact]
    public void CostProvider_PuresteelActive_WithTwoArtifacts_KeepsPrintedCost()
    {
        var paladin = (Creature)_game.Place(_alice, "Puresteel Paladin");
        var zeroLifecycle = new ZeroEquipCostEffect(
            source: paladin,
            controller: _alice,
            eventBus: null);
        zeroLifecycle.Attach();

        // Hammer itself is an Artifact (Equipment) — counts toward
        // Puresteel's "three or more artifacts" threshold. Add ONE more
        // artifact so the total is 2 (Hammer + 1) — below threshold.
        _game.Place(_alice, new Artifact("Sol Stand-In", "{1}"));

        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer");

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        var mana = equip.Costs.OfType<ManaCostCost>().Single();

        // No mana in pool, printed cost {8} → cannot pay.
        mana.CanPay(_alice).Should().BeFalse(
            "below the 3-artifact threshold the printed {8} cost applies");
    }

    [Fact]
    public void CostProvider_NoPuresteel_KeepsPrintedCost()
    {
        // No Puresteel registered.
        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer");

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        var mana = equip.Costs.OfType<ManaCostCost>().Single();

        _alice.AddManaToPool(ManaCost.Parse("{7}"));
        mana.CanPay(_alice).Should().BeFalse("{7} < printed {8}");

        _alice.AddManaToPool(ManaCost.Parse("{1}"));
        mana.CanPay(_alice).Should().BeTrue("{8} pays {8}");
    }

    // -----------------------------------------------------------------------
    // Fervent-Champion-style per-target equip-cost reduction (CR 117.7)
    // -----------------------------------------------------------------------

    [Fact]
    public void CostProvider_EquipTargetsReducerCreature_ReducesGenericPortion()
    {
        // Fervent Champion: an equip ability that TARGETS this creature costs
        // {3} less. Stand up a creature with the reducer registered for it,
        // then point an Equip {8} ability at that creature → effective {5}.
        var champ = _game.Place(_alice, new Creature("Fervent Stand-In", "{R}", 1, 1));
        new EquipCostReductionEffect(source: champ, target: champ, eventBus: null).Attach();

        var hammer = (Artifact)_game.Place(_alice, "Colossus Hammer"); // Equip {8}

        var equip = hammer.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.SetChosenTargets(new[] { new object[] { champ } });

        var mana = equip.Costs.OfType<ManaCostCost>().Single();

        // {5} pays; {4} does not — proves printed {8} - {3} = {5}.
        _alice.AddManaToPool(ManaCost.Parse("{4}"));
        mana.CanPay(_alice).Should().BeFalse("{4} < reduced {5}");
        _alice.AddManaToPool(ManaCost.Parse("{1}"));
        mana.CanPay(_alice).Should().BeTrue("Equip {8} reduced by {3} = {5}");
    }

    [Fact]
    public void CostProvider_EquipTargetsOtherCreature_KeepsPrintedCost()
    {
        // The reducer is keyed on a SPECIFIC creature ("that target THIS
        // creature"). Targeting a different creature → no reduction.
        var champ = _game.Place(_alice, new Creature("Fervent Stand-In", "{R}", 1, 1));
        var other = _game.Place(_alice, new Creature("Grizzly Bears", "1G", 2, 2));
        new EquipCostReductionEffect(source: champ, target: champ, eventBus: null).Attach();

        var jitte = (Artifact)_game.Place(_alice, "Umezawa's Jitte"); // Equip {2}

        var equip = jitte.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.SetChosenTargets(new[] { new object[] { other } });

        var mana = equip.Costs.OfType<ManaCostCost>().Single();
        _alice.AddManaToPool(ManaCost.Parse("{1}"));
        mana.CanPay(_alice).Should().BeFalse(
            "reducer keyed on champ; equipping a different creature pays the printed {2}");
    }

    [Fact]
    public void CostProvider_Reduction_PreservesColoredPips_AndFloorsAtZero()
    {
        // Cori-Steel Cutter is Equip {1}{R}. Reduced by {3}: the {1} generic
        // is removed (floor at 0), the {R} pip survives (CR 117.7c).
        var champ = _game.Place(_alice, new Creature("Fervent Stand-In", "{R}", 1, 1));
        new EquipCostReductionEffect(source: champ, target: champ, eventBus: null).Attach();

        var cori = (Artifact)_game.Place(_alice, "Cori-Steel Cutter");

        var equip = cori.Abilities.OfType<EquipActivatedAbility>().Single();
        equip.SetChosenTargets(new[] { new object[] { champ } });

        var mana = equip.Costs.OfType<ManaCostCost>().Single();
        // Only {R} needed — the {1} generic was reduced away.
        _alice.AddManaToPool(ManaCost.Parse("{R}"));
        mana.CanPay(_alice).Should().BeTrue(
            "Equip {1}{R} - {3} = {R}: generic floored to 0, coloured pip preserved");
    }

    // -----------------------------------------------------------------------
    // LTB regression — bearer leaving the battlefield unattaches Equipment
    // -----------------------------------------------------------------------

    [Fact]
    public void Unattach_WhenBearerLeavesBattlefield_RegressionGuard()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));

        var jitte = (Artifact)_game.Place(_alice, "Umezawa's Jitte");
        jitte.AttachTo(bear);

        jitte.AttachedTo.Should().BeSameAs(bear);

        // Bearer leaves the battlefield. Permanent.Unattach is the engine's
        // entry point (called from the LTB pipeline); call it directly here
        // so the regression test doesn't depend on the full SBA / zone-move
        // loop.
        jitte.Unattach();

        jitte.AttachedTo.Should().BeNull(
            "CR 704.5n — Equipment unattaches when its bearer leaves the battlefield");
        bear.Attachments.Should().NotContain(jitte);
    }
}
