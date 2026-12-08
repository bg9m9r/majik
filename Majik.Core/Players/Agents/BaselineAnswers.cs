using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// The answers <see cref="IPlayerAgent"/> used to give by itself, through
/// default implementations on the interface, as functions an agent calls by
/// name (#4610). The interface has no default any more: an agent implements
/// every prompt, and one that answers a prompt this way says so in its own
/// code, where it can be read and changed. Nothing answers for an agent that
/// does not.
///
/// <para>Three kinds. A prompt asked as another (<see cref="ChooseModeAmongAsync"/>
/// as <c>ChooseModeAsync</c>); a prompt put to the agent's one declarative
/// method (<see cref="IPlayerAgent.ChooseAsync"/>) as a
/// <see cref="ChoiceRequest"/>, with the answer brought back to the prompt's
/// shape; and a fixed answer that asks the agent nothing
/// (<see cref="ChooseAsync"/> itself, <see cref="ChooseYesNoAsync(IPlayerAgent, string, BotIntent, CancellationToken)"/>,
/// the damage divisions, the replacement order).</para>
///
/// <para>Whether an answer is allowed is not decided here: that is the
/// decision's <c>Check</c>, in the game's decisions channel. Gone with
/// <c>IPlayerAgent</c> (step 8.6).</para>
/// </summary>
public static class BaselineAnswers
{
    public static Task<IReadOnlyList<object>> ChooseAsync(
        IPlayerAgent agent, GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
    {
        var candidates = req.Candidates ?? Array.Empty<object>();

        if (req.Kind == ChoiceKind.YesNo)
        {
            return YesNoAsync();

            // Reuse the legacy intent heuristic. "Yes" → one sentinel
            // candidate (the candidate list itself, when supplied, or a
            // boxed true); "no" → empty.
            async Task<IReadOnlyList<object>> YesNoAsync()
            {
                var yes = await agent.ChooseYesNoAsync(req.Description, req.Intent, ct).ConfigureAwait(false);
                if (!yes) return Array.Empty<object>();
                return candidates.Count > 0 ? new[] { candidates[0] } : new object[] { true };
            }
        }

        if (req.Optional)
        {
            // Decline by default (gift-recipient posture).
            return Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        }

        // Non-optional PickOne / PickN / Order — return the first Min
        // candidates (deterministic pre-agent first-pick).
        var take = Math.Max(0, req.Min);
        if (take == 0 || candidates.Count == 0)
        {
            // PickOne with Min==1 but treated leniently: fall back to the
            // first candidate so "put one of them" mandatory clauses pick.
            IReadOnlyList<object> firstOrNone = candidates.Count > 0
                ? new[] { candidates[0] }
                : Array.Empty<object>();
            return Task.FromResult(firstOrNone);
        }

        IReadOnlyList<object> picked = candidates.Take(take).ToList();
        return Task.FromResult(picked);
    }

    public static async Task<Player?> ChoosePlayerAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default)
    {
        var pool = candidates ?? Array.Empty<Player>();
        if (pool.Count == 0) return null;
        // Single legal player (the two-player engine target) — no decision.
        if (pool.Count == 1) return pool[0];

        var req = new ChoiceRequest(
            ChoiceKind.PickOne, label, Min: 1, Max: 1,
            Candidates: pool.Cast<object>().ToList(),
            Intent: intent, Optional: false);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        // The offered player the agent named. Nobody, when it named none of
        // them: an answer the decisions channel refuses (#4610), where this
        // used to take the first candidate without a word.
        foreach (var o in chosen)
        {
            if (o is Player p && pool.Contains(p)) return p;
        }
        return null;
    }

    public static Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(
        IPlayerAgent agent, GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct = default)
    {
        return Task.FromResult(DamageDivisionDefaults.EvenSplit(totalDamage, targets.Count));
    }

    public static Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(
        IPlayerAgent agent, GameContext? ctx, Majik.Core.Combat.CombatDamageChoice choice, CancellationToken ct = default)
    {
        return Task.FromResult(Majik.Core.Combat.CombatDamageAssignment.DefaultDivision(choice));
    }

