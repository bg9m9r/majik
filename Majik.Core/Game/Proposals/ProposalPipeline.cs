using Majik.Core.Events;
using Majik.Core.Players.Agents;

namespace Majik.Core.Game.Proposals;

/// <summary>What a stage works with: the game, who answers, and the journal.</summary>
internal record StageContext(
    Majik.Core.Stack.Stack Stack,
    IEventBus Events,
    GameContext Game,
    IPlayerAgent Agent,
    ProposalJournal Journal);

/// <summary>One lettered step of proposing a spell or an ability (CR 601.2,
/// 602.2).</summary>
internal interface IStage<TProposal, in TContext>
    where TContext : StageContext
{
    /// <summary>The rule the stage is, "601.2a" to "601.2i" or "602.2a".</summary>
    string Rule { get; }

    /// <summary>Does the step. Returns the proposal with the step's choices
    /// filled in; throws when the step cannot be completed
    /// (<see cref="CastCancelledException"/> when the player backed out).</summary>
    Task<TProposal> RunAsync(TProposal proposal, TContext context, CancellationToken ct);
}

/// <summary>
/// CR 601.2, 602.2b — a spell is cast and an ability is activated by the same
/// procedure: the stages run in order, and one that cannot be completed
/// reverses the whole proposal from the journal (CR 732.1). The one runner of
/// both (<see cref="Casting.CastPipeline"/>,
/// <see cref="Activating.ActivationPipeline"/>).
/// </summary>
internal static class ProposalPipeline
{
    /// <summary>Why the proposal cannot be completed now, or null: every
    /// step's dry run, in order.</summary>
    public static string? DryRun<TProposal, TDry>(
        IReadOnlyList<IDryStage<TProposal, TDry>> stages, TProposal proposal, TDry context)
    {
        foreach (var stage in stages)
        {
            var step = stage.DryRun(proposal, context);
            if (step.Refused is { } refused) return refused;
            proposal = step.Proposal;
        }
        return null;
    }

    /// <param name="happened">Whether the proposal has already happened (its
    /// object is on the stack): from then on nothing is reversed.</param>
    /// <param name="reversed">Told the proposal as far as it got, the rule of
    /// the stage that refused it, why, and what stays.</param>
    public static async Task<TProposal> RunAsync<TProposal, TContext>(
        IReadOnlyList<IStage<TProposal, TContext>> stages,
        TProposal proposal,
        TContext context,
        Func<bool> happened,
        Action<TProposal, string, Exception, IReadOnlyList<string>> reversed,
        CancellationToken ct)
        where TContext : StageContext
    {
        var rule = stages[0].Rule;
        try
        {
            foreach (var stage in stages)
            {
                rule = stage.Rule;
                proposal = await stage.RunAsync(proposal, context, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!happened())
        {
            var kept = context.Journal.Reverse();
            reversed(proposal, rule, ex, kept);
            throw;
        }
        return proposal;
    }
}
