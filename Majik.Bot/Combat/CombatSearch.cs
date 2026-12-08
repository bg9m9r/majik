using Majik.Bot.Diagnostics;
using Majik.Bot.Evaluation;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Bot.Combat;

/// <summary>
/// Depth-limited minimax over attacker subsets, bounded by work, not time:
/// the same game state gives the same plan on any machine and under any load
/// (the same seed plays the same game at any gate shard count; #3849).
///
/// Two passes (iterative deepening):
///   Pass 1 — for each attacker subset, project opponent blocks greedily
///   (cheap, used for every board size). Always runs to completion: it is
///   bounded by 2^TopKAttackers subsets, and cutting it short on the clock
///   made the answer depend on machine load (a busy runner could stop
///   before scoring any attack and so never attack; issue 3602).
///   Pass 2 — if the board is small enough that exhaustive opponent block
///   assignment is tractable AND its exact work (the block assignments it
///   scores, counted before it starts) fits the work budget, redo the search
///   with true minimax over opponent block assignments (pessimistic for bot).
///   This catches cases where the greedy block projection is over-optimistic
///   for the attacker, leading to a false-positive attack. Otherwise the
///   pass-1 plan stands.
/// </summary>
internal static class CombatSearch
{
    private const int TopKAttackers = 8;

    // Pass 2 is exponential in (attackers x blockers). Cap both sides at 4
    // so worst case is 2^4 subsets x 5^4 assignments = 10,000 evaluations.
    private const int DeepAttackerCap = 4;
    private const int DeepBlockerCap = 4;

    /// <summary>Block assignments pass 2 may score. The largest pass 2 the
    /// caps allow (4 attackers, 4 blockers) scores 2,200, so by default it
    /// always runs.</summary>
    public const int DefaultWorkBudget = 10_000;

    public static (CombatPlan plan, double score) FindBestAttackPlan(
        GameContext ctx, Player self, IReadOnlyList<Permanent> eligible,
        ArchetypeWeights weights, int workBudget,
        IBotDecisionSink? sink = null) =>
        // Nobody left to attack: no attack.
        LegalAttacks.Focus(ctx, self) is { } focus
            ? FindBestAttackPlan(self, focus, eligible, weights, workBudget, sink)
            : (CombatPlan.None, 0);

    /// <summary>The best attack on <paramref name="opp"/> alone, and its score
    /// (zero for not attacking).</summary>
    public static (CombatPlan plan, double score) FindBestAttackPlan(
        Player self, Player opp, IReadOnlyList<Permanent> eligible,
        ArchetypeWeights weights, int workBudget,
        IBotDecisionSink? sink = null)
    {
        sink ??= NullBotDecisionSink.Instance;
        var usable = eligible.Where(c => c.GetEffectivePower() > 0).ToList();
        if (usable.Count > TopKAttackers)
            usable = usable.OrderByDescending(c => c.GetEffectivePower()).Take(TopKAttackers).ToList();

        // CR 509.1b — tapped creatures can't block (attacker-independent part
        // of BlockLegality.CanBlock); per-pair restrictions (flying,
        // protection) are checked via the memo below.
        var oppBlockers = opp.Zones.Battlefield.GetCards().Creatures()
            .Where(c => !c.IsTapped).ToList();
        var memo = new BlockLegalityMemo();
        // Capture opp's current life for the lethal-proximity ramp in CombatEval.
        int oppLifeBefore = opp.LifeTotal;

        // Track all scored subsets so we can surface alternatives. List is
        // bounded by 2^TopKAttackers = 256 in the worst case — cheap.
        var scored = new List<(IReadOnlyList<Permanent> subset, double score, bool deep)>();

        // Pass 1: greedy block projection over all attacker subsets.
        var (best, bestScore) = SearchSubsets(
            usable, oppBlockers, opp, weights,
            (subset, blockers) => ScoreSubsetGreedy(subset, blockers, weights, oppLifeBefore, memo),
            scored, deep: false);

        bool usedDeep = false;
        // Pass 2 (iterative deepening): if the board is small and its work
        // fits the budget, redo with true opponent-block enumeration. This is
        // strictly more accurate; replace best plan only when the deeper
        // score disagrees.
        if (usable.Count <= DeepAttackerCap
            && oppBlockers.Count <= DeepBlockerCap
            && DeepPassWork(usable.Count, oppBlockers.Count) <= workBudget)
        {
            var deepScored = new List<(IReadOnlyList<Permanent> subset, double score, bool deep)>();
            (best, bestScore) = SearchSubsets(
                usable, oppBlockers, opp, weights,
                (subset, blockers) => ScoreSubsetMinimax(subset, blockers, weights, oppLifeBefore, memo),
                deepScored, deep: true);
            scored.Clear();
            scored.AddRange(deepScored);
            usedDeep = true;
        }

        EmitDecision(self, opp, best, bestScore, scored, oppBlockers, usedDeep, sink);
        return (best, bestScore);
    }

