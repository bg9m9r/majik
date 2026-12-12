using Majik.Core.Payments;

namespace Majik.Core.Game.Proposals;

/// <summary>A proposal with a cost to pay: what CR 601.2g fills in and
/// CR 601.2h reads, for a spell and for an ability (CR 602.2b).</summary>
internal interface IPayingProposal
{
    /// <summary>The cost as it is paid.</summary>
    TotalCost? ToPay { get; }

    PaymentPlan Plan { get; }

    PaymentContext? Context { get; }

    /// <summary>The mana abilities activated for it.</summary>
    ProducedMana? Mana { get; }
}

/// <summary>What the player decided about paying: the proposal with its
/// <see cref="IPayingProposal.Context"/>, <see cref="IPayingProposal.ToPay"/>
/// and <see cref="IPayingProposal.Plan"/>, and the mana cost the plan's mana
/// abilities are activated for.</summary>
internal sealed record PaymentChoice<TProposal>(TProposal Proposal, TotalCost Mana);

/// <summary>
/// CR 601.2g — "the player then has a chance to activate mana abilities. Mana
/// abilities must be activated before costs are paid." The player chooses the mana
/// abilities, which pay their own costs as they resolve. The journal records
/// which activations can be reversed if a later step refuses (CR 732.1).
/// </summary>
internal abstract class ManaAbilitiesStage<TProposal, TContext> : IStage<TProposal, TContext>
    where TProposal : IPayingProposal
    where TContext : StageContext
{
    public string Rule => "601.2g";

    public async Task<TProposal> RunAsync(TProposal proposal, TContext context, CancellationToken ct)
    {
        var (chosen, manaCost) = await ChooseHowToPayAsync(proposal, context, ct).ConfigureAwait(false);
        var mana = new ProducedMana(chosen.Context!.Payer);
        context.Journal.Record(mana.Reverse);
        var refused = await Payment.ActivateForAsync(manaCost, chosen.Plan, chosen.Context, mana, context.Game, ct)
            .ConfigureAwait(false);
        if (refused is not null) throw new InvalidOperationException(refused.Failure);
        return Activated(chosen, mana);
    }

    protected abstract Task<PaymentChoice<TProposal>> ChooseHowToPayAsync(
        TProposal proposal, TContext context, CancellationToken ct);

    protected abstract TProposal Activated(TProposal proposal, ProducedMana mana);
}

/// <summary>
/// CR 601.2h — "The player pays the total cost. ... Partial payments are not
/// allowed." The one place a proposal's costs are paid, with the objects still available
/// after every mana ability.
/// </summary>
internal abstract class PayCostsStage<TProposal, TContext> : IStage<TProposal, TContext>
    where TProposal : IPayingProposal
    where TContext : StageContext
{
    public string Rule => "601.2h";

    public async Task<TProposal> RunAsync(TProposal proposal, TContext context, CancellationToken ct)
    {
        proposal = await ChooseAfterManaAsync(proposal, context, ct).ConfigureAwait(false);
        var before = PaidCosts.Remember(proposal.ToPay!, proposal.Plan, proposal.Context!);
        if (before is not null) context.Journal.Record(before.Undo);
        var receipt = await Majik.Core.Payments.Payment.PayActivatedAsync(
            proposal.ToPay!, proposal.Plan, proposal.Context!, proposal.Mana!, ct).ConfigureAwait(false);
        if (!receipt.Paid) throw new InvalidOperationException(receipt.Failure);
        before?.Paid();
        return Paid(proposal, receipt);
    }

    protected virtual Task<TProposal> ChooseAfterManaAsync(TProposal proposal, TContext context, CancellationToken ct) => Task.FromResult(proposal);

    /// <summary>What the object being proposed keeps of its payment.</summary>
    protected virtual TProposal Paid(TProposal proposal, PaymentReceipt receipt) => proposal;
}
