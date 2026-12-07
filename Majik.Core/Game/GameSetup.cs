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
}

/// <summary>One seat of a <see cref="GameSetup"/>.</summary>
/// <param name="Name">The player's name.</param>
/// <param name="Deck">The deck's card shells, built in this order. All of
/// them go to the library, except the seat's <see cref="Commanders"/>.</param>
/// <param name="Sideboard">The sideboard's card shells (CR 100.4), if any.</param>
/// <param name="Life">The starting life total (CR 103.4); null is the
/// format's (<see cref="FormatRules.StartingLife"/>: 20, or 40 in Commander,
/// CR 903.7).</param>
public sealed record SeatSetup(
    string Name,
    IReadOnlyList<ICard> Deck,
    IReadOnlyList<ICard>? Sideboard = null,
    int? Life = null)
{
    /// <summary>
    /// CR 903.3 — the seat's commanders: none, or the one or two shells of
    /// <see cref="Deck"/> (the same objects) designated as such (two with a
    /// partner ability, CR 702.124). They start the game face up in the
    /// command zone (CR 903.6). A game whose format has commanders
    /// (<see cref="FormatRules.HasCommanders"/>) needs at least one per seat;
    /// any other format has none. Whether the card may be a commander is deck
    /// construction (<see cref="DeckValidator"/>), not checked here.
    /// </summary>
    public IReadOnlyList<ICard> Commanders { get; init; } = Array.Empty<ICard>();
}

/// <summary>
/// What is fixed for one game when it is built. A process-wide switch or test
/// seam is read here once, so every card of the game is built the same way
/// whatever happens to it later.
/// </summary>
public sealed record GameOptions
{
    /// <summary>The format the game is played in: the one its decks are
    /// checked against (<see cref="DeckValidator"/>), and whose
    /// <see cref="GameFormats.Rules"/> say how the game starts.</summary>
    public GameFormat Format { get; init; } = GameFormat.Modern;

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
