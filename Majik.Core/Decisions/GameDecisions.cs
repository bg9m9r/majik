using Majik.Core.Payments;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Decisions;

// The decisions of the game's own procedure: priority, the mulligan, casting
// and combat. Each is shaped around today's request and answer types; steps
// 7.2, 7.4, 7.7 and 7.10 change the record, not the channel.

/// <summary>
/// CR 117 — the player has priority: pass, cast, activate or play a land. What
/// may be done is read from <see cref="DecisionContext.View"/>, as it is
/// today; the offer becomes data of this record with the dry-run offer of
/// step 7.7.
/// </summary>
public sealed record ChoosePriorityAction(Player For, DecisionContext Context)
    : Decision<PriorityAction>(For, Context)
{
    public override DecisionCheck Check(PriorityAction answer) =>
        answer is null ? DecisionCheck.Illegal("no action") : DecisionCheck.Legal;

    /// <summary>Passing is always legal (CR 117.3d).</summary>
    public override PriorityAction Fallback => PriorityAction.Pass;
}

/// <summary>CR 103.5 — keep this opening hand, or mulligan.</summary>
/// <param name="Hand">The hand looked at.</param>
/// <param name="MulligansTaken">The mulligans taken that cost a card.</param>
public sealed record ChooseMulligan(Player For, DecisionContext Context, IReadOnlyList<ICard> Hand, int MulligansTaken)
    : Decision<MulliganDecision>(For, Context)
{
    public override DecisionCheck Check(MulliganDecision answer) =>
        Enum.IsDefined(answer) ? DecisionCheck.Legal : DecisionCheck.Illegal("neither keep nor mulligan");

    public override MulliganDecision Fallback => MulliganDecision.Keep;
}

/// <summary>
/// CR 601.2c — the targets of a spell or ability, for one
/// <see cref="TargetRequest"/>. The candidates are the ones the request
/// offers: the engine evaluates what may be targeted once
/// (<c>TargetEvaluator</c>) and asks with exactly that pool, and the record
/// judges against it without evaluating again. A request that offers no
/// candidate is one a bot answers from its own reading of the board (it does
/// not ask for a pool, <c>IPlayerAgent.WantsSynthesizedTargetCandidates</c>),
/// so membership is judged only where a pool is offered. While the spell or
/// ability is only being announced (<see cref="MayBackOut"/>), naming fewer
/// targets than it needs is an answer: it backs the proposal out.
/// </summary>
public sealed record ChooseTargets(Player For, DecisionContext Context, TargetRequest Request)
    : Decision<IReadOnlyList<object>>(For, Context)
{
    /// <summary>CR 601.2c / 732.1 — the targets are part of a cast or
    /// activation that can still be reversed.</summary>
    public bool MayBackOut { get; init; }

    /// <summary>What may be targeted: the pool the request offers.</summary>
    public IReadOnlyList<object> Candidates() => Request.LegalCandidates ?? Array.Empty<object>();

    public override DecisionCheck Check(IReadOnlyList<object> answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        if (answer.Count > Request.MaxTargets)
            return DecisionCheck.Illegal($"{answer.Count} targets, at most {Request.MaxTargets}");
        // CR 601.2c — one instance of "target" takes the same object once.
        if (answer.Distinct(ReferenceEqualityComparer.Instance).Count() != answer.Count)
            return DecisionCheck.Illegal("the same target twice (CR 601.2c)");
        var pool = Candidates();
        if (pool.Count == 0) return DecisionCheck.Legal;
        if (!MayBackOut && answer.Count < Math.Min(Request.MinTargets, pool.Count))
            return DecisionCheck.Illegal($"{answer.Count} targets, at least {Request.MinTargets}");
        foreach (var target in answer)
        {
            if (!pool.Any(candidate => ReferenceEquals(candidate, target)))
                return DecisionCheck.Illegal("a target that is not a candidate");
        }
        return DecisionCheck.Legal;
    }

    /// <summary>Backing out where that is possible: no target is picked for a
    /// player who may still take the spell or ability back. Otherwise the
    /// fewest targets the request allows, the first candidates.</summary>
    public override IReadOnlyList<object> Fallback =>
        MayBackOut ? Array.Empty<object>() : Candidates().Take(Math.Max(0, Request.MinTargets)).ToList();
}

