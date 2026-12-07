using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;

namespace Majik.Core.Targeting;

/// <summary>
/// PLAN 01 (Slice E) — the single target-collection pipeline shared by the
/// spell-cast, activated-ability, and triggered-ability paths (CR 601.2c /
/// 602.2b / 603.3). For each <see cref="TargetRequest"/> in declaration order
/// it: resolves any lazy <see cref="TargetRequest.CandidateGatherer"/> against
/// the live <see cref="GameContext"/>, swaps the merged pool in via
/// <see cref="TargetRequest.WithCandidates"/>, prompts the agent through
/// <see cref="IPlayerAgent.ChooseTargetsAsync"/>, and (optionally) enforces the
/// request's minimum cardinality.
///
/// <para>
/// Before this helper, the loop was copy-pasted three times
/// (<c>SpellCastFlow.CollectTargetsAsync</c>,
/// <c>AbilityActivationFlow.ActivateAsync</c>,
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
        GameContext ctx, Majik.Core.Players.Player chooser, object? source)
    {
        var dependents = requests
            .Where((r, j) => j > index && r.ControlledByRequest == index && r.MinTargets > 0)
            .Select(r => (Request: r, Pool: TargetableOnly(ResolveLivePool(r, ctx, synthesizeWhenEmpty: true), chooser, source)))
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
    /// reverses the action. When false (triggers, CR 603.3d) an illegal pick is
    /// dropped and an under-filled pick is accepted as-is.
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
    public static async Task<List<IReadOnlyList<object>>> CollectAsync(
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
        int? requirementTotal = null)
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
            // Resolve any lazy CandidateGatherer against the live ctx. When the
            // card ships NO machine-readable pool, the central
            // TargetCandidateService fills it from the description's category
            // (see ResolveLivePool). That pool is offered to, and every choice
            // checked against, for every seat kind (#3667); a synthesized pool
            // is marked so a bot applies its label defaults within it.
            var live = ResolveLivePool(req, ctx, synthesizeWhenEmpty: true);
            var ownPoolEmpty = req.ResolveCandidates(ctx).Count == 0;
            // #3982 — CR 115.4 / 702.11b / 702.18a / 702.16b: the prompt offers
            // only objects this spell or ability can target (hexproof, shroud,
            // protection from any quality of the source), whatever pool the request
            // brought. One filter for every target prompt.
            // The source is the spell's card, or the ability (labelSource)
            // whose own source protection reads (#3892).
            live = TargetableOnly(live, chooser ?? ctx.Self, card ?? labelSource);

            // CR 115.5 — a spell can't target itself (the cast path: a
            // trigger's source card may legitimately be a spell it targets).
            var castSelf = throwOnInsufficient && verb == "cast" ? card : null;
            if (castSelf != null && live.Any(o => o is Majik.Core.Spells.ISpell s && ReferenceEquals(s.Card, castSelf)))
            {
                live = live.Where(o => !(o is Majik.Core.Spells.ISpell s && ReferenceEquals(s.Card, castSelf))).ToList();
            }

            // "another target …" — the source of an activated or triggered
            // ability is not a candidate for its own "another" request.
            var source = card ?? labelSource;
            var excludeSource = source != null && AnotherRx.IsMatch(req.Description ?? string.Empty);
            if (excludeSource) live = live.Where(o => !ReferenceEquals(o, source)).ToList();

            // CR 601.2c — "any other target": the earlier request's picks are
            // not candidates. With no pool of its own, the pool is the earlier
            // request's ("any other target" is any target).
            IReadOnlyList<object> earlier = Array.Empty<object>();
            if (req.DistinctFromRequest is { } other && other >= 0 && other < collected.Count)
            {
                earlier = collected[other];
                if (live.Count == 0) live = ResolveLivePool(requests[other], ctx, synthesizeWhenEmpty: true);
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
            live = OnlyCompletable(live, requests, collected.Count, ctx, chooser ?? ctx.Self, card ?? labelSource);

            // CR 601.2c / 602.2b — an agent that can only pick from the offered
            // pool can't answer a required request whose pool is too small: the
            // action is illegal, so reverse it now rather than raise a prompt
            // with no legal answer.
            if (throwOnInsufficient && agent is { WantsSynthesizedTargetCandidates: true }
                && live.Count < req.MinTargets)
            {
                throw new InvalidOperationException(
                    $"Cannot {verb} {SourceName(card, labelSource)}: target request '{req.Description}' " +
                    $"needs {req.MinTargets} legal target(s); there are {live.Count} ({Rule(verb)}).");
            }

            // #3982 — the prompt offers exactly the filtered pool.
            var promptReq = ReferenceEquals(live, req.LegalCandidates) && req.CandidateGatherer is null
                ? req
                : req.OfferOnly(live) with { CandidatesSynthesized = ownPoolEmpty && live.Count > 0 };
            if (labelSource != null) promptReq = promptReq.WithSourceLabel(labelSource);
            // #4349 — which requirement this prompt is, of how many (the
            // prompt's count shape; the minimum and maximum are the request's).
            promptReq = promptReq with
            {
                RequirementIndex = requirementOffset + collected.Count,
                RequirementCount = requirementTotal ?? requests.Count,
            };

            var choosingPlayer = chooser ?? ctx.Self;
            var pool = live;
            // A description the engine can't classify ("new target") with no
            // pool of its own: the pool can't be known, only the kind check runs.
            var poolUnknown = pool.Count == 0 && ownPoolEmpty
                && TargetCandidateService.Classify(req.Description) == TargetCategory.None;
            bool Legal(object p) =>
                (poolUnknown || pool.Contains(p))
                && !(castSelf != null && p is Majik.Core.Spells.ISpell self && ReferenceEquals(self.Card, castSelf))
                && TargetCandidateService.IsLegalChoice(p, req.Description, choosingPlayer);
            var legalCount = poolUnknown ? -1 : pool.Count(Legal);
            legalCounts?.Add(legalCount);
            // CR 603.3d — a trigger's required target with no legal choice: the
            // trigger is removed, so its controller is not asked.
            var cannotBeMet = !throwOnInsufficient && legalCount >= 0 && legalCount < req.MinTargets;

            // A remote seat's prompt with 0 candidates deadlocks its client
            // (#3495): no prompt then. A bot with an empty pool still guesses
            // from the label, and its guess is checked below.
            var asked = agent != null && !cannotBeMet && (live.Count > 0 || !agent.WantsSynthesizedTargetCandidates);
            var picked = asked
                ? await agent!.ChooseTargetsAsync(ctx, promptReq, ct).ConfigureAwait(false)
                : (IReadOnlyList<object>)Array.Empty<object>();

            // CR 113.7 / 603.3 — an ability on the stack is offered once per
            // entry (Stack.TargetableEntries). A pick of the bare ability object
            // names its topmost entry.
            picked = picked.Select(p => p is Majik.Core.Stack.IStackObject and not Majik.Core.Stack.StackEntry
                        && !live.Contains(p)
                        && live.OfType<Majik.Core.Stack.StackEntry>().LastOrDefault(e => ReferenceEquals(e.Object, p)) is { } entry
                    ? entry
                    : p).ToList();

            if (earlier.Count > 0 && picked.Any(earlier.Contains))
            {
                if (throwOnInsufficient)
                {
                    throw new InvalidOperationException(
                        $"Cannot {verb} {SourceName(card, labelSource)}: target request " +
                        $"'{req.Description}' must be a different target ({Rule(verb)}).");
                }
                picked = picked.Where(p => !earlier.Contains(p)).ToList();
            }

            // CR 601.2c / 602.2b / 115.1 — every chosen target must be legal
            // for its request: of the kind the request names (a spell for
            // "target spell", not an ability), meeting its riders ("with mana
            // value 2", "you don't control") and targetable (hexproof,
            // protection), and never the spell itself (CR 115.5). An illegal
            // choice makes the action illegal, and it is reversed (CR 732.1);
            // on a trigger it is dropped.
            // Every choice is one of the live pool: the request's own pool
            // (its type and other riders), or the one the engine synthesized
            // from the description, less the source of an "another" request
            // and the earlier picks of an "other" one.
            if (picked.Any(p => !Legal(p)))
            {
                var bad = picked.First(p => !Legal(p));
                if (throwOnInsufficient)
                {
                    throw new InvalidOperationException(
                        $"Cannot {verb} {SourceName(card, labelSource)}: {Describe(bad)} is not a legal target " +
                        $"for '{req.Description}' ({Rule(verb)}).");
                }

                // CR 603.3d — a triggered ability's controller chooses legal
                // targets when there are any: the seat is asked again. A seat
                // that answers illegally again is a defect (reported); its
                // illegal choices are replaced by legal ones from the pool, so
                // the trigger still has its targets.
                if (asked && pool.Any(Legal))
                {
                    var again = await agent!.ChooseTargetsAsync(ctx, promptReq, ct).ConfigureAwait(false);
                    if (again.All(Legal) && again.Distinct().Count() == again.Count && again.Count >= req.MinTargets)
                    {
                        picked = again;
                    }
                    else
                    {
                        Majik.Core.Game.EngineDiagnostics.Report(
                            new InvalidOperationException(
                                $"{Describe(bad)} is not a legal target for '{req.Description}' (CR 603.3d)."),
                            $"{SourceName(card, labelSource)}: the seat chose an illegal target twice; the engine chose a legal one");
                        var kept = picked.Where(Legal).Distinct().ToList();
                        foreach (var c in pool.Where(c => Legal(c) && !kept.Contains(c)))
                        {
                            if (kept.Count >= Math.Max(req.MinTargets, 1) || kept.Count >= req.MaxTargets) break;
                            kept.Add(c);
                        }
                        picked = kept;
                    }
                }
                else
                {
                    picked = picked.Where(Legal).ToList();
                }
            }

            // #4369 — CR 601.2c: a rider on the targets together ("with
            // different mana value"): a repeat makes the action illegal; on a
            // trigger the repeat is dropped.
            if (TargetCandidateService.WithoutSetRiderRepeats(picked, req.Description) is var distinct
                && !ReferenceEquals(distinct, picked))
            {
                if (throwOnInsufficient)
                {
                    throw new InvalidOperationException(
                        $"Cannot {verb} {SourceName(card, labelSource)}: the targets for '{req.Description}' " +
                        $"break its rider on the targets together ({Rule(verb)}).");
                }
                picked = distinct;
            }

            if (throwOnInsufficient && picked.Count < req.MinTargets)
            {
                throw new InvalidOperationException(
                    $"Cannot {verb} {SourceName(card, labelSource)}: target request '{req.Description}' " +
                    $"needs {req.MinTargets}, agent provided {picked.Count} ({Rule(verb)}).");
            }

            collected.Add(picked);
            // Progress for display (the spell-being-cast snapshot): the slots
            // chosen so far. Not read by rules code.
            onSlotChosen?.Invoke(collected.ToArray());
        }

        return collected;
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

    private static readonly System.Text.RegularExpressions.Regex AnotherRx = new(
        @"\banother\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string SourceName(ICard? card, object? labelSource) =>
        card?.Name ?? (labelSource as ICard)?.Name ?? "ability";

    private static string Describe(object o) => o switch
    {
        Majik.Core.Spells.ISpell s => $"the spell {s.Card.Name}",
        Majik.Core.Abilities.ITriggeredAbility t => $"a triggered ability of {(t.Source as ICard)?.Name ?? "a source"}",
        Majik.Core.Abilities.IActivatedAbility a => $"an activated ability of {(a.Source as ICard)?.Name ?? "a source"}",
        ICard c => c.Name,
        Majik.Core.Players.Player p => p.Name,
        _ => o.GetType().Name,
    };
    /// <summary>
    /// CR 115 — resolve the live candidate pool for a single request. First
    /// resolves the request's own <see cref="Players.Agents.TargetRequest.CandidateGatherer"/>
    /// (bespoke "you control" / color / power filters always win). ONLY when
    /// that yields an EMPTY pool does it fall back to the central
    /// <see cref="TargetCandidateService.GatherCandidates"/> for the
    /// description's category — giving "any target"-style requests that ship no
    /// gatherer a complete legal pool (creatures, players, planeswalkers,
    /// permanents, stack spells, graveyard cards). No behaviour change when a
    /// card already supplies candidates. The central fallback is applied only
    /// when <paramref name="synthesizeWhenEmpty"/> is true; the collection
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
        TargetRequest req, GameContext ctx, bool synthesizeWhenEmpty = true)
    {
        var live = req.ResolveCandidates(ctx);
        // #4131 review — a request that brings its own gatherer says what it
        // can target: an empty gather is "nothing", not "anything the
        // description's category names" (Quicksand's "target attacking
        // creature without flying" with no creature attacking).
        if (synthesizeWhenEmpty && live.Count == 0
            && req.CandidateGatherer is null && req.RebindableGatherer is null)
        {
            var central = TargetCandidateService.GatherCandidates(
                req.Description, ctx, ctx.Self);
            if (central.Count > 0) return central;
        }
        return live;
    }
}