    public static async Task<ManaColor> ChooseColorAsync(
        IPlayerAgent agent, GameContext? ctx, string sourceLabel, ManaColor fallback = ManaColor.White, CancellationToken ct = default)
    {
        var colors = new object[]
        {
            ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green,
        };
        var req = new ChoiceRequest(
            ChoiceKind.PickOne,
            sourceLabel,
            Min: 1, Max: 1,
            Candidates: colors,
            Intent: BotIntent.Ramp,
            Optional: false);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 && chosen[0] is ManaColor c ? c : fallback;
    }

    public static async Task<ICard?> ChooseRevealCardFromHandAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default)
    {
        if (matching is null || matching.Count == 0) return null;

        var req = new ChoiceRequest(
            ChoiceKind.YesNo,
            $"Reveal {matchLabel} from your hand?",
            Min: 0, Max: 1,
            Candidates: Array.Empty<object>(),
            Intent: BotIntent.CardAdvantage,
            Optional: true);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        // "Yes" (non-empty) reveals the first matching card; "no" (empty)
        // declines (CR 614.10 — revealing is a "may").
        return chosen.Count > 0 ? matching[0] : null;
    }

    public static Task<string> ChooseCardNameAsync(
        IPlayerAgent agent, GameContext? ctx, CardNameRequest request, CancellationToken ct = default)
        => agent.ChooseCardNameAsync(ctx, request.Suggested, request.Label, fallback: string.Empty, ct);

    public static async Task<string> ChooseCardNameAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<string> suggested, string constraintLabel, string fallback = "", CancellationToken ct = default)
    {
        var pool = suggested ?? Array.Empty<string>();
        if (pool.Count > 0)
        {
            var req = new ChoiceRequest(
                ChoiceKind.PickOne,
                $"Choose {constraintLabel}",
                Min: 1, Max: 1,
                Candidates: pool.Cast<object>().ToList(),
                Intent: BotIntent.Counter,
                Optional: false);
            var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
            if (chosen.Count > 0 && chosen[0] is string s && !string.IsNullOrEmpty(s))
            {
                return s;
            }
            // Agent returned nothing usable (e.g. a remote agent whose boxed
            // string didn't round-trip the ChoiceCommand id map) — fall back to
            // the top-ranked suggested name rather than the inert empty default.
            return pool[0];
        }

        // No suggestion pool at all — the deterministic pre-agent posture is the
        // supplied fallback (empty string = "name nothing", which leaves the
        // static inert; callers that always want a non-empty name pass one).
        return fallback;
    }

    public static Task<int> ChooseReplacementOrderAsync(
        IPlayerAgent agent, GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default)
        => Task.FromResult(0);

    public static Task<int> ChooseModeAmongAsync(
        IPlayerAgent agent, GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
        => agent.ChooseModeAsync(ctx, modes, modeIntents, ct);

    public static Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        IPlayerAgent agent, GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
        => agent.ChooseModesAsync(ctx, modes, minModes, maxModes, modeIntents, ct);

    public static async Task<IReadOnlyList<int>> ChooseModesAsync(
        IPlayerAgent agent, GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default)
    {
        var indices = Enumerable.Range(0, modes.Count).Cast<object>().ToList();
        var req = new ChoiceRequest(
            ChoiceKind.PickN,
            "Choose modes",
            Min: Math.Max(1, minModes),
            Max: Math.Min(maxModes, modes.Count),
            Candidates: indices,
            Intent: BotIntent.None,
            Optional: false);
        var chosen = await agent.ChooseAsync(ctx, req, ct).ConfigureAwait(false);

        // Sanitize: keep only valid, distinct indices in encounter order.
        var seen = new HashSet<int>();
        var clean = new List<int>();
        foreach (var o in chosen)
        {
            if (o is not int idx) continue;
            if (idx < 0 || idx >= modes.Count) continue;
            if (!seen.Add(idx)) continue;
            clean.Add(idx);
            if (clean.Count >= maxModes) break;
        }

        // CR 700.2e — enforce the minimum. Backfill from the first unused
        // modes so a misbehaving / first-candidate agent still produces a
        // legal pick.
        if (clean.Count < minModes)
        {
            for (var i = 0; i < modes.Count && clean.Count < minModes; i++)
            {
                if (seen.Add(i)) clean.Add(i);
            }
        }
        return clean;
    }

    public static Task<ManaPayment> ChooseManaSourcesForAsync(
        IPlayerAgent agent, GameContext ctx, ManaCost cost, ManaPaymentSubject subject, CancellationToken ct = default)
        => agent.ChooseManaSourcesAsync(ctx, cost, ct);

    public static async Task<bool> ChooseExploreKeepOnTopAsync(
        IPlayerAgent agent, GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative YesNo "keep on top?". A
        // non-empty result ("yes") keeps the card on top; an empty result
        // ("no") sends it to the graveyard. Default ChooseAsync applies the
        // intent heuristic; BotIntent.None falls through to the legacy
        // "auto-accept may" posture => keep on top (library-preserving).
        var label = revealedCard?.Name is { Length: > 0 } name
            ? $"Keep {name} on top of your library?"
            : "Keep the revealed card on top of your library?";
        var req = new ChoiceRequest(
            ChoiceKind.YesNo, label, Min: 0, Max: 1,
            Candidates: Array.Empty<object>(),
            Intent: BotIntent.None,
            Optional: true);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0;
    }

    public static async Task<bool> ChooseClashTopOrBottomAsync(
        IPlayerAgent agent, GameContext? ctx, ICard revealedCard, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative YesNo "keep on top?". A
        // non-empty result ("yes") keeps the card on top; an empty result
        // ("no") puts it on the bottom. Mirrors ChooseExploreKeepOnTopAsync.
        var label = revealedCard?.Name is { Length: > 0 } name
            ? $"Keep {name} on top of your library? (clash)"
            : "Keep the revealed card on top of your library? (clash)";
        var req = new ChoiceRequest(
            ChoiceKind.YesNo, label, Min: 0, Max: 1,
            Candidates: Array.Empty<object>(),
            Intent: BotIntent.None,
            Optional: true);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0;
    }

    public static async Task<ICard?> ChooseLibraryPickAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — express as a declarative PickOne and route
        // through ChooseAsync. Default ChooseAsync returns the first candidate
        // (legacy pre-agent behaviour). Smart bots / remote agents that
        // override this method keep their bespoke logic.
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, kindLabel, Min: 1, Max: 1,
            Candidates: candidates, Intent: BotIntent.Tutor, Optional: false);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }

    public static async Task<bool> ChooseYesNoAsync(
        IPlayerAgent agent, GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative YesNo. Default ChooseAsync
        // applies the legacy intent heuristic (here the conservative
        // shock-land classifier). Remote agents override this method to
        // prompt the UI.
        var req = new ChoiceRequest(
            ChoiceKind.YesNo, question, Min: 0, Max: 1,
            Candidates: Array.Empty<object>(),
            Intent: BotIntent.LoseLife | BotIntent.CostToDecline,
            Optional: true);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0;
    }

    public static Task<bool> ChooseYesNoAsync(
        IPlayerAgent agent, string question, BotIntent intent, CancellationToken ct = default)
    {
        // Upside intents — always yes.
        if (intent.HasAny(BotIntent.CardAdvantage
                          | BotIntent.Buff
                          | BotIntent.Heal
                          | BotIntent.Tutor
                          | BotIntent.Draw
                          | BotIntent.Reanimate
                          | BotIntent.CheatIntoPlay
                          | BotIntent.Token
                          | BotIntent.OpeningHandLeyline))
        {
            return Task.FromResult(true);
        }
        // Downside intents — always no.
        if (intent.HasAny(BotIntent.LoseLife
                          | BotIntent.DiscardCost
                          | BotIntent.CostToDecline))
        {
            return Task.FromResult(false);
        }
        // Neutral / unclassified — match the legacy "auto-accept may"
        // posture used by every factory written before this prompt shipped
        // (Sneak Attack / Through the Breach / Arclight Phoenix / Aether
        // Vial / Bloodghast etc.).
        return Task.FromResult(true);
    }

    public static Task<bool> ChooseOptionalAsync(
        IPlayerAgent agent, string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default)
        => agent.ChooseYesNoAsync(question, intent, ct);

    public static async Task<bool> ChooseToPayAsync(
        IPlayerAgent agent, GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
    {
        var req = new ChoiceRequest(
            ChoiceKind.YesNo, offer.Question, Min: 0, Max: 1,
            Candidates: Array.Empty<object>(),
            Intent: offer.Intent,
            Optional: true);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0;
    }

    public static async Task<ICard?> ChooseFromHandAsync(
        IPlayerAgent agent, Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative PickOne. Default ChooseAsync
        // returns the first candidate (legacy pre-agent behaviour). No
        // GameContext on this prompt surface, so pass null — the default
        // ChooseAsync never dereferences it, and every agent that overrides
        // this method (scripted / heuristic) keeps its bespoke pick.
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, "choose from hand", Min: 1, Max: 1,
            Candidates: candidates, Intent: intent, Optional: false);
        var chosen = await agent.ChooseAsync(null!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }

    public static async Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(
        IPlayerAgent agent, Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default)
    {
        var pool = candidates ?? Array.Empty<ICard>();
        var want = Math.Min(Math.Max(0, count), pool.Count);
        if (want == 0) return Array.Empty<ICard>();

        var req = new ChoiceRequest(
            ChoiceKind.OrderedPickN, "choose and order from hand",
            Min: want, Max: want,
            Candidates: pool.Cast<object>().ToList(),
            Intent: intent, Optional: false);
        var chosen = await agent.ChooseAsync(null!, req, ct).ConfigureAwait(false);

        // Sanitize: distinct cards from the candidate pool, in agent order,
        // capped at `want`. Backfill from remaining candidates (candidate
        // order) so the result is always exactly `want` legal cards.
        var seen = new HashSet<ICard>();
        var ordered = new List<ICard>(want);
        foreach (var o in chosen)
        {
            if (o is not ICard c) continue;
            if (!pool.Contains(c)) continue;
            if (!seen.Add(c)) continue;
            ordered.Add(c);
            if (ordered.Count >= want) break;
        }
        if (ordered.Count < want)
        {
            foreach (var c in pool)
            {
                if (ordered.Count >= want) break;
                if (seen.Add(c)) ordered.Add(c);
            }
        }
        return ordered;
    }

    public static async Task<ICard?> ChooseFromBattlefieldAsync(
        IPlayerAgent agent, Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative PickOne, first-candidate default.
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, "choose from battlefield", Min: 1, Max: 1,
            Candidates: candidates, Intent: intent, Optional: false);
        var chosen = await agent.ChooseAsync(null!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }

    public static async Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default)
    {
        var pool = candidates ?? Array.Empty<ICard>();
        var min = Math.Clamp(minCount, 0, pool.Count);
        var max = Math.Clamp(maxCount, min, pool.Count);
        if (pool.Count == 0 || max == 0) return Array.Empty<ICard>();

        var req = new ChoiceRequest(
            ChoiceKind.PickN,
            "Sacrifice any number of permanents",
            Min: min, Max: max,
            Candidates: pool.Cast<object>().ToList(),
            Intent: intent,
            // Optional when there is no mandatory floor — an absent agent then
            // declines (sacrifices nothing) rather than first-picking.
            Optional: min == 0);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);

        // Sanitise: distinct cards drawn from the candidate pool (by
        // reference), in the agent's returned order, capped at `max`.
        var seen = new HashSet<ICard>();
        var picked = new List<ICard>();
        foreach (var o in chosen)
        {
            if (o is not ICard c) continue;
            if (!pool.Contains(c)) continue;
            if (!seen.Add(c)) continue;
            picked.Add(c);
            if (picked.Count >= max) break;
        }

        // Enforce the mandatory floor (CR 701.16 — a "sacrifice exactly N"
        // clause must sacrifice N). Backfill from the first unused candidates
        // so a misbehaving / declining agent still produces a legal subset.
        if (picked.Count < min)
        {
            foreach (var c in pool)
            {
                if (picked.Count >= min) break;
                if (seen.Add(c)) picked.Add(c);
            }
        }
        return picked;
    }

    public static async Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default)
    {
        var pool = objects ?? Array.Empty<ICard>();
        if (pool.Count == 0)
        {
            return (Array.Empty<ICard>(), Array.Empty<ICard>());
        }

        var req = new ChoiceRequest(
            ChoiceKind.SplitIntoPiles,
            "Separate into two piles",
            Min: 0, Max: pool.Count,
            Candidates: pool.Cast<object>().ToList(),
            Intent: intent,
            Optional: false);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);

        // Sanitise: pile one = distinct cards drawn from the candidate pool (by
        // reference). Anything the agent returned that isn't a candidate is
        // ignored.
        var seen = new HashSet<ICard>();
        var pileOne = new List<ICard>();
        foreach (var o in chosen)
        {
            if (o is not ICard c) continue;
            if (!pool.Contains(c)) continue;
            if (!seen.Add(c)) continue;
            pileOne.Add(c);
        }

        // The default ChooseAsync (and ScriptedAgent's) returns the first Min
        // candidates — here Min is 0, so an absent / first-candidate agent hands
        // back an EMPTY pile one. That is CR-legal but degenerate (it gives the
        // chooser a free "sacrifice nothing"), so the deterministic pre-agent
        // posture is an EVEN split instead: the first half forms pile one.
        if (pileOne.Count == 0 && pool.Count > 0)
        {
            var half = pool.Count / 2;
            for (var i = 0; i < half; i++)
            {
                if (seen.Add(pool[i])) pileOne.Add(pool[i]);
            }
        }

        // Pile two = everything not in pile one, in candidate order.
        var pileTwo = new List<ICard>();
        foreach (var c in pool)
        {
            if (!seen.Contains(c)) pileTwo.Add(c);
        }
        return (pileOne, pileTwo);
    }

    public static async Task<int> ChoosePileAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default)
    {
        var req = new ChoiceRequest(
            ChoiceKind.PickOne,
            label,
            Min: 1, Max: 1,
            Candidates: new object[] { 0, 1 },
            Intent: intent,
            Optional: false);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        if (chosen.Count > 0 && chosen[0] is int idx && (idx == 0 || idx == 1))
        {
            return idx;
        }
        return 0;
    }

    public static async Task<ICard?> ChooseFromPileAsync(
        IPlayerAgent agent, Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative PickOne, first-candidate default.
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, pileLabel, Min: 1, Max: 1,
            Candidates: candidates, Intent: intent, Optional: false);
        var chosen = await agent.ChooseAsync(null!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }

    public static Task<ICard?> ChooseOptionalFromPileAsync(
        IPlayerAgent agent, Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default)
        => agent.ChooseFromPileAsync(chooser, candidates, pileLabel, intent, ct);

    public static async Task<ICard?> ChooseFromRevealedAsync(
        IPlayerAgent agent, GameContext? ctx, IReadOnlyList<ICard> revealed, IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct = default)
    {
        // PLAN 01 (Slice C) shim — declarative PickOne over the ELIGIBLE
        // subset. Default ChooseAsync returns the first eligible card
        // (legacy FirstOrDefault auto-pick). Optional is surfaced on the
        // request for remote/UI agents that override; the default ignores
        // it and still first-picks so mandatory "put one of them" clauses
        // resolve. Remote agents override this method with the full-reveal
        // wire prompt.
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, label, Min: optional ? 0 : 1, Max: 1,
            Candidates: eligible, Intent: BotIntent.None, Optional: false);
        var chosen = await agent.ChooseAsync(ctx!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }
}
