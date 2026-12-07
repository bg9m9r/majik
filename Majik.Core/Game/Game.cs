using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// One game: its players, its services and its options. Built only by
/// <see cref="GameBuilder"/>, be it live, a simulated copy (the bot's search) or
/// detached. Every seated player reaches it through <see cref="Player.Game"/>.
/// </summary>
public sealed class Game
{
    /// <summary>Seats <paramref name="players"/> in the game.</summary>
    internal Game(IReadOnlyList<Player> players, GameServices services, GameOptions options)
    {
        Players = players;
        Services = services;
        Options = options;
        // #3887 — every player's life gain and counters consult the game's
        // replacement bus (CR 614.1); #4001 — and every effect resolving in
        // this game finds its services through its players (ResolvingGame).
        foreach (var player in players) player.AttachGame(this);
    }

    /// <summary>The seated players, in seat order (not turn order).</summary>
    public IReadOnlyList<Player> Players { get; }

    /// <summary>The game's services, composed once and never replaced.</summary>
    public GameServices Services { get; }

    /// <summary>What was chosen for this game when it was built.</summary>
    public GameOptions Options { get; }

    /// <summary>A player of no seat: the viewer for the spectator view, who may
    /// look at no hidden card (CR 706, 708.2). Never in the game. Null in a
    /// game nobody is shown (a simulated copy).</summary>
    internal Player? Spectator { get; init; }

    private static readonly ZoneType[] ZoneTypes =
        Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None).ToArray();

    /// <summary>
    /// CR 400.7 — the card <paramref name="reference"/> names, if it is still
    /// that object: in one of this game's zones and with no zone change since
    /// the reference was taken. Null once it has changed zones (it is a new
    /// object then, and this never gives the new one) and once it has left the
    /// game (a token that ceased to exist, CR 111.7). The only code that
    /// compares incarnations.
    /// </summary>
    public Card? TryGet(ObjectRef reference)
    {
        foreach (var player in Players)
        {
            foreach (var zone in ZoneTypes)
            {
                var cards = player.Zones.GetZone(zone).CardsView;
                for (var i = 0; i < cards.Count; i++)
                {
                    if (cards[i] is Card card && card.InstanceId == reference.CardId)
                        return card.Ref == reference ? card : null;
                }
            }
        }

        return null;
    }
}
