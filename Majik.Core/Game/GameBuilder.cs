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

        var rules = setup.Options.Format.Rules();
        RequireCommanders(setup, rules);
        // CR 806.3 — the seating: as listed, or drawn for the setup's seed.
        // Everything below is built in seating order, so a replay of the same
        // setup mints the same ids, and a seat's life, deck, commanders and
        // sideboard go to the player the seat became.
        var seats = Seating(setup);
        var players = seats
            .Select(seat => new Player(seat.Name, seat.Life ?? rules.StartingLife)).ToArray();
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

        for (var i = 0; i < players.Length; i++) AddDeck(game, players[i], seats[i]);
        // CR 903.9b — each commander's return to the command zone, on the
        // game's bus with every other replacement effect.
        CommanderReturnReplacement.Register(game);
        for (var i = 0; i < players.Length; i++)
        {
            if (seats[i].Sideboard is { } sideboard) AddToSideboard(game, players[i], sideboard);
        }

        foreach (var observer in setup.Options.Observers) observer.Built(game);
        return game;
    }

    /// <summary>CR 806.3 — the setup's seats in seating order: as listed, or
    /// shuffled by the setup's seating seed. The seed's first value is left to
    /// the starting-player draw (<c>GameFacade.FirstPlayerSlot</c>, CR 103.1):
    /// a shuffle that took it too would decide who begins, when one seed draws
    /// both (#5035).</summary>
    private static IReadOnlyList<SeatSetup> Seating(GameSetup setup)
    {
        if (setup.SeatingSeed is not { } seed) return setup.Seats;
        var seats = setup.Seats.ToList();
        var random = new Majik.Core.Random.GameRandom(seed);
        random.Next(seats.Count);
        random.Shuffle(seats);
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

        // #4757 — the copy's own id sequence and clock. A copy is made on the
        // flow of the game it copies (the bot is asked for a decision inside
        // the live run), where that game's are the ambient ones.
        var source = players.Select(p => p.Game).FirstOrDefault(g => g is not null);
        var ids = (source?.IdSource ?? DeterministicIdScope.Current) is DeterministicIdSource theirs
            ? theirs.ForACopy()
            : DeterministicIdSource.ForACopyOfNoSource();
        var clock = (source?.Clock ?? LogicalClockScope.Current) is LogicalClock running
            ? running.ForACopy()
            : new LogicalClock();

        // CR 601.3 — the casting restrictions the copy starts from are those of
        // the game running here, read before the copy's own stores are the
        // ambient ones (#4441).
        var casting = Majik.Core.Rules.CastingRestrictions.Running;

        // Composed BEFORE the players are copied: every service the copied
        // behaviour captured becomes the copy's own.
        IReadOnlyList<Player> copies = [];
        var services = ComposeServices(() => copies, cards);
        // Everything ambient is the copy's while it is made: a copied card
        // that is given an id, a timestamp or "the game's" service as it is
        // built or placed takes the copy's, and the source game's id sequence,
        // clock and layer caches are not touched.
        using var scope = new CompositeScope(
            services.Registries.Install(), LogicalClockScope.Push(clock), DeterministicIdScope.Push(ids));
        var state = GameStateCloner.Clone(players, liveStack, liveTurnState, new SimServices(services), casting);
        copies = state.Players;
        // #4001 — seated, so an effect resolving in the copy reads the copy's
        // services (ResolvingGame), never the live game's.
        // CR 903.3 — the copy's cards and players have their source's ids, so
        // the same cards are its commanders; the record and its counts are
        // the copy's own, made by the rebinder like everything else (#4757).
        var commanders = source is null ? new CommanderState() : (CommanderState)state.Rebinder.Rebind(source.Commanders)!;
        var game = Game.ForACopy(state.Players, services, OptionsForACopy(source), clock, ids, commanders, source);
        // What an object did this turn is read against the turn (CR 602.5b).
        if (source is not null)
        {
            game.TurnNumber = source.TurnNumber;
            game.ReplayInstances.CopyFrom(source.ReplayInstances);
        }
        // CR 608.2h — what the source game remembers of objects that are gone.
        foreach (var memory in players.Select(p => p.Memory).Distinct())
            game.Memory.CopyFrom(memory, state.CopyOf, state.PlayerMap, state.Rebinder);
        // CR 607.2a — and what each object has exiled.
        foreach (var links in players.Select(p => p.ExileLinks).Distinct())
            game.ExileLinks.CopyFrom(links, state.CardMap);
        CarryLifeReplacements(players, services.Replacements, state.Rebinder);
        // The copy effects share the game's rebinder; restore their registrations on its own services
        // once the players are seated and their existing registrations have been carried.
        foreach (var effect in services.Effects.RegisteredEffects.OfType<DefinedEffect>().Where(e => e.Copy is not null).ToArray())
            effect.Copy!.RestoreInGameCopy(services.Effects);
        foreach (var player in game.Players)
            if (player.Speed > 0) Keywords.SpeedRules.RegisterTrigger(player, services.Triggers);
        // CR 903.9b — the copy's own, over its own Commander state.
        CommanderReturnReplacement.Register(game);
        if (source is not null) CarryDefeats(source, services, state);
        return (game, state);
    }

    // CR 704.5v — a defeat ability waiting or on the stack keeps its Siege alive in the copy too.
    // A method of its own: a closure over the cloner's state in BuildCopy would be shared with the
    // lambda the copy's services keep, and would hand the copy the source game's objects.
    private static void CarryDefeats(Game source, GameServices services, ClonedGame state)
    {
        TriggeredAbility Copied(TriggeredAbility live) => (TriggeredAbility)state.Rebinder.Rebind(live)!;
        services.Stack.CarryDefeatsFrom(source.Services.Stack, Copied);
        services.Triggers.CarryWaitingDefeatsFrom(source.Services.Triggers, Copied);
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

    /// <summary>
    /// A game nobody plays that knows the pool: the place a copy effect builds the card it copies, to
    /// take what that build registers (CR 707.2). It has its own services and ids, so the build touches
    /// nothing of the game the copy is in; its registrations are made again for the copy.
    /// </summary>
    internal static (Game Game, Player Seat) BuildTemplate(ICardRepository? cards, string seat, GameOptions options)
    {
        var player = new Player(seat);
        var players = new[] { player };
        var buildOptions = new GameOptions
        {
            RouteThroughNamedFactories = options.RouteThroughNamedFactories,
            LandsBuiltFromText = options.LandsBuiltFromText,
        };
        return (new Game(players, ComposeServices(() => players.ToArray(), cards), buildOptions), player);
    }

    private static GameOptions OptionsForACopy(Game? sourceGame) =>
        sourceGame?.Options is { } source
            ? source with
            {
                Observers = Array.Empty<IGameObserver>(),
                // CR 800.1 — the rules of the source game's start, whoever is
                // in the copy.
                StartRules = sourceGame.Start,
                // The copy's own set: it shares no collection with its source (#4148).
                LandsBuiltFromText = new HashSet<string>(source.LandsBuiltFromText, StringComparer.Ordinal),
            }
            : new GameOptions();

    /// <summary>
    /// The source game's life replacements ("players can't gain life" from
    /// a permanent, "your opponents can't gain life this turn") hold in the
    /// copy too: the copy's permanents don't make their own (their
    /// while-on-battlefield registrations close over the source game), so the
    /// source's are carried over, each as the copy's own effect (#4757): its
    /// source is the copy's permanent and what it reads is the copy's, so it
    /// ends when that permanent leaves in the copy and never reads or touches
    /// the source game. They match players by id or cover all.
    /// </summary>
    private static void CarryLifeReplacements(IReadOnlyList<Player> sources, ReplacementBus copy, SimRebinder rebinder)
    {
        if (sources.Select(p => p.Replacements).FirstOrDefault(b => b is not null) is not { } source)
            return;
        Carry<LifeGainIntent>();
        Carry<LifeLossIntent>();

        void Carry<TIntent>() where TIntent : class
        {
            foreach (var effect in source.Registered<TIntent>())
                copy.Register((IReplacementEffect<TIntent>)rebinder.Rebind(effect)!);
        }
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
        bus.Subscribe<Domain.DomainEvents.TriggeredAbilityTriggeredEvent>(Keywords.SpeedRules.NoteTrigger);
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

    /// <summary>
    /// CR 903.3 / 702.124g — a format with commanders has one or two per seat,
    /// each one of the seat's deck shells; any other format has none.
    /// </summary>
    private static void RequireCommanders(GameSetup setup, FormatRules rules)
    {
        foreach (var seat in setup.Seats)
        {
            var commanders = seat.Commanders;
            if (!rules.Deck.HasCommander)
            {
                if (commanders.Count > 0)
                    throw new ArgumentException(
                        $"{seat.Name} names a commander, but {setup.Options.Format} has none (CR 903.3).", nameof(setup));
                continue;
            }
            if (commanders.Count is < 1 or > 2)
                throw new ArgumentException(
                    $"{seat.Name} names {commanders.Count} commanders; a {setup.Options.Format} deck has one, "
                    + "or two with a partner ability (CR 903.3, 702.124g).", nameof(setup));
            for (var i = 0; i < commanders.Count; i++)
            {
                if (!seat.Deck.Any(shell => ReferenceEquals(shell, commanders[i])))
                    throw new ArgumentException(
                        $"{seat.Name}'s commander {commanders[i].Name} is not one of the shells of the seat's deck.",
                        nameof(setup));
                if (i > 0 && ReferenceEquals(commanders[0], commanders[i]))
                    throw new ArgumentException($"{seat.Name} names the same card as a commander twice.", nameof(setup));
            }
        }
    }

    /// <summary>
    /// Build each shell of the seat's deck for <paramref name="owner"/>, in
    /// deck order: into their library, or, for a commander, face up into their
    /// command zone (CR 103.2c, 903.6), as that card is designated (CR 903.3).
    /// Nothing is announced: the game has not begun.
    /// </summary>
    private static void AddDeck(Game game, Player owner, SeatSetup seat)
    {
        foreach (var shell in seat.Deck)
        {
            var card = DeckCardBuilder.BuildForGame(shell, owner, game);
            game.ReplayInstances.Setup(game, owner, card, "Deck");
            if (seat.Commanders.Count > 0 && seat.Commanders.Any(c => ReferenceEquals(c, shell)))
            {
                card.SetZone(ZoneType.Command);
                owner.Zones.Command.AddCard(card);
                game.Commanders.Designate((Card)card, owner, game.Services.Cards);
            }
            else
            {
                owner.Zones.GetZone(ZoneType.Library).AddCard(card);
                // CR 613.7d: a card is made as a library card, so no zone change stamps it.
                ((Card)card).StampAsSetUp(game.Timestamps);
            }
        }
    }

    /// <summary>CR 100.4 / 408 — build each shell for <paramref name="owner"/>
    /// into their sideboard, by the same route as the main deck.</summary>
    internal static void AddToSideboard(Game game, Player owner, IReadOnlyList<ICard> shells)
    {
        foreach (var shell in shells)
        {
            var card = DeckCardBuilder.BuildForGame(shell, owner, game);
            game.ReplayInstances.Setup(game, owner, card, "Sideboard");
            card.SetZone(ZoneType.Sideboard);
            owner.Zones.Sideboard.AddCard(card);
        }
    }
}
