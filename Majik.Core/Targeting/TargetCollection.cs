using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;

namespace Majik.Core.Targeting;

/// <summary>
/// PLAN 01 (Slice E) — the single target-collection pipeline shared by the
/// spell-cast, activated-ability, and triggered-ability paths (CR 601.2c /
/// 602.2b / 603.3). For each <see cref="TargetRequest"/> in declaration order
/// it: evaluates each request's <see cref="TargetRequest.Spec"/> against
/// the live <see cref="GameContext"/>, swaps the merged pool in via
/// <see cref="TargetRequest.WithCandidates"/> and asks a
/// <see cref="Majik.Core.Decisions.ChooseTargets"/> decision, which judges the
/// answer (#4611).
///
/// <para>
/// Before this helper, the loop was copy-pasted three times
/// (<c>SpellCastFlow.CollectTargetsAsync</c>,
/// <c>ActivationPipeline</c>,
/// <c>TriggerManager.PutPendingTriggersOnStackAsync</c>) with subtly different
/// edges (min-cardinality throw only on the spell path; null-agent guard only
/// on the trigger path). Those edges are preserved here via the
/// <paramref name="throwOnInsufficient"/> flag and the nullable
/// <paramref name="agent"/>.
/// </para>
/// </summary>
public static class TargetCollection
{
    /// <summary>
    /// CR 601.2c — the candidates of request <paramref name="index"/> for which
    /// every later request keyed to it (<see cref="TargetRequest.ControlledByRequest"/>)
    /// still has its minimum of legal targets. When none qualifies the pool is
    /// returned unchanged (the spell is not castable, which the feasibility
    /// check and the cast already report).
    /// </summary>
    private static IReadOnlyList<object> OnlyCompletable(
        IReadOnlyList<object> live, IReadOnlyList<TargetRequest> requests, int index,
        GameContext ctx, TargetChooser who)
    {
        var dependents = requests
            .Where((r, j) => j > index && r.ControlledByRequest == index && r.MinTargets > 0)
            .Select(r => (Request: r, Pool: TargetEvaluator.Candidates(r.Spec, ctx, who)))
            .ToList();
        if (dependents.Count == 0) return live;
        var kept = live.Where(c =>
            ControllerNamedBy(c) is { } p
            && dependents.All(d => d.Pool.Count(o => o is Permanent perm
                && ReferenceEquals(perm.Controller ?? perm.Owner, p)) >= d.Request.MinTargets)).ToList();
        return kept.Count == 0 ? live : kept;
    }

    /// <summary>
    /// Collect targets for the supplied <paramref name="requests"/>.
    /// </summary>
    /// <param name="requests">Declared target requests, in order.</param>
    /// <param name="card">
    /// The source card, used only for the insufficient-targets error message
    /// (may be null on ability / trigger paths that don't carry one).
    /// </param>
    /// <param name="ctx">Live game context for candidate gathering + prompting.</param>
    /// <param name="agent">
    /// The choosing player's agent. When null (no agent registered for the
    /// controller — trigger path), every request resolves to an empty pick.
    /// </param>
    /// <param name="throwOnInsufficient">
    /// When true (casts, CR 601.2c, and activations, CR 602.2b) an agent that
    /// returns fewer than <see cref="TargetRequest.MinTargets"/> picks, or an
    /// illegal one, makes the action illegal: the method throws, and the caller
    /// reverses the action. When false (triggers, CR 603.3d) an answer that is
    /// not allowed is asked again, then completed from the pool
    /// (<see cref="Majik.Core.Decisions.ChooseTargets"/>).
    /// </param>
    /// <param name="labelSource">The source named on the prompt label
    /// ("Goblin Bombardment: any target"); legality reads the request's own
    /// description.</param>
    /// <param name="verb">"cast" or "activate", for the reversal message.</param>
    /// <param name="chooser">The player choosing (the caster, activator or
    /// trigger controller); defaults to <see cref="GameContext.Self"/>.</param>
    /// <param name="legalCounts">When given, receives each request's number of
    /// legal candidates, or -1 when its pool can't be known (CR 603.3d: a
    /// trigger with a required target and no legal choice is removed). On the
    /// trigger path a request that can't be met is not prompted.</param>
    /// <param name="requirementOffset">#4349 — the position of the first of
    /// <paramref name="requests"/> among all the target requirements being
    /// chosen, when a caller collects them a few at a time (a modal spell's
    /// chosen modes).</param>
    /// <param name="requirementTotal">#4349 — how many target requirements are
    /// being chosen in all; defaults to <paramref name="requests"/>' count. Both
    /// land on the prompted request's <see cref="TargetRequest.RequirementIndex"/>
    /// and <see cref="TargetRequest.RequirementCount"/>.</param>
    public static Task<List<IReadOnlyList<object>>> CollectAsync(
        IReadOnlyList<TargetRequest> requests,
        ICard? card,
        GameContext ctx,
        IPlayerAgent? agent,
        bool throwOnInsufficient = false,
        CancellationToken ct = default,
        Action<IReadOnlyList<IReadOnlyList<object>>>? onSlotChosen = null,
        object? labelSource = null,
        string verb = "cast",
        Majik.Core.Players.Player? chooser = null,
        List<int>? legalCounts = null,
        int requirementOffset = 0,
        int? requirementTotal = null,
        Majik.Core.Players.Player? thatPlayer = null,
        Func<object, bool>? payable = null,
        int? announcedX = null,
        Cards.ObjectRef? sourceObject = null) =>
        CollectCoreAsync(requests, card, ctx, agent is null ? null : Majik.Core.Decisions.AgentDecisions.Of(agent),
            offeredOnly: agent?.WantsSynthesizedTargetCandidates == true, throwOnInsufficient, ct, onSlotChosen,
            labelSource, verb, chooser, legalCounts, requirementOffset, requirementTotal, thatPlayer, payable, announcedX, sourceObject);