/// <summary>
/// CR 601.2g-h — how a cost is paid: answered with the engine's proposal, the
/// player's own plan, or a cancel.
/// </summary>
/// <param name="Request">The cost, what it is for and the proposal; it judges an answer (<see cref="PaymentRequest.Check"/>).</param>
public sealed record Pay(Player For, DecisionContext Context, PaymentRequest Request)
    : Decision<PaymentAnswer>(For, Context)
{
    public override DecisionCheck Check(PaymentAnswer answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        return Request.Check(answer) is { } problem
            ? DecisionCheck.Illegal(problem.Text)
            : DecisionCheck.Legal;
    }

    /// <summary>The engine's proposal where it has one; otherwise backing
    /// out, which is always allowed (CR 601.2, 732.1; a cost asked for while
    /// resolving is then not paid, CR 118.3).</summary>
    public override PaymentAnswer Fallback =>
        Request.AutoPayAvailable ? PaymentAnswer.Proposed : PaymentAnswer.Cancelled;
}

/// <summary>
/// CR 508.1 — the attackers and what each attacks, judged by the declaration's
/// <see cref="AttackRequest.Check"/>: restrictions, requirements and costs.
/// </summary>
/// <param name="Request">The declaration being asked for.</param>
public sealed record DeclareAttackers(Player For, DecisionContext Context, AttackRequest Request)
    : Decision<CombatPlan>(For, Context)
{
    /// <summary>The permanents that may be declared.</summary>
    public IReadOnlyList<Permanent> Eligible => Request.Eligible;

    public override DecisionCheck Check(CombatPlan answer)
    {
        if (answer?.Attackers is null) return DecisionCheck.Illegal("no answer");
        return Request.Check(answer) is { } problem ? DecisionCheck.Illegal(problem) : DecisionCheck.Legal;
    }

    /// <summary>The nearest legal declaration to the refused one.</summary>
    internal override CombatPlan Corrected(CombatPlan refused) =>
        refused?.Attackers is null ? Fallback : Request.Repair(refused);

    /// <summary>Only what must attack; usually no attack (CR 508.1d).</summary>
    public override CombatPlan Fallback => Request.Repair(CombatPlan.None);
}

/// <summary>
/// CR 509.1 — one defending player's blockers and what each blocks (CR 802.4),
/// judged by the declaration's <see cref="BlockRequest.Check"/>.
/// </summary>
/// <param name="Request">The declaration being asked for.</param>
public sealed record DeclareBlockers(Player For, DecisionContext Context, BlockRequest Request)
    : Decision<BlockPlan>(For, Context)
{
    /// <summary>The attacking permanents this player may block.</summary>
    public IReadOnlyList<Permanent> Attackers => Request.Attackers;

    /// <summary>The permanents that may be declared as blockers.</summary>
    public IReadOnlyList<Permanent> Eligible => Request.Eligible;

    public override DecisionCheck Check(BlockPlan answer)
    {
        if (answer?.Blockers is null) return DecisionCheck.Illegal("no answer");
        return Request.Check(answer) is { } problem ? DecisionCheck.Illegal(problem) : DecisionCheck.Legal;
    }

    /// <summary>The nearest legal declaration to the refused one.</summary>
    internal override BlockPlan Corrected(BlockPlan refused) =>
        refused?.Blockers is null ? Fallback : Request.Repair(refused);

    /// <summary>Only what must block; usually no block (CR 509.1c).</summary>
    public override BlockPlan Fallback => Request.Repair(BlockPlan.None);
}
