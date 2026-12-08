using Majik.Core.Domain.DomainEvents;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Events;
using Majik.Core.Game.Proposals;
using Majik.Core.Players.Agents;

namespace Majik.Core.Game.Activating;

/// <summary>What an activation stage works with: the shared
/// <see cref="StageContext"/> and the announcement window.</summary>
/// <param name="Announcing">Open while the player can still cancel at the
/// announcement's prompts (<see cref="GameContext.ActivatingPlayer"/>).</param>
internal sealed record ActivationStageContext(
    Majik.Core.Stack.Stack Stack,
    IEventBus Events,
    GameContext Game,
    IPlayerAgent Agent,
    ProposalJournal Journal,
    IDisposable Announcing) : StageContext(Stack, Events, Game, Agent, Journal)
{
    /// <summary>The ability is on the stack: nothing is reversed from here.</summary>
    public bool Activated { get; set; }
}

/// <summary>
/// CR 602.2 — activating an ability is these steps, in this order, run as a
/// spell's are (<see cref="ProposalPipeline"/>). The only way an activated or
/// loyalty ability is activated; mana abilities do not use the stack and are
/// not proposals (CR 605.3).
/// </summary>
internal static class ActivationPipeline
{
    public static IReadOnlyList<IActivationStage> Stages { get; } =
    [
        new ProposeTheAbility(),            // 602.2a
        new AnnounceActivationChoices(),    // 601.2b
        new ChooseActivationTargets(),      // 601.2c
        new DivideActivationAmongTargets(), // 601.2d
        new CheckActivationLegality(),      // 601.2e
        new DetermineActivationCost(),      // 601.2f
        new ActivationManaAbilities(),      // 601.2g
        new PayActivationCosts(),           // 601.2h
        new BecomeActivated(),              // 601.2i
    ];

    /// <summary>
    /// True when the ability is on the stack. False when the activation turned
    /// out illegal: it is reversed and the player told why (CR 732.1).
    /// </summary>
    /// <exception cref="CastCancelledException">The player backed out; the
    /// activation is reversed.</exception>
    public static async Task<bool> RunAsync(
        ActivationProposal proposal, ActivationStageContext context, CancellationToken ct)
    {
        var refusedAt = string.Empty;
        var manaReversed = false;
        try
        {
            await ProposalPipeline.RunAsync(
                Stages, proposal, context,
                happened: () => context.Activated,
                reversed: (refused, rule, ex, kept) =>
                {
                    refusedAt = rule;
                    manaReversed = refused.Mana is { IsEmpty: false } && kept.Count == 0;
                    context.Events.Publish(new ActivationReversedEvent(
                        refused.What.Source, refused.Activator, rule, ex.Message, kept));
                },
                ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (!context.Activated
            && ex is (InvalidOperationException or InvalidPlayerActionException) and not CastCancelledException)
        {
            context.Agent.NotifyActionReversed(refusedAt is "601.2g" or "601.2h"
                ? $"Cannot activate {proposal.What.SourceName}: the activation was illegal" +
                    (manaReversed ? "; the mana abilities activated for it were reversed (CR 732.1)." : " (CR 732.1).")
                : ex.Message);
            return false;
        }
    }
}
