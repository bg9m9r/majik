using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Simulation;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// The one entry point that builds a game: its players, its services and its
/// cards. <c>GameFacade.Create</c> builds a live game through
/// <see cref="Build(GameSetup)"/>, the bot's search copies one through
/// <see cref="BuildCopy"/>, and code that needs services outside any game
/// takes <see cref="BuildDetached"/>. All three are wired by one function.
///
/// <para>The build ORDER is part of the contract: object ids are minted in
/// construction order under <see cref="DeterministicIdScope"/>, so players,
/// then each seat's deck, then each seat's sideboard. Changing it breaks
/// id-identical replay.</para>
/// </summary>
public static class GameBuilder
{
    public static Game Build(GameSetup setup) => Build(setup, host: null);

    /// <summary><paramref name="host"/> wires up whoever runs the game (agents,
    /// event subscriptions) before any observer and before any card exists.</summary>
    internal static Game Build(GameSetup setup, Action<Game>? host)
    {
        ArgumentNullException.ThrowIfNull(setup);

        // CR 806.3 — the seating: as listed, or drawn for the setup's seed.
        // Everything below is built in seating order, so a replay of the same
        // setup mints the same ids.
        var seats = Seating(setup);
        var players = seats.Select(seat => new Player(seat.Name, seat.Life)).ToArray();
        var spectator = new Player("spectator", 0);

        var services = ComposeServices(() => players.ToArray(), setup.Cards);
        var game = new Game(players, services, setup.Options, setup.Clock)
        {
            Spectator = spectator,
            PlayersAsSetUp = setup.Seats.Select(seat => players[IndexOfSeat(seats, seat)]).ToArray(),
        };

        // Whatever the host, the observers and the card builds register is this
        // game's.
        using var scope = game.EnterScope();
        host?.Invoke(game);
        foreach (var observer in setup.Options.Observers) observer.Attach(game);

        for (var i = 0; i < players.Length; i++) AddToLibrary(game, players[i], seats[i].Deck);
        for (var i = 0; i < players.Length; i++)
        {
            if (seats[i].Sideboard is { } sideboard) AddToSideboard(game, players[i], sideboard);
        }

        foreach (var observer in setup.Options.Observers) observer.Built(game);
        return game;
    }

    /// <summary>CR 806.3 — the setup's seats in seating order: as listed, or
    /// shuffled by the setup's seating seed.</summary>
    private static IReadOnlyList<SeatSetup> Seating(GameSetup setup)
    {
        if (setup.SeatingSeed is not { } seed) return setup.Seats;
        var seats = setup.Seats.ToList();
        new Majik.Core.Random.GameRandom(seed).Shuffle(seats);
        return seats;
    }

    /// <summary>Where the seat object <paramref name="seat"/> sits. By
    /// reference: two seats of a setup may be equal in every field.</summary>
    private static int IndexOfSeat(IReadOnlyList<SeatSetup> seats, SeatSetup seat)
    {
        for (var i = 0; i < seats.Count; i++)
        {
            if (ReferenceEquals(seats[i], seat)) return i;
        }
        throw new InvalidOperationException("The seat is not in the seating.");
    }

    /// <summary>
    /// A simulated copy of the game <paramref name="players"/> sit in: its own
    /// services, composed as a live game's are, and players and cards copied by
    /// <see cref="GameStateCloner"/>, whose behaviour is bound to those
    /// services (#4148). The copy keeps the source game's options but none of
    /// its observers: a watcher watches one game, never the bot's copies.
    /// Players seated in no game (a hand-made position) give a copy with
    /// default options.
    /// </summary>
    /// <param name="cards">The card data the copy casts from; null casts no
    /// instant or sorcery.</param>
    internal static (Game Game, ClonedGame State) BuildCopy(
        IReadOnlyList<Player> players,
        Majik.Core.Stack.Stack? liveStack = null,
        TurnState? liveTurnState = null,
        ICardRepository? cards = null)
    {
        ArgumentNullException.ThrowIfNull(players);

        // Composed BEFORE the players are copied: every service the copied
        // behaviour captured becomes the copy's own.
        IReadOnlyList<Player> copies = [];
        var services = ComposeServices(() => copies, cards);
        var state = GameStateCloner.Clone(players, liveStack, liveTurnState, new SimServices(services));
        copies = state.Players;
        // #4001 — seated, so an effect resolving in the copy reads the copy's
        // services (ResolvingGame), never the live game's.
        var game = new Game(state.Players, services, OptionsForACopy(players));
        // CR 608.2h — what the source game remembers of objects that are gone.
        foreach (var memory in players.Select(p => p.Memory).Distinct())
            game.Memory.CopyFrom(memory, state.CardMap, state.PlayerMap);
        // CR 607.2a — and what each object has exiled.
        foreach (var links in players.Select(p => p.ExileLinks).Distinct())
            game.ExileLinks.CopyFrom(links, state.CardMap);
        CarryLifeGainReplacements(players, services.Replacements);
        return (game, state);
    }