    /// <summary>The block assignments pass 2 scores: for each attacker subset
    /// of size k, every blocker chooses no block or one of the k attackers.</summary>
    internal static long DeepPassWork(int attackers, int blockers)
    {
        long total = 0;
        long subsets = 1; // C(attackers, k)
        for (var k = 0; k <= attackers; k++)
        {
            long perSubset = 1;
            for (var i = 0; i < blockers; i++) perSubset *= k + 1;
            total += subsets * perSubset;
            subsets = subsets * (attackers - k) / (k + 1);
        }
        return total;
    }

    /// <summary>Scores every attacker subset.</summary>
    private static (CombatPlan plan, double score) SearchSubsets(
        IReadOnlyList<Permanent> usable,
        IReadOnlyList<Permanent> oppBlockers,
        Player opp,
        ArchetypeWeights weights,
        Func<IReadOnlyList<Permanent>, IReadOnlyList<Permanent>, double> scorer,
        List<(IReadOnlyList<Permanent> subset, double score, bool deep)> scored,
        bool deep)
    {
        var noAttackScore = scorer(Array.Empty<Permanent>(), oppBlockers);
        CombatPlan best = CombatPlan.None;
        double bestScore = noAttackScore;
        scored.Add((Array.Empty<Permanent>(), noAttackScore, deep));

        var n = usable.Count;
        for (long mask = 1; mask < (1L << n); mask++)
        {
            var subset = new List<Permanent>();
            for (int i = 0; i < n; i++)
                if ((mask & (1L << i)) != 0) subset.Add(usable[i]);

            var score = scorer(subset, oppBlockers);
            scored.Add((subset, score, deep));
            if (score > bestScore)
            {
                bestScore = score;
                best = new CombatPlan(
                    subset.Select(c => new AttackerDeclaration(c, opp)).ToList());
            }
        }
        return (best, bestScore);
    }

    private static void EmitDecision(
        Player self, Player opp,
        CombatPlan chosen, double chosenScore,
        IReadOnlyList<(IReadOnlyList<Permanent> subset, double score, bool deep)> scored,
        IReadOnlyList<Permanent> oppBlockers,
        bool usedDeep,
        IBotDecisionSink sink)
    {
        if (ReferenceEquals(sink, NullBotDecisionSink.Instance)) return;

        var chosenLabel = LabelFor(chosen);
        var alts = scored
            .Select(s => (label: LabelForSubset(s.subset), score: s.score))
            .Where(s => s.label != chosenLabel)
            .OrderByDescending(s => s.score)
            .Take(3)
            .Select(s => new BotDecisionAlternative(s.label, s.score))
            .ToList();

        var ctxFlags = new Dictionary<string, string>
        {
            ["selfLife"] = self.LifeTotal.ToString(),
            ["oppLife"] = opp.LifeTotal.ToString(),
            ["oppBlockers"] = oppBlockers.Count.ToString(),
            ["search"] = usedDeep ? "minimax" : "greedy",
            ["subsetsEvaluated"] = scored.Count.ToString(),
        };
        if (oppBlockers.Count == 0) ctxFlags["oppNoBlockers"] = "true";
        if (chosen.Attackers.Count == 0) ctxFlags["holdBack"] = "true";

        try
        {
            sink.Record(new BotDecision(
                DecisionType: "Combat.Attackers",
                Chosen: chosenLabel,
                ChosenScore: chosenScore,
                Alternatives: alts,
                Context: ctxFlags));
        }
        catch { /* observer fault must not abort engine */ }
    }

