using Majik.Bot.Diagnostics;
using Majik.Bot.Evaluation;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Bot.Combat;

/// <summary>
/// The attack declaration at a table of three or more seats (#4784, CR 802):
/// <list type="number">
/// <item>every opponent the bot can kill through their blockers is attacked
/// with enough to do it, the biggest threat first;</item>
/// <item>the other attackers go where <see cref="CombatSearch"/>'s attack is
/// worth most after weighting by <see cref="OpponentThreat"/>;</item>
/// <item>attackers are called back while the opponents left, who all take a
/// turn before the bot untaps again, could kill it between them. A bot that
/// dies with every creature at home keeps its attack.</item>
/// </list>
/// Everything is read from the board, so the same position gives the same plan.
/// </summary>
internal static class TableAttacks
{
    public static CombatPlan Plan(
        GameContext ctx, Player self, IReadOnlyList<Permanent> eligible,
        ArchetypeWeights weights, int workBudget, IBotDecisionSink sink)
    {
        var ranked = OpponentThreat.Rank(ctx, self);
        if (ranked.Count == 0) return CombatPlan.None;

        var memo = new BlockLegalityMemo();
        var free = eligible.Where(c => OpponentThreat.AttackDamage(c) > 0).ToList();
        var declared = new List<(Permanent Attacker, Player Defender)>();
        var finished = new HashSet<Player>(ReferenceEqualityComparer.Instance);

        // CR 508.1b-c, 802.3a — who each creature may attack.
        bool MayAttack(Permanent attacker, Player defender) =>
            ctx.AttackDeclaration is not { } request || request.DefendersFor(attacker).Contains(defender);

        foreach (var (opponent, _) in ranked)
        {
            if (KillingAttack(opponent, free.Where(a => MayAttack(a, opponent)), memo) is not { } killers) continue;
            declared.AddRange(killers.Select(a => (a, opponent)));
            free.RemoveAll(killers.Contains);
            finished.Add(opponent);
        }

        var top = ranked[0].Score;
        var open = ranked.Where(r => !finished.Contains(r.Opponent)).ToList();
        while (free.Count > 0 && open.Count > 0)
        {
            (int Index, CombatPlan Plan, double Value)? best = null;
            for (var i = 0; i < open.Count; i++)
            {
                var opponent = open[i].Opponent;
                var (plan, score) = CombatSearch.FindBestAttackPlan(
                    self, opponent, free.Where(a => MayAttack(a, opponent)).ToList(), weights, workBudget);
                if (plan.Attackers.Count == 0) continue;
                var value = score * open[i].Score / top;
                if (best is null || value > best.Value.Value) best = (i, plan, value);
            }

            if (best is not { } chosen) break;
            var defender = open[chosen.Index].Opponent;
            declared.AddRange(chosen.Plan.Attackers.Select(a => (a.Attacker, defender)));
            free.RemoveAll(c => chosen.Plan.Attackers.Any(a => ReferenceEquals(a.Attacker, c)));
            open.RemoveAt(chosen.Index);
        }

        var calledBack = KeepBlockersHome(ctx, self, declared, finished, memo);
        EmitDecision(self, ranked, declared, calledBack, sink);
        return new CombatPlan(declared.Select(d => new AttackerDeclaration(d.Attacker, d.Defender)).ToList());
    }

    private static List<Permanent> UntappedCreatures(Player player) =>
        player.Zones.Battlefield.GetCards().Creatures().Where(c => !c.IsTapped).ToList();

    /// <summary>
    /// The creatures among <paramref name="attackers"/> that kill
    /// <paramref name="defender"/> however they block, biggest first, or null
    /// when they cannot.
    /// </summary>
    private static List<Permanent>? KillingAttack(
        Player defender, IEnumerable<Permanent> attackers, BlockLegalityMemo memo)
    {
        var blockers = UntappedCreatures(defender);
        var attack = new List<Permanent>();
        foreach (var attacker in attackers.OrderByDescending(OpponentThreat.AttackDamage))
        {
            attack.Add(attacker);
            if (KillsThroughBlocks(defender, attack, blockers, memo)) return attack;
        }
        return null;
    }

    /// <summary>Whether <paramref name="attack"/> still kills when each blocker
    /// is put in front of the most damage it can stop.</summary>
    private static bool KillsThroughBlocks(
        Player defender, IReadOnlyList<Permanent> attack, IReadOnlyList<Permanent> blockers, BlockLegalityMemo memo)
    {
        var blocks = new List<BlockerDeclaration>();
        // The blockers that can block fewest are used first, so a flyer's only
        // blocker is not spent on a ground creature.
        var left = blockers.OrderBy(b => attack.Count(a => memo.CanBlock(b, a))).ToList();
        var order = attack.OrderByDescending(OpponentThreat.AttackDamage).ToList();
        foreach (var attacker in order) SurvivalBlocks.TryBlock(attacker, blocks, left, memo);
        // The blockers still free soak up trample damage (CR 702.19b).
        foreach (var attacker in order.Where(CombatAbilities.HasTrample))
        {
            while (SurvivalBlocks.Through(attacker, blocks) > 0
                && SurvivalBlocks.TryBlock(attacker, blocks, left, memo)) { }
        }
        // The defender may do better by stopping what kills rather than what
        // hits hardest: the one poison attacker, or a lethal commander.
        return SurvivalBlocks.Kills(defender, attack, blocks)
            && SurvivalBlocks.Kills(defender, attack,
                SurvivalBlocks.Complete(defender, attack, [], blockers, memo));
    }

