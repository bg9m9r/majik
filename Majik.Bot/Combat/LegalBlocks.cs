using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Combat;

/// <summary>
/// The last step of every block decision the bot makes: whatever a policy or a
/// search picked, the declaration that leaves the bot is one the engine accepts
/// (CR 509.1). The rules are not repeated here: legality is the engine's own
/// <see cref="CombatDeclarationRules.ValidateBlocks"/>, and an illegal pick is
/// brought to the nearest legal declaration by
/// <see cref="CombatDeclarationRules.RepairBlocks"/>. That covers the whole class
/// of block restrictions and requirements (menace, "can't be blocked except by N
/// or more", flying/reach, shadow, horsemanship, fear/intimidate, landwalk,
/// protection, "can block only creatures with flying", "can't block", "can't
/// block alone", "must be blocked by all able", lure effects, one block per
/// creature), including ones added later.
/// </summary>
public static class LegalBlocks
{
    /// <summary>The same last step against the declaration the engine asked
    /// for, which also knows what blocking costs (CR 509.1d).</summary>
    public static BlockPlan Ensure(GameContext ctx, BlockPlan plan) =>
        ctx.BlockDeclaration is { } request && request.Check(plan) is not null ? request.Repair(plan) : plan;

    public static BlockPlan Ensure(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers)
    {
        if (attackers.Count == 0 || eligibleBlockers.Count == 0) return BlockPlan.None;
        // null effects: each creature reads its own game's continuous effects.
        return CombatDeclarationRules.ValidateBlocks(plan, attackers, eligibleBlockers, null) is null
            ? plan
            : CombatDeclarationRules.RepairBlocks(plan, attackers, eligibleBlockers, null);
    }
}