    private static string LabelFor(CombatPlan plan)
    {
        if (plan.Attackers.Count == 0) return "Attack:{}";
        var names = string.Join(",", plan.Attackers.Select(a => a.Attacker.Name));
        return $"Attack:{{{names}}}";
    }

    private static string LabelForSubset(IReadOnlyList<Permanent> subset)
    {
        if (subset.Count == 0) return "Attack:{}";
        return $"Attack:{{{string.Join(",", subset.Select(c => c.Name))}}}";
    }

    private static double ScoreSubsetGreedy(
        IReadOnlyList<Permanent> attackers,
        IReadOnlyList<Permanent> oppBlockers,
        ArchetypeWeights weights,
        int oppLifeBefore,
        BlockLegalityMemo memo)
    {
        var (botLifeLost, oppLifeLost, botPowerKilled, oppPowerKilled)
            = ProjectCombatGreedy(attackers, oppBlockers, memo);
        return CombatEval.Score(botLifeLost, oppLifeLost, botPowerKilled, oppPowerKilled, weights, oppLifeBefore);
    }

    /// <summary>
    /// Enumerate every legal opponent block assignment and return the
    /// score the opponent would pick (minimum from the bot's view).
    /// Each blocker chooses one of: pass, or block attacker i (0..n-1).
    /// </summary>
    private static double ScoreSubsetMinimax(
        IReadOnlyList<Permanent> attackers,
        IReadOnlyList<Permanent> oppBlockers,
        ArchetypeWeights weights,
        int oppLifeBefore,
        BlockLegalityMemo memo)
    {
        if (attackers.Count == 0)
            return CombatEval.Score(0, 0, 0, 0, weights, oppLifeBefore);

        var assignment = new int[oppBlockers.Count]; // -1 = no block
        for (int i = 0; i < assignment.Length; i++) assignment[i] = -1;

        var attackerCount = attackers.Count;
        var blockerCount = oppBlockers.Count;
        double worstForBot = double.PositiveInfinity;
        bool anyEvaluated = false;

        // Each blocker picks among (attackerCount + 1) options:
        // option 0 = no block, options 1..attackerCount = block attacker (option-1).
        // Cap exponent to avoid runaway in pathological inputs.
        long totalCombos = 1;
        for (int i = 0; i < blockerCount; i++)
        {
            totalCombos *= (attackerCount + 1);
            if (totalCombos > 100_000) { totalCombos = -1; break; }
        }

        if (totalCombos < 0)
        {
            // Fall back to greedy if combos blow up (shouldn't happen with caps).
            return ScoreSubsetGreedy(attackers, oppBlockers, weights, oppLifeBefore, memo);
        }

        for (long combo = 0; combo < totalCombos; combo++)
        {
            long c = combo;
            for (int i = 0; i < blockerCount; i++)
            {
                assignment[i] = (int)(c % (attackerCount + 1)) - 1;
                c /= (attackerCount + 1);
            }

            // CR 509.1b — an assignment containing an illegal (blocker,
            // attacker) pair is not an option the opponent has; skip it
            // rather than scoring it (scoring would let phantom blocks
            // depress the bot's view of the attack).
            bool legal = true;
            for (int i = 0; i < blockerCount; i++)
            {
                var ai = assignment[i];
                if (ai >= 0 && !memo.CanBlock(oppBlockers[i], attackers[ai]))
                {
                    legal = false;
                    break;
                }
            }
            if (!legal) continue;

            var (botLifeLost, oppLifeLost, botKilled, oppKilled) =
                ProjectCombatWithAssignment(attackers, oppBlockers, assignment);
            var score = CombatEval.Score(botLifeLost, oppLifeLost, botKilled, oppKilled, weights, oppLifeBefore);

            if (!anyEvaluated || score < worstForBot)
            {
                worstForBot = score;
                anyEvaluated = true;
            }
        }
        return worstForBot;
    }

