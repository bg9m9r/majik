using Majik.Core.Api.Tests.Families;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// The rules the architect named for the node pilot (L11, spec 4.7), each played by the generated games of the family it belongs to
/// and named for the rule: the set a group affects is fixed as the effect resolves (CR 611.2c), a target that is illegal on resolution
/// is not affected (CR 608.2b), and "you control" of a group, a target phrase and a sacrifice cost is the controller of the ability,
/// not its owner (CR 109.5, 701.21a).
/// </summary>
[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class NodeRuleTests
{
    [Fact]
    public Task Each_IsFixedOnResolution_ACreatureThatEntersLaterIsNotAffected_CR611_2c() =>
        NodeCells.Under(new AffectedGroupProof(), Variant.LateEntrant);

    [Fact]
    public Task EachPumpAndGrant_IsFixedOnResolution_ACreatureThatEntersLaterIsNotAffected_CR611_2c() =>
        NodeCells.Under(new PumpAndGrantEffectProof(), Variant.LateEntrant);

    [Fact]
    public Task Target_DoesNotAffectATargetThatIsIllegalOnResolution_CR608_2b() =>
        NodeCells.Under(new AffectedTargetProof(), Variant.TargetLeaves);

    [Fact]
    public Task YouControl_OfAGroup_IsTheControllerOfTheAbility_CR109_5() =>
        NodeCells.Under(new AffectedGroupProof(), Variant.ControlChange);

    [Fact]
    public Task YouControl_OfATargetPhrase_IsTheControllerOfTheAbility_CR109_5() =>
        NodeCells.Under(new TargetPhraseProof(), Variant.ControlChange);

    [Fact]
    public Task SacrificeAPermanent_IsOfWhatTheControllerOfTheAbilityControls_CR701_21a() =>
        NodeCells.Under(new SacrificeCostProof(), Variant.ControlChange);
}
