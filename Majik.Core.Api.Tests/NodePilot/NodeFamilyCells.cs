using FluentAssertions;
using Majik.Core.Api.Tests.Families;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

// The cells of the node families in the six scenarios (spec 4.7). Each plays every frame that holds one of the family's readings in the real
// activated frame (NodeCells); a scenario that cannot arise for a family is declared on its FamilyInfo with the rule.
// Generated games: the readings are the pool's, so a new reading of the family is played without a new test.

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class ActivatedFrameCells
{
    private const string F = "frame.activated";
    private static readonly ActivatedFrameProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public Task Replacement_RestInPeaceExilesWhatWouldGoToTheGraveyard() => NodeCells.Under(Proof, Variant.Replaced);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class ManaCostCells
{
    private const string F = "cost.mana";
    private static readonly ManaCostProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public Task Replacement_LifePaidForASymbolIsLostTwiceOver_AndManaIsSpentAsPrinted() => NodeCells.Under(Proof, Variant.Replaced);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class TapCostCells
{
    private const string F = "cost.tap";
    private static readonly TapCostProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class SacrificeSelfCostCells
{
    private const string F = "cost.sacrifice-self";
    private static readonly SacrificeSelfCostProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public Task Replacement_RestInPeaceExilesWhatWouldGoToTheGraveyard() => NodeCells.Under(Proof, Variant.Replaced);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class SacrificeCostCells
{
    private const string F = "cost.sacrifice";
    private static readonly SacrificeCostProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public Task Replacement_RestInPeaceExilesWhatWouldGoToTheGraveyard() => NodeCells.Under(Proof, Variant.Replaced);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class DiscardCostCells
{
    private const string F = "cost.discard";
    private static readonly DiscardCostProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public Task Replacement_RestInPeaceExilesWhatWouldGoToTheGraveyard() => NodeCells.Under(Proof, Variant.Replaced);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class TargetPhraseCells
{
    private const string F = "filter.target";
    private static readonly TargetPhraseProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class AffectedThisCells
{
    private const string F = "affected.this";
    private static readonly AffectedThisProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class AffectedAttachedCells
{
    private const string F = "affected.attached";
    private static readonly AffectedAttachedProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);
    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public async Task CopiedAttachment_UsesItsOwnHost_CR303_4f()
    {
        var failures = new List<string>();
        foreach (var game in PerCardGames.Games.Where(g => PilotReadings.Nodes(g.Tree).Any(n => n is Affected.AttachedHost)))
            if (await PerCardGames.Run(game, Variant.Copy, byName: false) is { } failure)
                failures.Add($"{game.Card} line {game.Number}: {failure}");
        Assert.Empty(failures);
    }

}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class AffectedTargetCells
{
    private const string F = "affected.target";
    private static readonly AffectedTargetProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class AffectedGroupCells
{
    private const string F = "affected.group";
    private static readonly AffectedGroupProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class PermanentNounCells
{
    private const string F = "filter.permanent-noun";
    private static readonly PermanentNounProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class PumpEffectCells
{
    private const string F = "effect.pump";
    private static readonly PumpEffectProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class GrantEffectCells
{
    private const string F = "effect.grant";
    private static readonly GrantEffectProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class PumpAndGrantEffectCells
{
    private const string F = "effect.pump-and-grant";
    private static readonly PumpAndGrantEffectProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class SignedQuantityCells
{
    private const string F = "quantity.signed";
    private static readonly SignedQuantityProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class UntilEndOfTurnCells
{
    private const string F = "duration.until-end-of-turn";
    private static readonly UntilEndOfTurnProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class ConditionalDurationCells
{
    private const string F = "duration.conditional";
    private static readonly ConditionalDurationProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public Task Replacement_TheDurationStillEndsOnARealUntap() => NodeCells.Under(Proof, Variant.Replaced);

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class GrantedKeywordCells
{
    private const string F = "keyword.granted";
    private static readonly GrantedKeywordProof Proof = new();

    /// <summary>CR 614.1a, 702.15b: what a given keyword causes is an event a replacement effect changes.</summary>
    [Fact]
    [ProvesFamily(F, Scenario.Replacement)]
    public async Task Replacement_TheLifeAGivenLifelinkGains_IsReplaced()
    {
        using var game = CombatKeywordLinesInAGameTests.NewGame();
        var bears = CombatKeywordLinesInAGameTests.Other(game, game.Alice, "Grizzly Bears");
        EffectDef.GrantKeywords.GrantTo(bears, "lifelink");
        await ScenarioKit.PutReplacement(game, game.Alice, ScenarioKit.LifeGainReplacement);

        var fought = await CombatKeywordLinesInAGameTests.Fight(game, game.Alice, [bears]);

        fought.DealtBy(bears, game.Bob).Should().Be(2);
        game.Alice.LifeTotal.Should().Be(24, "Boon Reflection doubles the 2 life the given lifelink gains");
    }

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline_EveryReadingDoesWhatItSays() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange_YouIsTheControllerOfTheAbility_NotTheOwner() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public async Task LastKnownInformation_TheSourceAndTheTargetsLeaveBeforeItResolves()
    {
        await NodeCells.Under(Proof, Variant.SourceLeaves);
        await NodeCells.Under(Proof, Variant.TargetLeaves);
    }

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats_TheControllerSitsThird_AndNoOtherSeatChanges() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy_ACopyOfThePermanentDoesItForItsController() => NodeCells.Copied(Proof);
}

[Trait("NotAGuard", "plays the generated games of a family; the family guards check the family")]
public sealed class AffectedLinkedCells
{
    private const string F = "affected.linked";
    private static readonly AffectedLinkedProof Proof = new();

    [Fact]
    [ProvesFamily(F, Scenario.Baseline)]
    public Task Baseline() => NodeCells.Baseline(Proof);

    [Fact]
    [ProvesFamily(F, Scenario.ControlChange)]
    public Task ControlChange() => NodeCells.Under(Proof, Variant.ControlChange);

    [Fact]
    [ProvesFamily(F, Scenario.LastKnownInformation)]
    public Task SourceLeaves() => NodeCells.Under(Proof, Variant.SourceLeaves);

    [Fact]
    [ProvesFamily(F, Scenario.ThreeSeats)]
    public Task ThreeSeats() => NodeCells.Under(Proof, Variant.ThreeSeats);

    [Fact]
    [ProvesFamily(F, Scenario.Copy)]
    public Task Copy() => NodeCells.Copied(Proof);
}
