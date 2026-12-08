using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>
/// CR 704.6c / 903.10a — in a Commander game, a player who has been dealt 21 or
/// more combat damage by the same commander over the course of the game loses
/// the game. The game counts the damage per commander card and player
/// (<see cref="CommanderState"/>) as it is dealt; this state-based action turns
/// the total into the loss, as <see cref="PlayerLifeCheck"/> does for CR 704.5a.
/// A game without commanders counts nothing, so nobody loses here.
/// </summary>
public sealed class CommanderDamageCheck : IStateBasedActionCheck
{
    public string Name => "CommanderDamage";

    public ValueTask<bool> ExecuteAsync(SbaContext ctx) => ValueTask.FromResult(Execute(ctx));

    private static bool Execute(SbaContext ctx)
    {
        var losers = ctx.Players
            .Where(player => !player.HasLost && player.Game?.Commanders.HasTakenLethalCombatDamage(player) == true)
            .ToList();
        if (losers.Count == 0) return false;

        // CR 104.5 — they leave the game, at the same time (CR 704.3), by its
        // one procedure (CR 800.4a).
        Game.Game.LeaveTheirGame(losers, LeaveReason.Lost, ctx.EventBus);
        foreach (var player in losers)
        {
            ctx.EventBus?.Publish(new StateBasedActionExecutedEvent(
                $"{player.Name} lost: {CommanderState.LethalCombatDamage}+ combat damage from one commander (CR 704.6c)"));
        }
        return true;
    }
}
