using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Combat.Declarations;

/// <summary>
/// What a stage of a declaration works with: the declaring player, who answers
/// for them, and what the declaration has done that a reversal takes back
/// (CR 732.1).
/// </summary>
internal sealed class DeclarationContext(
    Player player, IPlayerAgent agent, GameContext view, ContinuousEffectsService effects, IEventBus events)
{
    private readonly List<Permanent> _held = new();

    public Player Player { get; } = player;
    public IPlayerAgent Agent { get; } = agent;
    public GameContext View { get; } = view;
    public ContinuousEffectsService Effects { get; } = effects;
    public IEventBus Events { get; } = events;
    public bool RequiresReview =>
        (Player.Game?.Services.Decisions.Policy ?? DecisionPolicy.Default).For(Agent.Kind).RequiresCorrection;

    public Task<TAnswer> ChooseAsync<TAnswer>(Decision<TAnswer> decision, string? reviewReason, CancellationToken ct)
    {
        if (reviewReason is null) return AgentDecisions.Of(Agent).Ask(decision, ct);
        var channel = Player.Game?.Services.Decisions ?? DecisionChannel.OfNoGame();
        return channel.ReviewOf(Agent, decision, reviewReason, ct);
    }

    /// <summary>CR 508.1f — <paramref name="permanent"/> is tapped by being
    /// declared; <see cref="ReleaseHeld"/> takes it back.</summary>
    public void HoldTapped(Permanent permanent)
    {
        if (permanent.IsTapped) return;
        permanent.HoldTapped();
        _held.Add(permanent);
    }

    /// <summary>Takes back every tap the declaration holds.</summary>
    public void ReleaseHeld()
    {
        foreach (var permanent in _held) permanent.ReverseTap();
        _held.Clear();
    }

    /// <summary>
    /// CR 508.1i-j, 509.1e-f — pays a declaration's total cost, once: the
    /// player agrees to it, activates mana abilities and pays all of it
    /// through <see cref="Payment"/>. A declined, cancelled or failed payment
    /// reverses the declaration.
    /// </summary>
    public async Task PayAsync(ManaCost cost, string question, string what, ICard source, string rule, CancellationToken ct)
    {
        // The cost is no spell's and no ability's, so mana with a spend
        // restriction does not pay it (CR 106.6).
        var total = TotalCost.OfMana(cost, ManaSpendContext.None, what: what);
        var payment = new PaymentContext(Player, Effects, Events);
        var unpaid = new DeclarationReversedException(rule, $"{cost.ToBraceString()} to {what} was not paid");
        if (!Payment.IsPayable(total, payment)
            || !await AgentDecisions.Of(Agent).Ask(new YesNo(
                Player,
                new DecisionContext(DecisionReason.DeclarationCost, question) { View = View, SourceName = source.Name }),
                ct).ConfigureAwait(false))
            throw unpaid;

        var receipt = await Payment.PayAsync(total, payment, source, Majik.Core.Decisions.AgentDecisions.Of(Agent), View, ct).ConfigureAwait(false);
        if (receipt is { Paid: true }) return;
        // CR 732.1 — the mana abilities activated for it are reversed.
        if (receipt is { Reversed: false, Mana: { } mana }) mana.Reverse();
        throw unpaid;
    }
}

/// <summary>One step of CR 508.1 or 509.1.</summary>
internal interface IDeclarationStage<TProposal>
{
    /// <summary>The rule the stage is.</summary>
    string Rule { get; }

    /// <summary>Does the step. Returns the proposal with the step's part
    /// filled in; throws <see cref="DeclarationReversedException"/> when the
    /// step cannot be completed.</summary>
    Task<TProposal> RunAsync(TProposal proposal, DeclarationContext context, CancellationToken ct);

    /// <summary>Only choosing changes during review. The other stages still run normally.</summary>
    Task<TProposal> ReviewAsync(TProposal proposal, DeclarationContext context, string reason, CancellationToken ct) =>
        RunAsync(proposal, context, ct);
}

/// <summary>CR 732.1 — a declaration that cannot be completed.</summary>
internal sealed class DeclarationReversedException(string rule, string reason) : Exception(reason)
{
    public string Rule { get; } = rule;
}

/// <summary>
/// Runs a declaration's stages. One that cannot be completed is reversed (the
/// game is as it was before it, CR 732.1) and the player declares again.
/// </summary>
internal static class DeclarationPipeline
{
    /// <summary>After this many reversals, propose the cost-free declaration.
    /// Interactive seats must submit a declaration before it can stand.</summary>
    internal const int MaxReversals = 8;

    /// <param name="propose">A fresh proposal, or the cost-free declaration
    /// when a non-interactive seat reaches its last try.</param>
    public static async Task<TProposal> RunAsync<TProposal>(
        IReadOnlyList<IDeclarationStage<TProposal>> stages,
        Func<bool, TProposal> propose,
        DeclarationContext context,
        CancellationToken ct)
    {
        var reversals = 0;
        var takeRepair = false;
        string? reviewReason = null;
        while (true)
        {
            try
            {
                var proposal = propose(takeRepair);
                foreach (var stage in stages)
                    proposal = await (reviewReason is null ? stage.RunAsync(proposal, context, ct)
                        : stage.ReviewAsync(proposal, context, reviewReason, ct)).ConfigureAwait(false);
                return proposal;
            }
            catch (DeclarationReversedException reversed) when (!takeRepair)
            {
                context.ReleaseHeld();
                context.Events.Publish(new DeclarationReversedEvent(context.Player, reversed.Rule, reversed.Message));
                var reason = $"{reversed.Message} (CR {reversed.Rule}, 732.1).";
                reversals = Math.Min(reversals + 1, MaxReversals);
                if (reversals >= MaxReversals && context.RequiresReview)
                {
                    reviewReason = reason;
                }
                else
                {
                    context.Agent.NotifyActionReversed($"{reason} Declare again.");
                    takeRepair = reversals >= MaxReversals;
                }
            }
            catch
            {
                context.ReleaseHeld();
                throw;
            }
        }
    }

    /// <summary>A declaration the check stage received illegal. The channel
    /// judged the answer with the same function, so this is an engine defect:
    /// reported, and the nearest legal declaration stands.</summary>
    public static void ReportDefect(Player player, string reason) =>
        EngineDiagnostics.Report(
            new InvalidOperationException(reason),
            $"{player.Name}: an illegal combat declaration passed the decisions channel");
}
