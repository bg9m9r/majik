using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Stack;
using Majik.Core.Targeting;

namespace Majik.Core.Decisions;

/// <summary>
/// CR 601.2c — the targets of a spell or ability, for one
/// <see cref="TargetRequest"/>, and the one judge of an answer to it (#4611).
/// The candidates are the ones the request offers: the engine evaluates what
/// may be targeted once (<see cref="TargetEvaluator"/>) and asks with exactly
/// that pool, and the record judges against it without evaluating again. The
/// rules a pool cannot say are read from the request itself, so every record
/// built over it agrees (a remote seat's prompt among them): the rider on the
/// targets together ("with different mana value", CR 601.2c) and a spell
/// copy's new targets, all or none (CR 707.10, 115.7).
///
/// <para><see cref="Terms"/> is what the engine knows beyond the offered pool.
/// Without it (an effect's own prompt, still asked through an agent front,
/// #4613) a request that offers no candidate is one a bot answers from its own
/// reading of the board, and membership is judged only where a pool is
/// offered.</para>
/// </summary>
public sealed record ChooseTargets(Player For, DecisionContext Context, TargetRequest Request)
    : Decision<IReadOnlyList<object>>(For, Context)
{
    /// <summary>CR 601.2c / 732.1 — the targets are part of a cast or
    /// activation that can still be reversed: naming fewer targets than it
    /// needs is an answer, and backs the proposal out.</summary>
    public bool MayBackOut { get; init; }

    /// <summary>The requirement being chosen for, where the engine asks for the
    /// targets of a spell or ability.</summary>
    public TargetTerms? Terms { get; init; }

    /// <summary>What may be targeted: the pool the request offers.</summary>
    public IReadOnlyList<object> Candidates() => Request.LegalCandidates ?? Array.Empty<object>();

    /// <summary>CR 113.7 / 603.3 — an ability on the stack is offered once per
    /// entry (<c>Stack.TargetableEntries</c>). A pick of the bare ability object
    /// names its topmost entry.</summary>
    internal override IReadOnlyList<object> Read(IReadOnlyList<object> answer)
    {
        var pool = Candidates();
        if (answer is null || !pool.OfType<StackEntry>().Any()) return answer!;
        return answer.Select(p => p is IStackObject and not StackEntry && !Offered(pool, p)
                && pool.OfType<StackEntry>().LastOrDefault(e => ReferenceEquals(e.Object, p)) is { } entry
            ? entry
            : p).ToList();
    }

    public override DecisionCheck Check(IReadOnlyList<object> answer)
    {
        if (answer is null) return DecisionCheck.Illegal("no answer");
        if (answer.Count > Request.MaxTargets)
            return DecisionCheck.Illegal($"{answer.Count} targets, at most {Request.MaxTargets}");
        if (answer.Any(target => target is null)) return DecisionCheck.Illegal("a target that is nothing");
        // CR 601.2c — one instance of "target" takes the same object once.
        if (answer.Distinct(ReferenceEqualityComparer.Instance).Count() != answer.Count)
            return DecisionCheck.Illegal("the same target twice (CR 601.2c)");
        // CR 601.2c — "any other target": not one the other requirement took.
        if (Terms is { } terms && answer.Any(terms.Excluded.Contains))
            return DecisionCheck.Illegal($"target request '{terms.Spec.Description}' must be a different target");
        var pool = Candidates();
        // CR 601.2c / 115.1 — each target is legal on its own.
        if (answer.FirstOrDefault(target => !LegalAlone(pool, target)) is { } bad)
        {
            return DecisionCheck.Illegal(Terms is null
                ? "a target that is not a candidate"
                : $"{Describe(bad)} is not a legal target for '{Terms.Spec.Description}'");
        }
        // #4369 — CR 601.2c: a rider on the targets together.
        if (!ReferenceEquals(TogetherLegal(answer), answer))
        {
            return DecisionCheck.Illegal(
                $"the targets for '{Terms?.Spec.Description ?? Request.Description}' break its rider on the targets together");
        }
        // CR 707.10 / 115.7 — the number of targets of a copy is copied: new
        // targets for the whole slot, or none to keep the original's.
        if (Request.CopyRetarget is not null && answer.Count != 0 && answer.Count != Request.MaxTargets)
            return DecisionCheck.Illegal($"{answer.Count} new targets, either none or {Request.MaxTargets} (CR 707.10)");
        if (pool.Count > 0 && !MayBackOut && answer.Count < Math.Min(Request.MinTargets, TogetherLegal(pool).Count))
            return DecisionCheck.Illegal($"{answer.Count} targets, at least {Request.MinTargets}");
        return DecisionCheck.Legal;
    }

    /// <summary>Backing out where that is possible: no target is picked for a
    /// player who may still take the spell or ability back. Otherwise the
    /// fewest targets the request allows, the first candidates.</summary>
    public override IReadOnlyList<object> Fallback =>
        MayBackOut ? Array.Empty<object>() : Filled([], Request.MinTargets);

    /// <summary>CR 603.3d — a triggered ability's controller chooses legal
    /// targets when there are any: the seat is asked once more.</summary>
    internal override int AsksAgain =>
        Terms?.OnIllegal == OnIllegalTargets.AskAgainThenFill && Candidates().Count > 0 ? 1 : 0;

    /// <summary>
    /// What follows an answer that is not allowed. A cast or activation is
    /// illegal and is reversed (CR 732.1), whatever its minimum. A triggered
    /// ability keeps the legal targets named and the rest are filled from the
    /// pool, so it still has its targets (CR 603.3d). Otherwise the fallback.
    /// </summary>
    internal override IReadOnlyList<object> Corrected(IReadOnlyList<object> refused)
    {
        switch (Terms?.OnIllegal)
        {
            case OnIllegalTargets.ReverseAction:
                throw Reversed(Check(refused).Problem!);
            case OnIllegalTargets.AskAgainThenFill:
                var pool = Candidates();
                var kept = TogetherLegal((refused ?? [])
                    .Where(t => t is not null && !Terms.Excluded.Contains(t) && LegalAlone(pool, t))
                    .Distinct()
                    .Take(Request.MaxTargets)
                    .ToList());
                return Filled(kept, Math.Max(Request.MinTargets, 1));
            default:
                return Fallback;
        }
    }

    /// <summary>CR 601.2c / 602.2b — a cast or activation without the targets
    /// it needs is reversed.</summary>
    internal override IReadOnlyList<object> Accepted(IReadOnlyList<object> answer) =>
        Terms?.OnIllegal == OnIllegalTargets.ReverseAction && answer.Count < Request.MinTargets
            ? throw Reversed(
                $"target request '{Terms.Spec.Description}' needs {Request.MinTargets}, agent provided {answer.Count}")
            : answer;

    private InvalidOperationException Reversed(string problem) =>
        new($"Cannot {Terms!.Action}: {problem} ({Terms.Rule}).");

    /// <summary>Every candidate passed <see cref="TargetEvaluator"/> when the
    /// pool was made. With no pool: a pool that cannot be known leaves each
    /// pick its own check, and a known empty one admits nothing.</summary>
    private bool LegalAlone(IReadOnlyList<object> pool, object target)
    {
        if (pool.Count > 0) return Offered(pool, target);
        return Terms is null || (Terms.PoolUnknown && TargetEvaluator.Admits(Terms.Spec, target, Terms.Chooser));
    }

    private static bool Offered(IReadOnlyList<object> pool, object target) =>
        pool.Any(c => ReferenceEquals(c, target) || (c is StackEntry && c.Equals(target)));

    /// <summary><paramref name="targets"/> itself when the rider on the targets
    /// together allows them all.</summary>
    private IReadOnlyList<object> TogetherLegal(IReadOnlyList<object> targets) =>
        TogetherLegal(targets, Terms?.Spec.Description ?? Request.Description);

    // The same group rider judges an answer (CR 601.2c) and a replacement (CR 115.7).
    internal static IReadOnlyList<object> TogetherLegal(IReadOnlyList<object> targets, string description) =>
        TargetCandidateService.WithoutSetRiderRepeats(targets, description);

    /// <summary><paramref name="kept"/>, then candidates in pool order until
    /// there are <paramref name="count"/> or no more can be taken.</summary>
    private IReadOnlyList<object> Filled(IReadOnlyList<object> kept, int count)
    {
        var filled = kept.ToList();
        foreach (var candidate in Candidates())
        {
            if (filled.Count >= count || filled.Count >= Request.MaxTargets) break;
            if (filled.Contains(candidate)) continue;
            filled.Add(candidate);
            if (!ReferenceEquals(TogetherLegal(filled), filled)) filled.RemoveAt(filled.Count - 1);
        }
        return filled;
    }

    private static string Describe(object o) => o switch
    {
        Spells.ISpell s => $"the spell {s.Card.Name}",
        Abilities.ITriggeredAbility t => $"a triggered ability of {(t.Source as ICard)?.Name ?? "a source"}",
        Abilities.IActivatedAbility a => $"an activated ability of {(a.Source as ICard)?.Name ?? "a source"}",
        ICard c => c.Name,
        Player p => p.Name,
        _ => o.GetType().Name,
    };
}

