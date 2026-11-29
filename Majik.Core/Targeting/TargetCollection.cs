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
    public static async Task<List<IReadOnlyList<object>>> CollectAsync(
        IReadOnlyList<TargetRequest> requests,
        ICard? card,
        GameContext ctx,
        IPlayerAgent? agent,
        bool throwOnInsufficient = false,
        CancellationToken ct = default,
        Action<IReadOnlyList<IReadOnlyList<object>>>? onSlotChosen = null,
        object? labelSource = null,
        string verb = "cast")
    {
        var collected = new List<IReadOnlyList<object>>(requests?.Count ?? 0);
        if (requests == null || requests.Count == 0)
        {
            return collected;
        }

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

            // CR 115.5 — a spell or ability can't target itself.
            if (card != null && live.Any(o => o is Majik.Core.Spells.ISpell s && ReferenceEquals(s.Card, card)))
            {
                live = live.Where(o => !(o is Majik.Core.Spells.ISpell s && ReferenceEquals(s.Card, card))).ToList();
            }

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

            var promptReq = ReferenceEquals(live, req.LegalCandidates)
                ? req
                : req.WithCandidates(live) with { CandidatesSynthesized = ownPoolEmpty && live.Count > 0 };
            if (labelSource != null) promptReq = promptReq.WithSourceLabel(labelSource);

            // A remote seat's prompt with 0 candidates deadlocks its client
            // (#3495): no prompt then. A bot with an empty pool still guesses
            // from the label, and its guess is checked below.
            var picked = agent != null && (live.Count > 0 || !agent.WantsSynthesizedTargetCandidates)
                ? await agent.ChooseTargetsAsync(ctx, promptReq, ct).ConfigureAwait(false)
                : (IReadOnlyList<object>)Array.Empty<object>();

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
            var chooser = ctx.Self;
            bool Legal(object p) =>
                !(card != null && p is Majik.Core.Spells.ISpell self && ReferenceEquals(self.Card, card))
                && (chooser is null || TargetCandidateService.IsLegalChoice(p, req.Description, chooser));
            if (picked.Any(p => !Legal(p)))
            {
                var bad = picked.First(p => !Legal(p));
                if (throwOnInsufficient)
                {
                    throw new InvalidOperationException(
                        $"Cannot {verb} {SourceName(card, labelSource)}: {Describe(bad)} is not a legal target " +
                        $"for '{req.Description}' ({Rule(verb)}).");
                }
                picked = picked.Where(Legal).ToList();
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
    internal static IReadOnlyList<object> ResolveLivePool(
        TargetRequest req, GameContext ctx, bool synthesizeWhenEmpty = true)
    {
        var live = req.ResolveCandidates(ctx);
        if (synthesizeWhenEmpty && live.Count == 0)
        {
            var central = TargetCandidateService.GatherCandidates(
                req.Description, ctx, ctx.Self);
            if (central.Count > 0) return central;
        }
        return live;
    }
}
