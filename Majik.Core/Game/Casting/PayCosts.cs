using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

using Majik.Core.Game.Proposals;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2h — "The player pays the total cost. ... Partial payments are not
/// allowed." The one place a cast's costs are paid, after the last step that
/// asks anything and after every mana ability.
/// </summary>
internal sealed class PayCosts : ICastStage
{
    public string Rule => "601.2h";

    /// <summary>The dry run: 601.2g's has shown the total can be paid.</summary>
    public DryStep<CastProposal> DryRun(CastProposal proposal, CastDryContext context) => proposal;

    public Task<CastProposal> RunAsync(CastProposal proposal, CastStageContext context, CancellationToken ct)
    {
        var receipt = Majik.Core.Payments.Payment.PayActivated(
            proposal.ToPay!, proposal.Plan, proposal.Context!, proposal.Mana!);
        if (!receipt.Paid) throw new InvalidOperationException(receipt.Failure);
        if (proposal.Payment is { } payment)
        {
            StampWhatWasSpent(proposal, receipt);
            payment.WhenPaid?.Invoke(receipt);
        }
        return Task.FromResult(proposal);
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
            card.MarkCastForMadness(proposal.X);
        }
        else
        {
            card.ClearCastForMadness();
        }
    }
}
