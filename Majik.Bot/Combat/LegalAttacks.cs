using Majik.Core.Game;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Combat;

/// <summary>
/// The last step of every attack decision the bot makes: whatever a policy or a
/// search picked, the declaration that leaves the bot is one the engine accepts
/// (CR 508.1). The rules are not repeated here: the engine's own request judges
/// it, costs to attack included, and brings an illegal pick to the nearest
/// legal declaration.
/// </summary>
public static class LegalAttacks
{
    public static CombatPlan Ensure(GameContext ctx, CombatPlan plan) =>
        ctx.AttackDeclaration is { } request && request.Check(plan) is not null ? request.Repair(plan) : plan;
}
