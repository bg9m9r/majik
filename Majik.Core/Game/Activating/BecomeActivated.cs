using Majik.Core.Game.Proposals;

namespace Majik.Core.Game.Activating;

/// <summary>CR 601.2h (<see cref="PayCostsStage{TProposal,TContext}"/>).</summary>
internal sealed class PayActivationCosts : PayCostsStage<ActivationProposal, ActivationStageContext>, IActivationStage;

/// <summary>CR 601.2i — the ability becomes activated: it is on the stack, and
/// what triggers on activating or targeting triggers. Nothing here can fail
/// the activation. The one place an activated ability is put on the stack.</summary>
internal sealed class BecomeActivated : IActivationStage
{
    public string Rule => "601.2i";

    public Task<ActivationProposal> RunAsync(ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        var onStack = proposal.What.ToStackObject(proposal);
        context.Stack.Push(onStack);
        context.Activated = true;
        proposal.What.CountUse(context.Game);
        proposal.What.Activated(proposal, onStack, context.Events);
        return Task.FromResult(proposal);
    }
}
