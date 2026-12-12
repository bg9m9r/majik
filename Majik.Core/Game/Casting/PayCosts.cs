using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game.Proposals;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Game.Casting;

/// <summary>CR 601.2h for a spell (<see cref="PayCostsStage{TProposal,TContext}"/>),
/// and what the spell keeps of its payment.</summary>
internal sealed class PayCosts : PayCostsStage<CastProposal, CastStageContext>, ICastStage
{
    /// <summary>The dry run: 601.2g's has shown the total can be paid.</summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context) => proposal;

    protected override async Task<CastProposal> ChooseAfterManaAsync(CastProposal proposal,
        CastStageContext context, CancellationToken ct)
    {
        if (proposal.Additional.IsEmpty && proposal.Alternative is null) return proposal;
        var cost = await Payment.ChooseObjectPartsAsync(proposal.ToPay!, proposal.Context!, proposal.Card,
            proposal.Context!.Decisions!, context.Game, ct).ConfigureAwait(false);
        await AdditionalCostChooserPrompt.ChooseNonconsumingAsync(proposal.Additional, proposal.Caster,
            proposal.Context.Decisions!, context.Game, ct).ConfigureAwait(false);
        return proposal with { ToPay = cost };
    }

    protected override CastProposal Paid(CastProposal proposal, PaymentReceipt receipt)
    {
        if (proposal.Payment is { } payment)
        {
            StampWhatWasSpent(proposal, receipt);
            payment.WhenPaid?.Invoke(receipt);
        }
        return proposal with { PaidObjects = receipt.PaidObjects };
    }

    /// <summary>What the spell, and the permanent it becomes, knows about its
    /// payment: the colours spent (CR 702.44b, "{R}{R} was spent") and whether
    /// its madness cost was paid (CR 702.35c).</summary>
    private static void StampWhatWasSpent(CastProposal proposal, PaymentReceipt receipt)
    {
        if (proposal.Card is not Card card) return;
        card.SetPendingCastColorCounts(receipt.ColorCounts);
        if (proposal.Alternative is ExileCastAlternativeCost
            && card.RuntimeExileCastIsMadness
            && ReferenceEquals(card.RuntimeExileCastAllowedCaster, proposal.Caster))
        {
            card.MarkCastForMadness();
        }
        else
        {
            card.ClearCastForMadness();
        }
    }
}