    /// <summary><see cref="CollectAsync"/> for card code and what resolves for
    /// it: <paramref name="chooser"/> is asked through
    /// <paramref name="decisions"/>, null when nobody answers for them.</summary>
    internal static Task<List<IReadOnlyList<object>>> CollectThroughAsync(
        IReadOnlyList<TargetRequest> requests,
        ICard? card,
        GameContext ctx,
        Majik.Core.Decisions.IDecisions? decisions,
        bool throwOnInsufficient,
        CancellationToken ct,
        Majik.Core.Players.Player chooser) =>
        CollectCoreAsync(requests, card, ctx, decisions,
            offeredOnly: decisions is not null && Majik.Core.Decisions.OfferedOnly.PicksOnlyFromOffered(decisions, chooser),
            throwOnInsufficient, ct, onSlotChosen: null, labelSource: null, verb: "cast", chooser, legalCounts: null,
            requirementOffset: 0, requirementTotal: null, thatPlayer: null, payable: null, announcedX: null, sourceObject: null);

    private static async Task<List<IReadOnlyList<object>>> CollectCoreAsync(
        IReadOnlyList<TargetRequest> requests,
        ICard? card,
        GameContext ctx,
        Majik.Core.Decisions.IDecisions? decisions,
        bool offeredOnly,
        bool throwOnInsufficient,
        CancellationToken ct,
        Action<IReadOnlyList<IReadOnlyList<object>>>? onSlotChosen,
        object? labelSource,
        string verb,
        Majik.Core.Players.Player? chooser,
        List<int>? legalCounts,
        int requirementOffset,
        int? requirementTotal,
        Majik.Core.Players.Player? thatPlayer,
        Func<object, bool>? payable,
        int? announcedX,
        Cards.ObjectRef? sourceObject)
    {
        var collected = new List<IReadOnlyList<object>>(requests?.Count ?? 0);
        if (requests == null || requests.Count == 0)
        {
            return collected;
        }

        // CR 109.5 / 603.3d — "you" and "an opponent" in a request are read
        // for the player choosing. The trigger drain's context is the active
        // player's, so a non-active player's trigger would otherwise offer
        // that player's pool (Seal Away flashed in on the opponent's turn),
        // and the resolution recheck (CR 608.2b) would then reject the pick.
        if (chooser is not null) ctx = ctx.AsSeenBy(chooser);

        foreach (var req in requests)
        {
            // #4601 — CR 601.2c / 602.2b / 603.3d: the candidates are the
            // request's spec evaluated by TargetEvaluator, the one evaluation
            // the dry run (TargetFeasibility) and the CR 608.2b recheck also
            // read: the objects its filter picks out (its own pool or gatherer,
            // or with neither the engine's reading of its phrase, #3667) that
            // this spell or ability can target (CR 115.4: hexproof, shroud,
            // protection from any quality of the source, #3982, #3892), of the
            // kind its phrase names (CR 115.1), not the spell itself (CR 115.5:
            // the cast path; a trigger's source card may legitimately be a
            // spell it targets) and, for "another", not the source. The prompt
            // offers exactly this pool, so it is also what a client highlights.
            // A pool the engine synthesized is marked so a bot applies its
            // label defaults within it.
            var spec = req.Spec;
            var who = new TargetChooser(
                chooser ?? ctx.Self, card ?? labelSource,
                SourceIsSpell: throwOnInsufficient && verb == "cast" && card != null, X: announcedX)
                { ThatPlayer = thatPlayer, SourceObject = sourceObject };
            var live = TargetEvaluator.Candidates(spec, ctx, who);
            var ownPoolEmpty = req.Filter is null
                ? req.LegalCandidates.Count == 0
                : req.ReadsItsPhrase;

            // CR 601.2c — "any other target": the earlier request's picks are
            // not candidates. With no pool of its own, the pool is the earlier
            // request's ("any other target" is any target).
            IReadOnlyList<object> earlier = Array.Empty<object>();
            if (req.DistinctFromRequest is { } other && other >= 0 && other < collected.Count)
            {
                earlier = collected[other];
                if (live.Count == 0) live = TargetEvaluator.Candidates(spec with { Filter = requests[other].Spec.Filter }, ctx, who);
                live = live.Where(c => !earlier.Contains(c)).ToList();
            }

            // CR 601.2c — "target creature that player controls": only the
            // permanents controlled by the earlier request's pick (a player,
            // or a planeswalker's controller) are candidates.
            if (req.ControlledByRequest is { } by && by >= 0 && by < collected.Count)
            {
                var controllers = collected[by].Select(ControllerNamedBy).Where(p => p != null).ToList();
                live = live.Where(c => c is Permanent perm
                    && controllers.Any(p => ReferenceEquals(perm.Controller ?? perm.Owner, p))).ToList();
            }

            // CR 601.2c (#3900) — a later request that names this pick's
            // controller ("target creature that player controls") needs a legal
            // choice of its own: offer only the picks it can be completed
            // for, so no seat proposes a player who controls no such creature.
            live = OnlyCompletable(live, requests, collected.Count, ctx, who);

            // CR 601.2f-h — a total that depends on the first target: only the
            // targets whose total can be paid, while there is one.
            if (payable is not null && collected.Count == 0 && live.Where(payable).ToList() is { Count: > 0 } affordable)
                live = affordable;

            // CR 601.2c / 602.2b — an agent that can only pick from the offered
            // pool can't answer a required request whose pool is too small: the
            // action is illegal, so reverse it now rather than raise a prompt
            // with no legal answer.
            if (throwOnInsufficient && offeredOnly
                && live.Count < req.MinTargets)
            {
                throw new InvalidOperationException(
                    $"Cannot {verb} {SourceName(card, labelSource)}: target request '{req.Description}' " +
                    $"needs {req.MinTargets} legal target(s); there are {live.Count} ({Rule(verb)}).");
            }

            // #3982 — the prompt offers exactly the filtered pool.
            var promptReq = ReferenceEquals(live, req.LegalCandidates)
                ? req
                : req.WithCandidates(live) with { CandidatesSynthesized = ownPoolEmpty && live.Count > 0 };
            if (labelSource != null) promptReq = promptReq.WithSourceLabel(labelSource);
            // #4349 — which requirement this prompt is, of how many (the
            // prompt's count shape; the minimum and maximum are the request's).
            promptReq = promptReq with
            {
                RequirementIndex = requirementOffset + collected.Count,
                RequirementCount = requirementTotal ?? requests.Count,
            };

            // A description the engine can't classify ("new target") with no
            // pool of its own: the pool can't be known.
            var poolUnknown = live.Count == 0 && ownPoolEmpty
                && TargetCandidateService.Classify(req.Description) == TargetCategory.None;
            var legalCount = poolUnknown ? -1 : live.Count;
            legalCounts?.Add(legalCount);
            // CR 603.3d — a trigger's required target with no legal choice: the
            // trigger is removed, so its controller is not asked.
            var cannotBeMet = !throwOnInsufficient && legalCount >= 0 && legalCount < req.MinTargets;

            // A remote seat's prompt with 0 candidates deadlocks its client
            // (#3495): no prompt then. A bot with an empty pool still guesses
            // from the label, and its guess is judged like any answer.
            var asked = decisions != null && !cannotBeMet && (live.Count > 0 || !offeredOnly);
            IReadOnlyList<object> picked = Array.Empty<object>();
            if (asked)
            {
                // #4611 — the decision carries the whole legality and judges
                // the answer: a cast or activation it does not allow is
                // reversed (CR 732.1), a trigger is asked again (CR 603.3d).
                picked = (await decisions!.Ask(
                    new Majik.Core.Decisions.ChooseTargets(
                        who.Controller,
                        new Majik.Core.Decisions.DecisionContext(
                            Majik.Core.Decisions.DecisionReason.Targets, promptReq.Description)
                        {
                            View = ctx,
                            Intent = promptReq.Intent,
                            SourceName = SourceName(card, labelSource),
                        },
                        promptReq)
                    {
                        MayBackOut = throwOnInsufficient,
                        Terms = new Majik.Core.Decisions.TargetTerms(spec, who)
                        {
                            PoolUnknown = poolUnknown,
                            Excluded = earlier,
                            OnIllegal = throwOnInsufficient
                                ? Majik.Core.Decisions.OnIllegalTargets.ReverseAction
                                : Majik.Core.Decisions.OnIllegalTargets.AskAgainThenFill,
                            Action = $"{verb} {SourceName(card, labelSource)}",
                            Rule = Rule(verb),
                        },
                    }, ct).ConfigureAwait(false)).ToList();
            }
            else if (throwOnInsufficient && req.MinTargets > 0)
            {
                throw new InvalidOperationException(
                    $"Cannot {verb} {SourceName(card, labelSource)}: target request '{req.Description}' " +
                    $"needs {req.MinTargets} and nobody can be asked ({Rule(verb)}).");
            }

            collected.Add(picked);
            // Progress for display (the spell-being-cast snapshot): the slots
            // chosen so far. Not read by rules code.
            onSlotChosen?.Invoke(collected.ToArray());
        }

        return collected;
    }

