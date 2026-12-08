using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.Bot.Combat;

/// <summary>
/// What an attack costs the player attacked, and the blocks that give up a
/// creature to stay in the game (#4784). The one reading of both: the bot's
/// blocks at a table, the attack that finishes a player off, and the return
/// attack the bot keeps blockers home for.
/// </summary>
internal static class SurvivalBlocks
{
    /// <summary>The combat damage <paramref name="attacker"/> gets through its
    /// blockers: all of it unblocked, or with fewer blockers than may block it
    /// (menace, CR 702.111b); the excess over their toughness with trample
    /// (CR 702.19b); otherwise none (CR 509.1h).</summary>
    public static int Through(Permanent attacker, IReadOnlyList<BlockerDeclaration> blocks)
    {
        var blockers = 0;
        var soaked = 0;
        foreach (var block in blocks)
        {
            if (!ReferenceEquals(block.Attacker, attacker)) continue;
            blockers++;
            soaked += Math.Max(0, block.Blocker.GetEffectiveToughness());
        }

        var damage = OpponentThreat.AttackDamage(attacker);
        if (blockers < CombatDeclarationRules.MinBlockers(attacker)) return damage;
        return CombatAbilities.HasTrample(attacker) ? Math.Max(0, damage - soaked) : 0;
    }

    /// <summary>The life and poison counters <paramref name="attackers"/>
    /// cost the player they get through <paramref name="blocks"/> to.</summary>
    public static OpponentThreat.Harm Taken(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<BlockerDeclaration> blocks)
    {
        var total = new OpponentThreat.Harm();
        foreach (var attacker in attackers) total += OpponentThreat.HarmOf(attacker, Through(attacker, blocks));
        return total;
    }

    /// <summary>Whether this combat damage on top of
    /// <paramref name="alreadyTaken"/> kills <paramref name="player"/>
    /// (CR 704.5a, 704.5c, 704.6c).</summary>
    public static bool Kills(
        Player player, IReadOnlyList<Permanent> attackers, IReadOnlyList<BlockerDeclaration> blocks,
        OpponentThreat.Harm alreadyTaken = default) =>
        (alreadyTaken + Taken(attackers, blocks)).Kills(player)
        || attackers.Any(a => CommanderKills(player, a, Through(a, blocks)));

    private static bool CommanderKills(Player player, Permanent attacker, int through) =>
        through > 0
        && player.Game?.Commanders is { } commanders
        && commanders.Of(attacker) is { } commander
        && commanders.CombatDamageDealt(commander.Card, player.Id) + through >= CommanderState.LethalCombatDamage;

    /// <summary>
    /// <paramref name="blocks"/>, with creatures from <paramref name="spare"/>
    /// put in front of attackers while the damage still coming would kill
    /// <paramref name="player"/>. Where that is not enough, the blockers of
    /// <paramref name="blocks"/> are assigned again with the rest. Unchanged
    /// when they survive as it is, and when no block saves them (no creature is
    /// thrown away for nothing).
    /// </summary>
    public static IReadOnlyList<BlockerDeclaration> Complete(
        Player player, IReadOnlyList<Permanent> attackers, IReadOnlyList<BlockerDeclaration> blocks,
        IReadOnlyList<Permanent> spare, BlockLegalityMemo memo, OpponentThreat.Harm alreadyTaken = default)
    {
        if (!Kills(player, attackers, blocks, alreadyTaken)) return blocks;

        return Saving(player, attackers, blocks, spare, memo, alreadyTaken)
            ?? Saving(player, attackers, [], blocks.Select(b => b.Blocker).Concat(spare), memo, alreadyTaken)
            ?? blocks;
    }

    /// <summary><paramref name="blocks"/> with enough of
    /// <paramref name="spare"/> added to keep <paramref name="player"/> alive,
    /// or null when that cannot be done.</summary>
    private static IReadOnlyList<BlockerDeclaration>? Saving(
        Player player, IReadOnlyList<Permanent> attackers, IReadOnlyList<BlockerDeclaration> blocks,
        IEnumerable<Permanent> spare, BlockLegalityMemo memo, OpponentThreat.Harm alreadyTaken)
    {
        var completed = blocks.ToList();
        var left = spare
            .OrderBy(c => c.GetEffectivePower() + c.GetEffectiveToughness())
            .ToList();
        var open = attackers.ToList();
        while (open.Count > 0)
        {
            // The attacker to stop first: a lethal commander, then, while the
            // poison coming is lethal, the most counters, then the most damage.
            var poisoned = (alreadyTaken + Taken(attackers, completed)).PoisonsOut(player);
            var attacker = open
                .OrderByDescending(a => CommanderKills(player, a, Through(a, completed)))
                .ThenByDescending(a => poisoned ? OpponentThreat.HarmOf(a, Through(a, completed)).Poison : 0)
                .ThenByDescending(a => Through(a, completed))
                .First();
            open.Remove(attacker);
            if (Through(attacker, completed) == 0) continue;
            if (!TryBlock(attacker, completed, left, memo)) continue;
            if (!Kills(player, attackers, completed, alreadyTaken)) return completed;
        }

        return null;
    }

    /// <summary>Moves creatures from <paramref name="left"/> into
    /// <paramref name="blocks"/> in front of <paramref name="attacker"/>: as
    /// many as it takes to block it (CR 509.1b), or one more when it is
    /// already blocked. False, with nothing moved, when there are too few.</summary>
    public static bool TryBlock(
        Permanent attacker, List<BlockerDeclaration> blocks, List<Permanent> left, BlockLegalityMemo memo)
    {
        var already = blocks.Count(b => ReferenceEquals(b.Attacker, attacker));
        var needed = Math.Max(1, CombatDeclarationRules.MinBlockers(attacker) - already);
        var chosen = left.Where(b => memo.CanBlock(b, attacker)).Take(needed).ToList();
        if (chosen.Count < needed) return false;
        foreach (var blocker in chosen)
        {
            blocks.Add(new BlockerDeclaration(blocker, attacker));
            left.Remove(blocker);
        }
        return true;
    }
}
