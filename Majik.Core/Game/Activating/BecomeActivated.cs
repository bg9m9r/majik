using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game.Proposals;
using Majik.Core.Payments;

namespace Majik.Core.Game.Activating;

/// <summary>CR 601.2h (<see cref="PayCostsStage{TProposal,TContext}"/>).</summary>
internal sealed class PayActivationCosts : PayCostsStage<ActivationProposal, ActivationStageContext>, IActivationStage
{
    /// <summary>The dry run: 602.2a showed the cost can be paid.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;

    protected override async Task<ActivationProposal> ChooseAfterManaAsync(ActivationProposal proposal,
        ActivationStageContext context, CancellationToken ct)
    {
        var decisions = proposal.Context!.Decisions!;
        var cost = await Majik.Core.Payments.Payment.ChooseObjectPartsAsync(proposal.ToPay!, proposal.Context!,
            proposal.What.Source, decisions, context.Game, ct).ConfigureAwait(false);
        await SacrificeCostPrompt.ChooseForCostsAsync(proposal.Costs.Where(c => !ObjectPayment.ConsumesObjects(c)),
            proposal.Activator, proposal.What.Source, decisions, context.Game, ct).ConfigureAwait(false);
        context.Announcing.Dispose();
        return proposal with { ToPay = cost };
    }

    protected override ActivationProposal Paid(ActivationProposal proposal, PaymentReceipt receipt) =>
        proposal with { PaidObjects = receipt.PaidObjects };
}

/// <summary>CR 601.2i — the ability becomes activated: it is on the stack, and
/// what triggers on activating or targeting triggers. Nothing here can fail
/// the activation. The one place an activated ability is put on the stack.</summary>
internal sealed class BecomeActivated : IActivationStage
{
    public string Rule => "601.2i";

    /// <summary>The dry run: nothing here can fail the activation.</summary>
    public DryStep<ActivationProposal> DryRun(ActivationProposal proposal, ActivationDryContext context) => proposal;

    public Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        var onStack = proposal.What.ToStackObject(proposal);
        proposal.What.CountUse(context.Game);
        // CR 602.2b, 601.2c, 601.2i — on the stack, activated, and its targets
        // become targeted.
        Majik.Core.Stack.OntoTheStack.Put(context.Stack, onStack, context.Events, new AbilityActivatedEvent(onStack));
        context.Activated = true;
        proposal.What.Activated(proposal, onStack, context.Events);
        return Task.FromResult(proposal);
    }
}
