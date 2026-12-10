using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>CR 704.5a/b/c — a player with 0 life, an attempted empty-library
/// draw, or 10+ poison counters loses the game.</summary>
public sealed class PlayerLifeCheck : IStateBasedActionCheck
{
    public string Name => "PlayerLife";

    public ValueTask<bool> ExecuteAsync(SbaContext ctx) => ValueTask.FromResult(Execute(ctx));

    private static bool Execute(SbaContext ctx)
    {
        // CR 704.3 — every player who loses in this check loses at the same
        // time (CR 104.4a: if that is everyone left, the game is a draw).
        var losers = new List<Majik.Core.Players.Player>();
        var reasons = new List<string>();
        foreach (var player in ctx.Players)
        {
            if (player.HasLost) continue;

            string? reason = null;
            if (player.LifeTotal <= 0)
                reason = $"{player.Name} lost: 0 or less life (CR 704.5a)";
            else if (player.TriedToDrawFromEmptyLibrary)
                reason = $"{player.Name} lost: tried to draw from empty library (CR 704.5b)";
            else if (player.PoisonCounters >= Majik.Core.Players.Player.LethalPoisonCounters)
                reason = $"{player.Name} lost: 10+ poison counters (CR 704.5c)";

            if (reason != null)
            {
                losers.Add(player);
                reasons.Add(reason);
            }
        }
        if (losers.Count == 0) return false;

        // CR 104.5 — they leave the game, by its one procedure (CR 800.4a).
        Majik.Core.Game.Game.LeaveTheirGame(losers, Majik.Core.Game.LeaveReason.Lost, ctx.EventBus);
        foreach (var reason in reasons) ctx.EventBus?.Publish(new StateBasedActionExecutedEvent(reason));
        return true;
    }
}
