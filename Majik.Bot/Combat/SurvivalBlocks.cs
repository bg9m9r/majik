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
    /// blockers: all of it unblocked, the excess over their toughness with
    /// trample (CR 702.19b), otherwise none (CR 509.1h).</summary>
    public static int Through(Permanent attacker, IReadOnlyList<BlockerDeclaration> blocks)
    {
        var blocked = false;
        var soaked = 0;
        foreach (var block in blocks)
        {
            if (!ReferenceEquals(block.Attacker, attacker)) continue;
            blocked = true;
            soaked += Math.Max(0, block.Blocker.GetEffectiveToughness());
        }

        var damage = OpponentThreat.AttackDamage(attacker);
        if (!blocked) return damage;
        return CombatAbilities.HasTrample(attacker) ? Math.Max(0, damage - soaked) : 0;
    }

    /// <summary>Whether this combat damage on top of
    /// <paramref name="alreadyTaken"/> kills <paramref name="player"/>
    /// (CR 704.5a, 704.6c).</summary>
    public static bool Kills(
        Player player, IReadOnlyList<Permanent> attackers, IReadOnlyList<BlockerDeclaration> blocks,
        int alreadyTaken = 0)
    {
        var total = alreadyTaken;
        foreach (var attacker in attackers)
        {
            var through = Through(attacker, blocks);
            total += through;
            if (CommanderKills(player, attacker, through)) return true;
        }
        return total > alreadyTaken && total >= player.LifeTotal;
    }

    private static bool CommanderKills(Player player, Permanent attacker, int through) =>
        through > 0
        && player.Game?.Commanders is { } commanders
        && commanders.Of(attacker) is { } commander
        && commanders.CombatDamageDealt(commander.Card, player.Id) + through >= CommanderState.LethalCombatDamage;

    /// <summary>
    /// <paramref name="blocks"/>, with creatures from <paramref name="spare"/>
    /// put in front of attackers while the damage still coming would kill
    /// <paramref name="player"/>. Unchanged when they survive as it is, and when
    /// no block saves them (no creature is thrown away for nothing).
    /// </summary>
    public static IReadOnlyList<BlockerDeclaration> Complete(
        Player player, IReadOnlyList<Permanent> attackers, IReadOnlyList<BlockerDeclaration> blocks,
        IReadOnlyList<Permanent> spare, BlockLegalityMemo memo, int alreadyTaken = 0)
    {
        if (!Kills(player, attackers, blocks, alreadyTaken)) return blocks;

        var completed = blocks.ToList();
        var left = spare
            .OrderBy(c => c.GetEffectivePower() + c.GetEffectiveToughness())
            .ToList();
        // The attacker to stop first: a lethal commander, then the most damage.
        var order = attackers
            .OrderByDescending(a => CommanderKills(player, a, Through(a, completed)))
            .ThenByDescending(a => Through(a, completed))
            .ToList();
        foreach (var attacker in order)
        {
            if (Through(attacker, completed) == 0) continue;
            if (left.FirstOrDefault(b => memo.CanBlock(b, attacker)) is not { } blocker) continue;
            completed.Add(new BlockerDeclaration(blocker, attacker));
            left.Remove(blocker);
            if (!Kills(player, attackers, completed, alreadyTaken)) return completed;
        }

        return blocks;
    }
}
