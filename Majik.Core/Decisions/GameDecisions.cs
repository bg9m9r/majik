using Majik.Core.Cards;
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
/// CR 601.2g-h — the mana sources that pay <paramref name="Cost"/>. Becomes a
/// payment plan with step 7.2.
/// </summary>
/// <param name="Subject">What the mana pays for, and how an answer is judged; null where the asking code does not say.</param>
public sealed record Pay(Player For, DecisionContext Context, ManaCost Cost, ManaPaymentSubject? Subject = null)
    : Decision<ManaPayment>(For, Context)
{
    public override DecisionCheck Check(ManaPayment answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        if (answer.IsCancelled) return DecisionCheck.Legal;
        return Subject?.Refusal?.Invoke(answer) is { } problem
            ? DecisionCheck.Illegal(problem.Text)
            : DecisionCheck.Legal;
    }

    /// <summary>The payment the engine makes itself where that pays the cost;
    /// otherwise backing out, which is always allowed (CR 601.2, 732.1; a cost
    /// asked for while resolving is then not paid, CR 118.3).</summary>
    public override ManaPayment Fallback =>
        Subject is { AutoPayAvailable: true } && Check(ManaPayment.Empty).IsLegal
            ? ManaPayment.Empty
            : ManaPayment.Cancelled;
}

/// <summary>
/// CR 508.1 — the attackers and what each attacks. What a creature may
/// attack, and what must attack, is combat's to enforce until the staged
/// declaration of step 7.10 puts it on this record.
/// </summary>
/// <param name="Eligible">The permanents that may be declared.</param>
public sealed record DeclareAttackers(Player For, DecisionContext Context, IReadOnlyList<Permanent> Eligible)
    : Decision<CombatPlan>(For, Context)
{
    public override DecisionCheck Check(CombatPlan answer)
    {
        if (answer?.Attackers is null) return DecisionCheck.Illegal("no answer");
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        foreach (var declared in answer.Attackers)
        {
            if (!Eligible.Any(e => ReferenceEquals(e, declared.Attacker)))
                return DecisionCheck.Illegal($"{declared.Attacker?.Name} may not attack");
            if (!seen.Add(declared.Attacker))
                return DecisionCheck.Illegal($"{declared.Attacker.Name} is declared twice");
        }
        return DecisionCheck.Legal;
    }

    /// <summary>Which of the declared creatures may attack is combat's to
    /// judge until step 7.10 (#4607): <c>CombatFlow</c> refuses the ones that
    /// may not, says so and keeps the rest. The channel holds the answer only
    /// to being one.</summary>
    internal override DecisionCheck AtTheChannel(CombatPlan answer) =>
        answer?.Attackers is null ? Check(answer!) : DecisionCheck.Legal;

    /// <summary>No attack.</summary>
    public override CombatPlan Fallback => CombatPlan.None;
}

/// <summary>
/// CR 509.1 — the blockers and what each blocks. One declaration per
/// defending player (CR 802.4); what may block what is combat's to enforce
/// until step 7.10.
/// </summary>
/// <param name="Attackers">The attacking permanents.</param>
/// <param name="Eligible">The permanents that may be declared as blockers.</param>
public sealed record DeclareBlockers(
    Player For, DecisionContext Context, IReadOnlyList<Permanent> Attackers, IReadOnlyList<Permanent> Eligible)
    : Decision<BlockPlan>(For, Context)
{
    public override DecisionCheck Check(BlockPlan answer)
    {
        if (answer?.Blockers is null) return DecisionCheck.Illegal("no answer");
        foreach (var declared in answer.Blockers)
        {
            if (!Eligible.Any(e => ReferenceEquals(e, declared.Blocker)))
                return DecisionCheck.Illegal($"{declared.Blocker?.Name} may not block");
            if (!Attackers.Any(a => ReferenceEquals(a, declared.Attacker)))
                return DecisionCheck.Illegal($"{declared.Attacker?.Name} is not attacking");
        }
        return DecisionCheck.Legal;
    }

    /// <summary>As for the attack: <c>CombatFlow</c> judges the blocks until
    /// step 7.10 (#4607).</summary>
    internal override DecisionCheck AtTheChannel(BlockPlan answer) =>
        answer?.Blockers is null ? Check(answer!) : DecisionCheck.Legal;

    /// <summary>No block.</summary>
    public override BlockPlan Fallback => BlockPlan.None;
}
