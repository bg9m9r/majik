using Majik.Core.Game;
using Majik.Core.Players.Agents;

namespace Majik.Core.Targeting;

/// <summary>
/// CR 601.2c / 602.2b — can a spell or ability be announced at all, as far as
/// its targets go? A spell or ability that requires a target can be cast or
/// activated only if enough legal targets exist for each of its required
/// target requests. This answers existence only (it stops at the first
/// candidates it needs), using the same pools the cast flow prompts with
/// (<see cref="TargetCollection.ResolveLivePool"/>), so a legal-action list
/// built from it agrees with what the cast would accept. "Up to" requests
/// (minimum 0) need no candidate.
/// </summary>
public static class TargetFeasibility
{
    /// <summary>
    /// CR 601.2c / 700.2 — mirrors <c>SpellCastFlow.CollectTargetsAsync</c>:
    /// a modal spell needs <see cref="SpellDefinition.MinModes"/> modes whose
    /// own targets exist (each chosen mode demands its printed minimum); any
    /// other spell needs every request satisfied.
    /// </summary>
    public static bool HasLegalTargets(SpellDefinition definition, GameContext ctx, object? source = null, int? announcedX = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var requests = definition.TargetRequests;
        if (requests.Count == 0) return true;
        var modeCount = definition.Modes.Count;

        // The mode prompt's own per-mode reasons (SpellCastFlow.ModeUnavailableReasons),
        // so "castable" here and "choosable" on the mode prompt never disagree.
        if (modeCount > 0 && (requests.All(r => r.ModeIndex.HasValue) || requests.Count == modeCount))
        {
            var choosable = SpellCastFlow.ModeUnavailableReasons(definition, ctx, source)
                .Count(reason => reason == null);
            return choosable >= Math.Max(1, definition.MinModes);
        }

        return HasLegalTargets(requests, ctx, source, sourceIsSpell: true, announcedX: announcedX);
    }

    /// <summary>CR 601.2c / 602.2b — every request has at least its minimum
    /// number of legal candidates.</summary>
    /// <param name="source">The card of the spell, or the ability (or its source),
    /// whose qualities protection reads (CR 702.16b); null when unknown.</param>
    /// <param name="sourceIsSpell">The source is the card of a spell (CR 115.5).</param>
    public static bool HasLegalTargets(IReadOnlyList<TargetRequest> requests, GameContext ctx,
        object? source = null, bool sourceIsSpell = false, int? announcedX = null)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(ctx);
        var who = new TargetChooser(ctx.Self, source, sourceIsSpell, announcedX);
        IReadOnlyList<object> Candidates(TargetRequest r) => TargetEvaluator.Candidates(r.Spec, ctx, who);
        for (var i = 0; i < requests.Count; i++)
        {
            if (!Satisfiable(requests[i], ctx, who)) return false;
            // CR 601.2c — "any other target": this request's targets must
            // differ from the earlier request's, so together the two pools
            // need enough distinct objects for both minimums. With no pool of
            // its own the request uses the earlier one's, as the cast does.
            if (requests[i].DistinctFromRequest is { } other && other >= 0 && other < i
                && requests[i].MinTargets > 0)
            {
                var mine = Candidates(requests[i]);
                var theirs = Candidates(requests[other]);
                if (mine.Count == 0)
                    mine = TargetEvaluator.Candidates(requests[i].Spec with { Filter = requests[other].Spec.Filter }, ctx, who);
                var distinct = mine.Concat(theirs).Distinct(ReferenceEqualityComparer.Instance).Count();
                if (distinct < requests[i].MinTargets + requests[other].MinTargets) return false;
            }
            // CR 601.2c — "target creature that player controls": some legal
            // pick for the earlier request controls enough of this one's.
            if (requests[i].ControlledByRequest is { } by && by >= 0 && by < i && requests[i].MinTargets > 0)
            {
                var mine = Candidates(requests[i]);
                var theirs = Candidates(requests[by]);
                var any = theirs.Select(TargetCollection.ControllerNamedBy).Where(p => p != null).Any(p =>
                    mine.Count(c => c is Majik.Core.Cards.Permanent perm
                        && ReferenceEquals(perm.Controller ?? perm.Owner, p)) >= requests[i].MinTargets);
                if (!any) return false;
            }
        }
        return true;
    }

    private static bool Satisfiable(TargetRequest request, GameContext ctx, TargetChooser who)
    {
        if (request.MinTargets <= 0) return true;
        // An "any other target" request with no pool of its own borrows the
        // earlier request's; the pair check above covers it.
        if (request.DistinctFromRequest.HasValue) return true;
        // CR 115.3 — one request's targets are distinct objects, so the pool
        // must hold at least MinTargets of them.
        return TargetEvaluator.HasEnough(request.Spec, ctx, who);
    }
}