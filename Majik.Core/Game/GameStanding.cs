using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>How a player stopped being in the game (CR 104.3, 104.4, 104.5).</summary>
public enum LeaveReason
{
    /// <summary>CR 104.3b-e, 104.3j — the player lost: a state-based action
    /// (life, poison, an empty library, commander damage) or an effect.</summary>
    Lost,

    /// <summary>CR 104.3a — the player conceded.</summary>
    Conceded,

    /// <summary>CR 104.4 — the game was a draw for the player.</summary>
    Draw,
}

/// <summary>
/// One player leaving the game (CR 104.5, 800.4a).
/// </summary>
/// <param name="Player">Who left.</param>
/// <param name="Reason">How.</param>
/// <param name="Turn">The turn it happened on; 0 before the first turn.</param>
/// <param name="Order">1 for the first players to leave, 2 for the next, and so
/// on. Players who left at the same time share a number (CR 104.4a).</param>
public sealed record Departure(Player Player, LeaveReason Reason, int Turn, int Order);

/// <summary>One player's row of a <see cref="GameStanding"/>.</summary>
/// <param name="Player">The player.</param>
/// <param name="Place">1 for whoever outlasted everyone else; players who left
/// at the same time, and players still in a game that stopped, share a place.</param>
/// <param name="Left">How the player left; null while they are in the game.</param>
/// <param name="LeftOnTurn">The turn they left on; null while they are in the game.</param>
public sealed record StandingRow(Player Player, int Place, LeaveReason? Left, int? LeftOnTurn);

/// <summary>
/// The result of a game as a standing: every player, how and on which turn they
/// left, and the winner if there is one (CR 104.2a). A two-player result is the
/// same record with two rows.
/// </summary>
/// <param name="Rows">Every seated player, best place first; within a place, in seat order.</param>
/// <param name="Winner">The one player left in the game once every opponent
/// has left it (CR 104.2a); null while two or more are in it, and when nobody
/// is (CR 104.4a, a draw).</param>
public sealed record GameStanding(IReadOnlyList<StandingRow> Rows, Player? Winner)
{
    /// <summary>The standing of <paramref name="players"/> (seat order) given
    /// who has left. A player with <see cref="Player.HasLost"/> and no
    /// <see cref="Departure"/> (services assembled by hand, no game to record
    /// it) is ranked after everyone still in the game, turn unknown.</summary>
    public static GameStanding Of(IReadOnlyList<Player> players, IReadOnlyList<Departure> departures)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(departures);
        var stillIn = players.Where(p => !p.HasLost).ToList();
        var rows = new List<StandingRow>(players.Count);
        foreach (var player in players)
        {
            if (!player.HasLost)
            {
                rows.Add(new StandingRow(player, 1, null, null));
                continue;
            }

            if (departures.FirstOrDefault(d => ReferenceEquals(d.Player, player)) is { } departure)
            {
                // Everyone still in, and everyone who left later, did better.
                var outlastedBy = stillIn.Count + departures.Count(d => d.Order > departure.Order);
                rows.Add(new StandingRow(player, outlastedBy + 1, departure.Reason, departure.Turn));
            }
            else
            {
                rows.Add(new StandingRow(player, stillIn.Count + departures.Count + 1, LeaveReason.Lost, null));
            }
        }

        var ordered = rows
            .Select((row, seat) => (row, seat))
            .OrderBy(x => x.row.Place).ThenBy(x => x.seat)
            .Select(x => x.row)
            .ToList();
        return new GameStanding(ordered, stillIn.Count == 1 ? stillIn[0] : null);
    }
}
