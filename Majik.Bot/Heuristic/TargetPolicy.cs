using Majik.Bot.Diagnostics;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.Stack;
using Majik.Core.ValueObjects;

namespace Majik.Bot.Heuristic;

/// <summary>
/// Picks targets for a TargetRequest. One score ranks every candidate, for a
/// cast and for a spell copy's new targets alike. When the spell's text says
/// whether it helps or harms its target (<see cref="TargetEffect"/>), the bot's
/// own objects score well for a help and the opponent's for a harm. Otherwise:
/// prefer opponent's highest-power creatures, then the opponent themselves,
/// then the first candidate.
/// </summary>
public static class TargetPolicy
{
    public static IReadOnlyList<object> Pick(
        GameContext ctx, Player self, TargetRequest request,
        IBotDecisionSink? sink = null)
    {
        if (request.CopyRetarget is { } copy)
            return PickNewTargets(ctx, self, request, copy, sink);

        var effect = EffectOfSpellBeingCast(ctx, self, request);
        // A synthesized pool's label defaults all aim at the opponent: a spell
        // that helps its target is ranked within the pool instead.
        // An optional harmful pick ("any number of target players" of an
        // ability, CR 115.1d) has no required target to default: it is ranked
        // within the pool, or the bot would choose nobody.
        var labelDefaults = request.CandidatesSynthesized && effect.Polarity != TargetPolarity.Beneficial
            && !(request.MinTargets == 0 && request.Intent == BotIntent.Removal);
        if (request.LegalCandidates.Count == 0 || labelDefaults)
        {
            // Empty candidate pool + a REQUIRED target: card binders that lack a
            // candidate-gathering pass (e.g. the damage-any spell templates build
            // TargetRequest("any target", 1, 1, []) with no target filter)
            // would otherwise make every targeted cast illegal — CR 601.2c's
            // min-cardinality check throws and TurnDriver rotates the spell back
            // into hand. Synthesize engine-side defaults from the request label,
            // mirroring HeuristicBotAgent's empty-candidate fallback, so the bot
            // (live seats, sandbox opponents and rollouts alike) can actually
            // complete targeted instant/sorcery casts. MinTargets == 0 keeps the
            // historical empty pick — nothing is required, choose nothing.
            return request.MinTargets > 0
                ? SynthesizeDefaults(ctx, self, request)
                : Array.Empty<object>();
        }

        // Score every candidate so we can both rank-pick and emit alternatives.
        var threat = Threat(ctx, self);
        var scored = request.LegalCandidates
            .Select(c => (candidate: c, score: Score(c, self, effect, threat)))
            .OrderByDescending(s => s.score)
            .ToList();

        // When the effect is known, an optional target is taken only if it
        // does something good: no "up to" pump on the opponent's creature.
        // Nor is an optional target of a removal effect taken on the bot's own
        // side (#4145: Yawgmoth's -1/-1 counter with no opposing creature;
        // the bot itself, for Priest of Forgotten Gods).
        var chosen = scored.Take(request.MaxTargets)
            .Where((s, i) => i < request.MinTargets
                || (effect.Polarity == TargetPolarity.Unknown
                    && !(request.Intent == BotIntent.Removal && (s.score < 0 || ReferenceEquals(s.candidate, self))))
                || s.score > 0)
            .Select(s => s.candidate)
            .ToList();

        EmitDecision(ctx, self, request, chosen, scored, sink);
        return chosen;
    }

    /// <summary>CR 601.2c — the effect of the target requirement being chosen
    /// for the spell the bot is casting; unknown outside a cast.</summary>
    private static TargetEffect EffectOfSpellBeingCast(GameContext ctx, Player self, TargetRequest request) =>
        ctx.Stack.BeingCast.LastOrDefault(c => ReferenceEquals(c.Caster, self)) is { } cast
            ? TargetEffect.Of(cast.Card, request, request.RequirementIndex, request.RequirementCount)
            : TargetEffect.Unknown;

