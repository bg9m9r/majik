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
    /// separately, when the game is started; when no one chooses,
    /// <c>GameFacade.FirstPlayerSlot</c> draws it (CR 103.1), and the same
    /// seed may be used for both.</summary>
    public int? SeatingSeed { get; init; }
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
    /// (<see cref="DeckRules.HasCommander"/>) needs at least one per seat;
    /// any other format has none. Whether the card may be a commander is deck
    /// construction (<see cref="DeckValidator"/>), not checked here.
    /// </summary>
    public IReadOnlyList<ICard> Commanders { get; init; } = Array.Empty<ICard>();

    /// <summary>
    /// The seat of a deck list, the same list <see cref="DeckValidator"/>
    /// checks: one shell per copy, in list order, and the entries the list
    /// marks (<see cref="DeckListEntry.IsCommander"/>) are the seat's
    /// <see cref="Commanders"/> (CR 903.3). So a deck's commander is named
    /// once, in its list. Builds only; whether the deck is legal is the
    /// validator's.
    /// </summary>
    /// <exception cref="ArgumentException">A name is not in the card data.</exception>
    public static SeatSetup FromDeckList(
        string name,
        IReadOnlyList<DeckListEntry> mainboard,
        ICardRepository cards,
        IReadOnlyList<DeckListEntry>? sideboard = null,
        int? life = null)
    {
        ArgumentNullException.ThrowIfNull(mainboard);
        ArgumentNullException.ThrowIfNull(cards);
        var commanders = new List<ICard>();
        List<ICard> Shells(IReadOnlyList<DeckListEntry> entries, bool main)
        {
            var shells = new List<ICard>();
            foreach (var entry in entries)
            {
                var entity = cards.GetByName(entry.Name)
                    ?? throw new ArgumentException($"{entry.Name} is not in the card data.", nameof(mainboard));
                for (var i = 0; i < entry.Count; i++)
                {
                    var shell = DeckCardShellBuilder.Build(entity);
                    shells.Add(shell);
                    if (main && entry.IsCommander) commanders.Add(shell);
                }
            }
            return shells;
        }
        var deck = Shells(mainboard, main: true);
        return new SeatSetup(name, deck, sideboard is null ? null : Shells(sideboard, main: false), life)
        {
            Commanders = commanders,
        };
    }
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

    /// <summary>
    /// #4884 — false in every game a player plays: a card is refused until
    /// its done record proves every printed line
    /// (<see cref="CardRecords"/>). True only in a game built to develop and
    /// prove cards, where such a card may be cast so that its lines can be
    /// proved: the test projects make it their default
    /// (<see cref="CardRecords.ProvingGamesByDefault"/>), read here once as
    /// the game's options are made. Internal: a client, a server or a bot
    /// host cannot set it, so no game a player plays has it true.
    /// </summary>
    internal bool UnprovedCardsArePlayable { get; init; } = CardRecords.ProvingGamesByDefault;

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
