using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Events;

/// <summary>
/// A player has left the game (CR 104.5): they lost it, conceded, or it was a
/// draw for them. Published once per player, after what CR 800.4a does to
/// their objects when the game goes on. CR 603.9 — "when a player loses the
/// game" abilities trigger on it (not for a <see cref="LeaveReason.Draw"/>).
/// </summary>
public class PlayerLostEvent : GameEvent
{
    /// <summary>
    /// The player who left.
    /// </summary>
    public Player Player { get; }

    /// <summary>How the player left the game.</summary>
    public LeaveReason Reason { get; }

    /// <summary>The turn it happened on; 0 before the first turn.</summary>
    public int Turn { get; }

    public PlayerLostEvent(Player player, LeaveReason reason = LeaveReason.Lost, int turn = 0)
        : base()
    {
        Player = player ?? throw new ArgumentNullException(nameof(player));
        Reason = reason;
        Turn = turn;
    }
}