    /// <summary>
    /// Greedy block projection: for each attacker (highest power first),
    /// pick the smallest-acceptable hard-block else a trade-block else
    /// unblocked. Pessimistic-ish but single-pass — does not enumerate
    /// alternative block assignments.
    /// </summary>
    private static (int botLifeLost, int oppLifeLost, int botPowerKilled, int oppPowerKilled)
        ProjectCombatGreedy(IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> oppBlockers,
            BlockLegalityMemo memo)
    {
        var ordered = attackers.OrderByDescending(c => c.GetEffectivePower()).ToList();
        var avail = new List<Permanent>(oppBlockers);

        int oppLifeLost = 0, botPowerKilled = 0, oppPowerKilled = 0;
        int botLifeLost = 0;

        foreach (var att in ordered)
        {
            // CR 509.1b — only legal (blocker, attacker) pairs may block.
            var blocker = avail.Where(b => memo.CanBlock(b, att) && b.GetEffectiveToughness() > att.GetEffectivePower())
                               .OrderByDescending(b => b.GetEffectivePower()).FirstOrDefault();
            if (blocker == null)
                blocker = avail.Where(b => memo.CanBlock(b, att) && b.GetEffectivePower() >= att.GetEffectiveToughness())
                               .OrderByDescending(b => b.GetEffectivePower()).FirstOrDefault();
            if (blocker == null) { oppLifeLost += att.GetEffectivePower(); continue; }
            avail.Remove(blocker);
            if (blocker.GetEffectivePower() >= att.GetEffectiveToughness()) botPowerKilled += att.GetEffectivePower() + att.GetEffectiveToughness();
            if (att.GetEffectivePower()    >= blocker.GetEffectiveToughness()) oppPowerKilled += blocker.GetEffectivePower() + blocker.GetEffectiveToughness();
        }
        return (botLifeLost, oppLifeLost, botPowerKilled, oppPowerKilled);
    }

    /// <summary>
    /// Project combat outcome given an explicit block assignment.
    /// assignment[i] = -1 (blocker i passes) or j in [0, attackers.Count)
    /// (blocker i blocks attackers[j]). When multiple blockers stack on one
    /// attacker their power sums for kill determination.
    /// </summary>
    private static (int botLifeLost, int oppLifeLost, int botPowerKilled, int oppPowerKilled)
        ProjectCombatWithAssignment(
            IReadOnlyList<Permanent> attackers,
            IReadOnlyList<Permanent> oppBlockers,
            int[] assignment)
    {
        int oppLifeLost = 0, botPowerKilled = 0, oppPowerKilled = 0;
        int botLifeLost = 0;

        // For each attacker: collect its blockers, compute damage swap.
        // Attacker assigns its power across its blockers in best-for-bot
        // order (kills as many blockers as possible). Even with non-optimal
        // damage assignment by the bot, in this leaf model we assume the
        // bot allocates optimally — opp can already pick the worst block
        // assignment, so we don't double-penalize.
        for (int ai = 0; ai < attackers.Count; ai++)
        {
            var att = attackers[ai];
            var blockersForThis = new List<Permanent>();
            for (int bi = 0; bi < assignment.Length; bi++)
                if (assignment[bi] == ai) blockersForThis.Add(oppBlockers[bi]);

            if (blockersForThis.Count == 0) { oppLifeLost += att.GetEffectivePower(); continue; }

            // Sum blocker power → does it kill attacker?
            var totalBlockerPower = blockersForThis.Sum(b => b.GetEffectivePower());
            if (totalBlockerPower >= att.GetEffectiveToughness())
                botPowerKilled += att.GetEffectivePower() + att.GetEffectiveToughness();

            // Bot allocates att.Power across blockers; pick blockers in
            // ascending toughness order, killing as many as possible.
            int remaining = att.GetEffectivePower();
            foreach (var blk in blockersForThis.OrderBy(b => b.GetEffectiveToughness()))
            {
                if (remaining >= blk.GetEffectiveToughness())
                {
                    oppPowerKilled += blk.GetEffectivePower() + blk.GetEffectiveToughness();
                    remaining -= blk.GetEffectiveToughness();
                }
                else break;
            }
        }
        return (botLifeLost, oppLifeLost, botPowerKilled, oppPowerKilled);
    }
}