    /// <summary>
    /// CR 707.10c / 115.7 — new targets for a spell copy's slot, or none to
    /// keep the ones it has. A current target is replaced only by an offered
    /// candidate that scores strictly higher; a current target no longer
    /// offered is worth nothing. Nothing changes when the spell's text does not
    /// say whether it helps or harms.
    /// </summary>
    private static IReadOnlyList<object> PickNewTargets(
        GameContext ctx, Player self, TargetRequest request, SpellCopyRetarget copy,
        IBotDecisionSink? sink)
    {
        var effect = TargetEffect.Of(copy.Card, request, copy.Slot, copy.SlotCount);
        if (effect.Polarity == TargetPolarity.Unknown) return Array.Empty<object>();

        var threat = Threat(ctx, self);
        bool Offered(object o) => request.LegalCandidates.Any(c => ReferenceEquals(c, o));
        double Worth(object o)
        {
            if (!Offered(o)) return 0;
            var score = Score(o, self, effect, threat);
            // Damage of an unknown amount: no creature is known to be a better
            // target than the opponent's face (it may survive, X may be lethal).
            return effect.UnreadDamage && o is Player && score > 0 ? double.MaxValue : score;
        }

        var scored = request.LegalCandidates
            .Select(c => (candidate: c, score: Score(c, self, effect, threat)))
            .OrderByDescending(s => s.score)
            .ToList();
        if (copy.SinglePosition)
        {
            var current = copy.CurrentTargets.FirstOrDefault();
            var retainedScore = current is null ? 0 : Score(current, self, effect, threat);
            if (effect.UnreadDamage && current is Player && retainedScore > 0) retainedScore = double.MaxValue;
            if (scored.Count == 0 || scored[0].score <= retainedScore) return Array.Empty<object>();
            IReadOnlyList<object> replacement = [scored[0].candidate];
            EmitDecision(ctx, self, request, replacement, scored, sink);
            return replacement;
        }

        var picks = copy.CurrentTargets.ToList();
        var changed = false;
        foreach (var (candidate, score) in scored)
        {
            if (picks.Count == 0) break;
            if (picks.Any(p => ReferenceEquals(p, candidate))) continue;
            var worst = Enumerable.Range(0, picks.Count).MinBy(i => Worth(picks[i]));
            if (score <= Worth(picks[worst])) break;
            picks[worst] = candidate;
            changed = true;
        }

        // The answer names the whole slot, so every target in it must be offered.
        if (!changed || !picks.All(Offered)) return Array.Empty<object>();
        EmitDecision(ctx, self, request, picks, scored, sink);
        return picks;
    }

    private static void EmitDecision(
        GameContext ctx, Player self, TargetRequest request,
        IReadOnlyList<object> chosen,
        IReadOnlyList<(object candidate, double score)> scored,
        IBotDecisionSink? sink)
    {
        if (sink is null || ReferenceEquals(sink, NullBotDecisionSink.Instance)) return;

        var chosenLabel = $"Target:{{{string.Join(",", chosen.Select(LabelCandidate))}}}";
        // Score the chosen set = sum of picked scores (mirrors how Pick picks top-N).
        var chosenSet = new HashSet<object>(chosen, ReferenceEqualityComparer.Instance);
        var chosenScore = scored.Where(s => chosenSet.Contains(s.candidate)).Sum(s => s.score);

        var alts = scored
            .Where(s => !chosenSet.Contains(s.candidate))
            .Take(3)
            .Select(s => new BotDecisionAlternative(LabelCandidate(s.candidate), s.score))
            .ToList();

        var ctxFlags = new Dictionary<string, string>
        {
            ["turn"] = ctx.TurnNumber.ToString(),
            ["phase"] = ctx.CurrentPhase?.ToString() ?? "null",
            ["candidateCount"] = scored.Count.ToString(),
            ["minTargets"] = request.MinTargets.ToString(),
            ["maxTargets"] = request.MaxTargets.ToString(),
            ["intent"] = request.Intent.ToString(),
        };
        if (!string.IsNullOrEmpty(request.Description))
            ctxFlags["request"] = request.Description;
        if (scored.Count == 1) ctxFlags["forced"] = "true";

        try
        {
            sink.Record(new BotDecision(
                DecisionType: "Target",
                Chosen: chosenLabel,
                ChosenScore: chosenScore,
                Alternatives: alts,
                Context: ctxFlags));
        }
        catch { /* observer fault must not abort engine */ }
    }

    /// <summary>
    /// Engine-side default picks for a required-target request whose candidate
    /// pool is empty (no binder-side gathering pass). Mirrors
    /// <see cref="Majik.Core.Players.Agents.HeuristicBotAgent"/>'s
    /// empty-candidate fallback: damage/removal labels aim at the opponent
    /// (face, biggest creature, most expensive permanent); "spell" labels take
    /// the top of the stack. Returns however many picks could be synthesized —
    /// when the board offers nothing (e.g. "target creature" on an empty
    /// board) the under-filled pick correctly makes the cast illegal
    /// (CR 601.2c) and the engine skips it.
    /// </summary>
    private static IReadOnlyList<object> SynthesizeDefaults(
        GameContext ctx, Player self, TargetRequest request)
    {
        var label = request.Description?.ToLowerInvariant() ?? string.Empty;
        // The biggest threat first: the player named, then whose permanent.
        var opponents = OpponentThreat.Rank(ctx, self).Select(r => r.Opponent).ToList();
        object? Opponent() => opponents.Cast<object>()
            .Where(p => request.LegalCandidates.Count == 0 || request.LegalCandidates.Contains(p))
            .FirstOrDefault() ?? OpponentThreat.Top(ctx, self);

        var picked = new List<object>();
        for (var i = 0; i < request.MinTargets; i++)
        {
            object? choice = label switch
            {
                _ when label.Contains("player") || label.Contains("any target")
                    => Opponent(),
                _ when label.Contains("creature")
                    => opponents.SelectMany(o => o.Zones.Battlefield.GetCards().OfType<Creature>()
                            .OrderByDescending(c => c.Power * 10 + c.Toughness))
                        .FirstOrDefault(),
                _ when label.Contains("permanent")
                    => opponents.SelectMany(o => o.Zones.Battlefield.GetCards()
                            .OrderByDescending(ManaValue))
                        .FirstOrDefault(),
                _ when label.Contains("spell")
                    // #4299 / CR 701.5b: not an uncounterable spell while a counterable opposing one is there.
                    // Nor the bot's own spell while an opposing one is there (a second
                    // counterspell cast in response to its first would counter that one).
                    => ctx.Stack.Top is Majik.Core.Spells.ISpell { CannotBeCountered: true }
                        || ReferenceEquals(ctx.Stack.Top?.Controller, self)
                        ? ctx.Stack.GetAll().LastOrDefault(o => !ReferenceEquals(o.Controller, self)
                            && Majik.Core.Players.Agents.TargetPoolDefaults.IsCounterable(o)) ?? ctx.Stack.Top
                        : ctx.Stack.Top,
                _ => Opponent(),
            };
            // #3667 — only a legal target (see TargetPoolDefaults).
            choice = Majik.Core.Players.Agents.TargetPoolDefaults.WithinPool(choice, request, picked, self);
            if (choice != null) picked.Add(choice);
        }
        return picked;
    }