/// <summary>
/// The requirement a <see cref="ChooseTargets"/> chooses for, beyond the pool
/// its request offers.
/// </summary>
/// <param name="Spec">The requirement as declared (the prompt's wording may add
/// the source's name).</param>
/// <param name="Chooser">Who chooses and for what spell or ability.</param>
public sealed record TargetTerms(TargetSpec Spec, TargetChooser Chooser)
{
    /// <summary>No pool can be worked out (a phrase the engine cannot classify,
    /// with no pool of its own): each pick is judged on its own
    /// (<see cref="TargetEvaluator.Admits"/>). Otherwise the offered pool is
    /// all that may be chosen, also when it is empty.</summary>
    public bool PoolUnknown { get; init; }

    /// <summary>CR 601.2c — the targets of the requirement this one's must
    /// differ from ("any other target").</summary>
    public IReadOnlyList<object> Excluded { get; init; } = Array.Empty<object>();

    /// <summary>What an answer that is not allowed leads to.</summary>
    public OnIllegalTargets OnIllegal { get; init; }

    /// <summary>The action a reversal refuses, and its rule ("cast Shock",
    /// "CR 601.2c").</summary>
    public string Action { get; init; } = string.Empty;

    public string Rule { get; init; } = string.Empty;
}

/// <summary>What follows targets that are not allowed.</summary>
public enum OnIllegalTargets
{
    /// <summary>The decision's fallback.</summary>
    TakeFallback,

    /// <summary>CR 732.1 — the cast or activation is reversed.</summary>
    ReverseAction,

    /// <summary>CR 603.3d — a triggered ability: ask again, then keep the legal
    /// targets and fill the rest.</summary>
    AskAgainThenFill,
}
