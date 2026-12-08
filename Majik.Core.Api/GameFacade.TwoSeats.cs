using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;

namespace Majik.Core.Api;

/// <summary>
/// The two-seat names the desktop client and the two-player tests use, each one
/// a line over the seat list. This file is the only place in the API that names
/// two players, and it goes when the client reads the list
/// (Majik-Gaming-LLC/majik.client#188). Engine, server and bot code uses
/// <see cref="Seats"/>, <see cref="ReplaceAgent"/> and
/// <see cref="Create(GameSetup)"/>.
/// </summary>
public sealed partial class GameFacade
{
    /// <summary>The first seat, <c>Seats[0]</c>.</summary>
    public Player Alice => Seats[0];

    /// <summary>The second seat, <c>Seats[1]</c>.</summary>
    public Player Bob => Seats[1];

    /// <summary><see cref="ReplaceAgent"/> for <c>Seats[0]</c>.</summary>
    public void ReplaceAliceAgent(IPlayerAgent agent) => ReplaceAgent(Seats[0].Id, agent);

    /// <summary><see cref="ReplaceAgent"/> for <c>Seats[1]</c>.</summary>
    public void ReplaceBobAgent(IPlayerAgent agent) => ReplaceAgent(Seats[1].Id, agent);

    /// <summary>A two-seat game: <see cref="Create(GameSetup)"/> with these two
    /// decks. It names no commanders, so a format that has them
    /// (<see cref="GameFormat.Commander"/>) is refused: build that game with
    /// <see cref="Create(GameSetup)"/> and <see cref="SeatSetup.Commanders"/>.</summary>
    /// <exception cref="ArgumentException">The format has commanders
    /// (CR 903.3).</exception>
    public static GameFacade Create(
        string aliceName,
        string bobName,
        IReadOnlyList<ICard> aliceDeck,
        IReadOnlyList<ICard> bobDeck,
        ICardRepository? cardRepo = null,
        ReplacementBus? replacements = null,
        bool? routeThroughNamedFactories = null,
        GameFormat format = GameFormat.Modern)
    {
        // An externally supplied replacement bus is ignored: cards register on
        // the game's own, which its ZoneService reads.
        var options = new GameOptions { Format = format };
        // Per-game routing policy: an explicit argument pins it for THIS game
        // (concurrency-safe kill-switch, no process-wide mutation).
        if (routeThroughNamedFactories is { } route) options = options with { RouteThroughNamedFactories = route };
        return Create(new GameSetup(
            [new SeatSetup(aliceName, aliceDeck), new SeatSetup(bobName, bobDeck)], cardRepo, options));
    }
}