    /// <summary>
    /// A game nobody plays: the services of a built game, wired the same way,
    /// and no card. For code that needs services outside any game (building a
    /// card for its printed shape, asking whether a spell has a definition);
    /// nothing registered on them reaches a live game.
    /// </summary>
    /// <param name="seats">Names of the players to make and seat, if the caller
    /// needs any. A caller's own player is never seated here: that would take
    /// them out of their game.</param>
    public static Game BuildDetached(params string[] seats)
    {
        ArgumentNullException.ThrowIfNull(seats);
        var players = seats.Select(name => new Player(name)).ToArray();
        return new Game(players, ComposeServices(() => players.ToArray(), cards: null), new GameOptions());
    }

    private static GameOptions OptionsForACopy(IReadOnlyList<Player> players) =>
        players.Select(p => p.Game).FirstOrDefault(g => g is not null) is { Options: { } source } game
            ? source with
            {
                Observers = Array.Empty<IGameObserver>(),
                // CR 800.1 — the rules of the source game's start, whoever is
                // in the copy.
                StartRules = game.Start,
                // The copy's own set: it shares no collection with its source (#4148).
                LandsBuiltFromText = new HashSet<string>(source.LandsBuiltFromText, StringComparer.Ordinal),
            }
            : new GameOptions();

    /// <summary>
    /// The source game's life-gain replacements ("players can't gain life" from
    /// a permanent, "your opponents can't gain life this turn") hold in the
    /// copy too: the copy's permanents don't make their own (their
    /// while-on-battlefield registrations close over the source game), so the
    /// source's are carried over. They match players by id or cover all.
    /// </summary>
    private static void CarryLifeGainReplacements(IReadOnlyList<Player> sources, ReplacementBus copy)
    {
        if (sources.Select(p => p.Replacements).FirstOrDefault(b => b is not null) is { } source)
            foreach (var effect in source.Registered<LifeGainIntent>())
                copy.Register(effect);
    }

    /// <summary>One set of services, wired to each other.</summary>
    /// <param name="players">The game's roster: what continuous effects
    /// enumerate (CR 110.2, 611.2c — a controller-scoped grant sees every
    /// battlefield), what the card-build path reads and who priority passes
    /// between.</param>
    internal static GameServices ComposeServices(
        Func<IReadOnlyList<Player>> players,
        ICardRepository? cards)
    {
        var bus = new EventBus();
        var replacements = new ReplacementBus();
        // CR 613 — on the live bus: every event invalidates the CDA cache, and
        // effects added and removed are published.
        var effects = new ContinuousEffectsService(bus) { PlayersProvider = players };
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);
        var zones = new ZoneService(bus, replacements);
        stack.ZoneService = zones;
        var sba = new StateBasedActions(bus, zones, triggers, replacements);
        var resolver = new StackResolver(bus, zones, sba);
        // #3728 — one attack-restriction registry per game: the cards built for
        // it register their attack taxes on it, combat reads it, and the run
        // installs it as the ambient registry.
        var attackRestrictions = new AttackRestrictionRegistry();
        var combat = new CombatFlow(bus, sba, replacements, attackRestrictions: attackRestrictions, effects: effects);

        var priority = new PriorityManager(players, stack, bus, triggers);

        return new GameServices(effects, replacements, triggers, bus, zones, stack, players,
            attackRestrictions, sba, resolver, combat, new LandDropTracker(),
            new ControlPlayerRegistry(), new ExtraTurnQueue(), priority, new TurnState(), cards);
    }

    /// <summary>Build each shell for <paramref name="owner"/> into their library.</summary>
    private static void AddToLibrary(Game game, Player owner, IReadOnlyList<ICard> shells)
    {
        foreach (var shell in shells)
        {
            var card = DeckCardBuilder.BuildForGame(shell, owner, game);
            owner.Zones.GetZone(ZoneType.Library).AddCard(card);
        }
    }

    /// <summary>CR 100.4 / 408 — build each shell for <paramref name="owner"/>
    /// into their sideboard, by the same route as the main deck.</summary>
    internal static void AddToSideboard(Game game, Player owner, IReadOnlyList<ICard> shells)
    {
        foreach (var shell in shells)
        {
            var card = DeckCardBuilder.BuildForGame(shell, owner, game);
            card.SetZone(ZoneType.Sideboard);
            owner.Zones.Sideboard.AddCard(card);
        }
    }
}