    private static string LabelCandidate(object c) => c switch
    {
        Creature crt => $"{crt.Name}({crt.Power}/{crt.Toughness})",
        ICard card => card.Name ?? card.GetType().Name,
        Player p => $"Player:{p.Name}",
        _ => c.GetType().Name,
    };

    /// <summary>Each opponent's share of the biggest threat at a table of three
    /// or more (<see cref="OpponentThreat.Weights"/>); null with two players,
    /// where there is nothing to weigh.</summary>
    private static IReadOnlyDictionary<Player, double>? Threat(GameContext ctx, Player self) =>
        OpponentThreat.IsTable(ctx) ? OpponentThreat.Weights(ctx, self) : null;

    /// <summary>What the candidate is worth, weighted at a table by the threat
    /// its player is: among equals the biggest threat's is taken. A player who
    /// has left is never taken (CR 800.4a).</summary>
    private static double Score(
        object candidate, Player self, TargetEffect effect, IReadOnlyDictionary<Player, double>? threat)
    {
        var score = Worth(candidate, self, effect);
        if (threat is null || ControllerOf(candidate) is not { } controller || ReferenceEquals(controller, self))
            return score;
        if (controller.HasLost) return -1000;
        if (score <= 0 || !threat.TryGetValue(controller, out var weight)) return score;
        // A player is chosen by threat alone; an object keeps its own worth first.
        return candidate is Player ? score + weight : score * (1 + weight) / 2;
    }

    private static Player? ControllerOf(object candidate) =>
        (candidate is StackEntry entry ? entry.Object : candidate) switch
        {
            Player p => p,
            ICard c => c.Controller ?? c.Owner,
            IStackObject o => o.Controller,
            _ => null,
        };

    private static double Worth(object candidate, Player self, TargetEffect effect)
    {
        if (effect.Polarity != TargetPolarity.Unknown)
            return ScoreForEffect(candidate, self, effect);

        if (candidate is Creature crt)
        {
            var ownedBySelf = ReferenceEquals(crt.Controller ?? crt.Owner, self);
            return ownedBySelf ? -100 : crt.Power * 10 + crt.Toughness;
        }
        if (candidate is Player p && !ReferenceEquals(p, self))
            return 5;
        return 0;
    }

    /// <summary>The wrong side's object is -100; the right side's is positive,
    /// or 0 when the effect would do nothing to it.</summary>
    private static double ScoreForEffect(object candidate, Player self, TargetEffect effect)
    {
        var target = candidate is StackEntry entry ? entry.Object : candidate;
        var controller = ControllerOf(target);
        var harmful = effect.Polarity == TargetPolarity.Harmful;
        if (ReferenceEquals(controller, self) == harmful) return -100;

        return target switch
        {
            // Lethal damage to the opponent beats anything on the board.
            Player p when harmful && effect.Damage > 0 && p.LifeTotal <= effect.Damage => 10_000,
            Player => 5,
            // Damage the creature survives is worth less than the same to the face.
            Creature c when harmful && effect.Damage > 0
                && (CombatAbilities.HasIndestructible(c) || c.Toughness - c.Damage > effect.Damage) => 1,
            Creature c => Math.Max(1, c.Power * 10 + c.Toughness),
            // CR 701.5b — countering what can't be countered does nothing.
            ISpell s when effect.Counters && !TargetPoolDefaults.IsCounterable(s) => 0,
            ISpell s => 10 + ManaValue(s.Card),
            ICard c => 1 + ManaValue(c),
            // An ability on the stack.
            IStackObject => 10,
            _ => 0,
        };
    }

    private static int ManaValue(ICard card) => ManaCost.Parse(card.ManaCost ?? "").TotalValue;
}
