namespace Majik.Core.Game.Proposals;

/// <summary>
/// What a step's dry run found (CR 601.2, 602.2): the proposal with the least
/// the step can be completed with, or why no answer completes it. A dry run
/// asks nobody and leaves the game as it was.
/// </summary>
internal readonly record struct DryStep<TProposal>(TProposal Proposal, string? Refused)
{
    public static implicit operator DryStep<TProposal>(TProposal proposal) => new(proposal, null);
}

/// <summary>
/// A lettered step that can be run dry, which is the offer: whether it has a
/// legal answer now. A rule that can refuse the live step is asked here, by the
/// same code.
/// </summary>
internal interface IDryStage<TProposal, in TDry>
{
    DryStep<TProposal> DryRun(TProposal proposal, TDry context);
}