    // CR 115.7: a change must preserve relations between target requirements.
    internal static bool AllowsRelatedReplacement(IReadOnlyList<TargetRequest> requests,
        IReadOnlyList<IReadOnlyList<object>> chosen, int slot, int index, object replacement)
    {
        IEnumerable<object> Picks(int at) => at == slot
            ? chosen[at].Select((pick, i) => i == index ? replacement : pick) : chosen[at];
        for (var i = 0; i < Math.Min(requests.Count, chosen.Count); i++)
        {
            var request = requests[i];
            if (request.DistinctFromRequest is { } other && other < chosen.Count && (i == slot || other == slot)
                && Picks(i).Any(a => Picks(other).Any(b => Stack.StackEntry.SameTarget(a, b)))) return false;
            if (request.ControlledByRequest is { } by && by < chosen.Count && (i == slot || by == slot)
                && Picks(i).Any(pick => pick is not Permanent permanent ||
                    !Picks(by).Select(ControllerNamedBy).Contains(permanent.Controller ?? permanent.Owner))) return false;
        }
        return true;
    }

    private static string Rule(string verb) => verb == "activate" ? "CR 602.2b" : "CR 601.2c";

    /// <summary>
    /// #3982 — the objects of <paramref name="pool"/> that a spell or ability
    /// controlled by <paramref name="controller"/>, from
    /// <paramref name="source"/>, can target right now (CR 115.4: hexproof,
    /// shroud and protection; <see cref="TargetCandidateService.IsTargetableBy"/>).
    /// The one filter every target prompt's pool passes through; returns
    /// <paramref name="pool"/> itself when nothing is removed.
    /// </summary>
    public static IReadOnlyList<object> TargetableOnly(IReadOnlyList<object> pool, Majik.Core.Players.Player controller, object? source)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(controller);
        return pool.All(o => TargetCandidateService.IsTargetableBy(o, controller, source))
            ? pool
            : pool.Where(o => TargetCandidateService.IsTargetableBy(o, controller, source)).ToList();
    }

    private static string SourceName(ICard? card, object? labelSource) =>
        card?.Name ?? (labelSource as ICard)?.Name ?? "ability";

    /// <summary>
    /// CR 115 — resolve the live candidate pool for a single request: what its
    /// spec's filter picks out. A request that reads its phrase
    /// (<see cref="Players.Agents.TargetRequest.ReadsItsPhrase"/>) is read
    /// from the game only when <paramref name="synthesizeWhenEmpty"/> is true; the collection
    /// pipeline always asks for it, marking the pool
    /// <see cref="TargetRequest.CandidatesSynthesized"/> so a bot keeps its
    /// label defaults within it (#3667).
    /// </summary>
    /// <summary>The player a "that player" / "that planeswalker's controller"
    /// reference names: the player, or a planeswalker's controller.</summary>
    internal static Majik.Core.Players.Player? ControllerNamedBy(object pick) => pick switch
    {
        Majik.Core.Players.Player p => p,
        Permanent perm => perm.Controller ?? perm.Owner,
        _ => null,
    };

    internal static IReadOnlyList<object> ResolveLivePool(
        TargetRequest req, GameContext ctx, bool synthesizeWhenEmpty = true, object? source = null)
    {
        // #4601 — the request's filter (TargetRequest.Spec). #4131 review — a
        // request with its own filter says what it can target: nothing picked
        // is "nothing", not "anything the description's category names"
        // (Quicksand's "target attacking creature without flying" with no
        // creature attacking).
        if (!synthesizeWhenEmpty && req.ReadsItsPhrase) return req.LegalCandidates;
        return TargetEvaluator.Pool(req.Spec, ctx, new TargetChooser(ctx.Self, source));
    }
}
