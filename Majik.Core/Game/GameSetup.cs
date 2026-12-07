using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Rules;

namespace Majik.Core.Game;

/// <summary>What <see cref="GameBuilder.Build(GameSetup)"/> builds a game from.</summary>
/// <param name="Seats">The players in seat order, at least two.</param>
/// <param name="Cards">The card data deck cards are built and cast from; null
/// for a game of hand-made cards.</param>
/// <param name="Options">Per-game choices and observers.</param>
public sealed record GameSetup(
    IReadOnlyList<SeatSetup> Seats,
    ICardRepository? Cards,
    GameOptions Options)
{
    /// <summary>The game's logical clock (<see cref="Game.Clock"/>), for a
    /// caller that supplies one; null gives the game its own. One clock serves
    /// one game, so it is not an option a simulated copy inherits.</summary>
    public ILogicalClock? Clock { get; init; }

    /// <summary>CR 806.3 — null seats the players as <see cref="Seats"/> lists
    /// them (the setup fixes the seating). A seed seats them at random for that
    /// seed: <see cref="Game.Players"/> is then the drawn seating, which turn
    /// order follows (CR 103.1), and <see cref="Game.PlayersAsSetUp"/> still
    /// answers in the order of <see cref="Seats"/>. Who plays first is chosen
    /// separately, when the game is started.</summary>
    public int? SeatingSeed { get; init; }
}

/// <summary>One seat of a <see cref="GameSetup"/>.</summary>
/// <param name="Name">The player's name.</param>
/// <param name="Deck">The library's card shells, added in this order.</param>
/// <param name="Sideboard">The sideboard's card shells (CR 100.4), if any.</param>
/// <param name="Life">The starting life total (CR 103.4).</param>
public sealed record SeatSetup(
    string Name,
    IReadOnlyList<ICard> Deck,
    IReadOnlyList<ICard>? Sideboard = null,
    int Life = 20);

/// <summary>
/// What is fixed for one game when it is built. A process-wide switch or test
/// seam is read here once, so every card of the game is built the same way
/// whatever happens to it later.
/// </summary>
public sealed record GameOptions
{
    /// <summary>The constructed format the game is played in: the one its
    /// decks are checked against (<see cref="DeckValidator"/>). No rule of
    /// play reads it.</summary>
    public GameFormat Format { get; init; } = GameFormat.Modern;

    /// <summary>The rules of the game's start that depend on how many players
    /// begin it (first draw, free mulligan). Null takes them from the number
    /// of seats (<see cref="Majik.Core.Game.StartRules.For"/>, CR 800.1); a
    /// variant with its own (Brawl's free mulligan with two players,
    /// CR 903.12) sets them. Read through <see cref="Game.Start"/>.</summary>
    public StartRules? StartRules { get; init; }

    /// <summary>Whether factory-backed cards are built by their
    /// <c>[CardName]</c> factory (<see cref="FactoryRouting"/>).</summary>
    public bool RouteThroughNamedFactories { get; init; } = FactoryRouting.RouteThroughNamedFactories;

    /// <summary>Test seam: lands this game builds from their text
    /// (<see cref="LandsBuiltByDefinition.BuildFromTextFor"/>). The game's own
    /// set: a game shares no collection with another, a simulated copy of it
    /// included (#4148).</summary>
    internal IReadOnlySet<string> LandsBuiltFromText { get; init; } =
        new HashSet<string>(LandsBuiltByDefinition.BuiltFromTextOnThisFlow, StringComparer.Ordinal);

    /// <summary>Watchers attached to the game as it is built.</summary>
    public IReadOnlyList<IGameObserver> Observers { get; init; } = Array.Empty<IGameObserver>();
}

/// <summary>
/// Something that watches one game without being part of its rules (the
/// invariant checker, #4465). Given to <see cref="GameBuilder"/> in
/// <see cref="GameOptions.Observers"/>; one instance watches one game.
/// </summary>
public interface IGameObserver
{
    /// <summary>The services exist and the players are seated; no card is built yet.</summary>
    void Attach(Game game) { }

    /// <summary>Every card of the setup is in its zone; the game has not started.</summary>
    void Built(Game game) { }
}