    /// <summary>Removes attackers from <paramref name="declared"/> until the
    /// bot lives through the opponents' turns; returns how many.</summary>
    private static int KeepBlockersHome(
        GameContext ctx, Player self, List<(Permanent Attacker, Player Defender)> declared,
        IReadOnlySet<Player> finished, BlockLegalityMemo memo)
    {
        if (declared.Count == 0 || !DiesToReturn(ctx, self, declared, memo)) return 0;
        // Nothing to save: dead even with everyone at home.
        if (DiesToReturn(ctx, self, [], memo)) return 0;

        var calledBack = 0;
        while (declared.Count > 0 && DiesToReturn(ctx, self, declared, memo))
        {
            // The one whose staying home saves the bot; among equals, one that
            // is not finishing a player off, then the one that attacks for least.
            var pick = -1;
            (bool StillDies, bool Finishing, int Damage) best = default;
            for (var i = 0; i < declared.Count; i++)
            {
                if (CombatAbilities.HasVigilance(declared[i].Attacker)) continue;
                var rest = declared.Where((_, j) => j != i).ToList();
                var value = (DiesToReturn(ctx, self, rest, memo), finished.Contains(declared[i].Defender),
                    OpponentThreat.AttackDamage(declared[i].Attacker));
                if (pick < 0 || value.CompareTo(best) < 0) (pick, best) = (i, value);
            }

            if (pick < 0) break;
            declared.RemoveAt(pick);
            calledBack++;
        }
        return calledBack;
    }

    /// <summary>
    /// Whether the opponents' attacks before the bot's next untap step kill it,
    /// each attacking it with everything: the creatures it sends now stay
    /// tapped (unless they have vigilance, CR 702.20b) and an opponent the
    /// declaration kills attacks no more. The bot blocks to keep its creatures
    /// where it can, and gives them up where it must.
    /// </summary>
    private static bool DiesToReturn(
        GameContext ctx, Player self, IReadOnlyList<(Permanent Attacker, Player Defender)> declared,
        BlockLegalityMemo memo)
    {
        var home = UntappedCreatures(self)
            .Where(c => CombatAbilities.HasVigilance(c) || !declared.Any(d => ReferenceEquals(d.Attacker, c)))
            .ToList();
        var taken = new OpponentThreat.Harm();
        foreach (var opponent in OpponentThreat.Others(ctx, self))
        {
            var mine = declared.Where(d => ReferenceEquals(d.Defender, opponent)).Select(d => d.Attacker).ToList();
            if (mine.Count > 0 && KillsThroughBlocks(opponent, mine, UntappedCreatures(opponent), memo)) continue;

            var attackers = opponent.Zones.Battlefield.GetCards().Creatures()
                .Where(c => !CombatAbilities.HasDefender(c) && OpponentThreat.AttackDamage(c) > 0)
                .OrderByDescending(OpponentThreat.AttackDamage)
                .ToList();

            // Blocks that keep the blocker first.
            var blocks = new List<BlockerDeclaration>();
            var spare = home.ToList();
            foreach (var attacker in attackers)
            {
                // One creature does not block a menace attacker (CR 702.111b).
                if (CombatDeclarationRules.MinBlockers(attacker) > 1) continue;
                if (spare.FirstOrDefault(b => memo.CanBlock(b, attacker)
                        && b.GetEffectiveToughness() > attacker.GetEffectivePower()) is not { } blocker) continue;
                blocks.Add(new BlockerDeclaration(blocker, attacker));
                spare.Remove(blocker);
            }

            var full = SurvivalBlocks.Complete(self, attackers, blocks, spare, memo, taken);
            if (SurvivalBlocks.Kills(self, attackers, full, taken)) return true;

            taken += SurvivalBlocks.Taken(attackers, full);
            // The creatures given up are gone for the next opponent's turn.
            foreach (var block in full)
            {
                if (block.Blocker.GetEffectiveToughness() <= block.Attacker.GetEffectivePower()) home.Remove(block.Blocker);
            }
        }
        return false;
    }

    private static void EmitDecision(
        Player self, IReadOnlyList<OpponentThreat.Rating> ranked,
        IReadOnlyList<(Permanent Attacker, Player Defender)> declared, int calledBack, IBotDecisionSink sink)
    {
        if (ReferenceEquals(sink, NullBotDecisionSink.Instance)) return;

        var chosen = $"Attack:{{{string.Join(",", declared.Select(d => $"{d.Attacker.Name}->{d.Defender.Name}"))}}}";
        var flags = new Dictionary<string, string>
        {
            ["selfLife"] = self.LifeTotal.ToString(),
            ["threat"] = string.Join(",", ranked.Select(r =>
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.Opponent.Name}:{r.Score:0.0}"))),
            ["calledBack"] = calledBack.ToString(),
        };

        try
        {
            sink.Record(new BotDecision(
                DecisionType: "Combat.Attackers",
                Chosen: chosen,
                ChosenScore: declared.Sum(d => OpponentThreat.AttackDamage(d.Attacker)),
                Alternatives: [],
                Context: flags));
        }
        catch { /* observer fault must not abort engine */ }
    }
}
