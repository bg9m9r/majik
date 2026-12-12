using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// One game: its players, its services and its options. Built only by
/// <see cref="GameBuilder"/>, be it live, a simulated copy (the bot's search) or
/// detached. Every seated player reaches it through <see cref="Player.Game"/>.
/// </summary>
public sealed partial class Game
{
    /// <summary>Seats <paramref name="players"/> in the game.</summary>
    internal Game(IReadOnlyList<Player> players, GameServices services, GameOptions options, ILogicalClock? clock = null)
    {
        Players = players;
        DayNight.Changed = () => Keywords.DayboundNightbound.Reconcile(this, designationChanged: true);
        Services = services;
        Options = options;
        PlayersAsSetUp = players;
        Start = options.StartRules ?? StartRules.For(players.Count);
        Clock = clock ?? new LogicalClock();
        // #3887 — every player's life gain and counters consult the game's
        // replacement bus (CR 614.1); #4001 — and every effect resolving in
        // this game finds its services through its players (ResolvingGame).
        foreach (var player in players) player.AttachGame(this);
    }

    /// <summary>The seated players, in seat order (not turn order).</summary>
    public IReadOnlyList<Player> Players { get; }

    public DayNightState DayNight { get; } = new();

    /// <summary>The players in the order the setup listed their seats: the
    /// same as <see cref="Players"/> unless the seating was drawn at random
    /// (<see cref="GameSetup.SeatingSeed"/>, CR 806.3).</summary>
    public IReadOnlyList<Player> PlayersAsSetUp { get; internal init; }

    /// <summary>
    /// The rules of this game's start, fixed by the number of players that
    /// began it (CR 800.1) or by <see cref="GameOptions.StartRules"/>: whether
    /// the starting player skips their first draw (CR 103.8a, 103.8c) and how
    /// many mulligans are free (CR 103.5c). A player leaving the game does not
    /// change them, and a simulated copy has its source's.
    /// </summary>
    public StartRules Start { get; }

    /// <summary>The game's services, composed once and never replaced.</summary>
    public GameServices Services { get; }

    /// <summary>What was chosen for this game when it was built.</summary>
    public GameOptions Options { get; }

    internal Action<ModalResolution>? ObserveModalResolution { get; set; }

    /// <summary>CR 903 — the game's commanders and what is counted for each.
    /// Empty in a game without commanders.</summary>
    public CommanderState Commanders { get; internal init; } = new();

    /// <summary>
    /// CR 506 to 511 — the combat being fought: what each attacking creature
    /// attacks, who blocks whom, which attackers are blocked. Null when no
    /// creature is attacking: before attackers are declared (CR 508.1k) and
    /// once every creature has been removed from combat (CR 511.3). A
    /// simulated copy made during a combat is in that combat.
    /// </summary>
    public Majik.Core.Combat.CombatState? Combat { get; private set; }

    /// <summary>CR 506.2, 508.1k — a combat begins with
    /// <paramref name="attackingPlayer"/> attacking; anything left of an
    /// earlier one is gone.</summary>
    internal Majik.Core.Combat.CombatState BeginCombat(Player attackingPlayer)
    {
        RequireSeated(attackingPlayer);
        Combat = new Majik.Core.Combat.CombatState(this, attackingPlayer);
        Services.Effects.BumpGeneration();
        return Combat;
    }

    /// <summary>CR 511.3 — every creature, planeswalker and battle is removed
    /// from combat.</summary>
    internal void EndCombat()
    {
        Combat = null;
        Services.Effects.BumpGeneration();
    }

    /// <summary>CR 603.10a / 608.2h — the last known information of this game.</summary>
    internal LastKnownStore Memory { get; } = new();

    /// <summary>CR 607.2a — which cards each object of this game has exiled.</summary>
    internal ExileLinks ExileLinks { get; } = new();

    internal Func<ICard, ZoneType, ICardObservation?>? ObserveCard { get; set; }

    internal ReplayInstances ReplayInstances { get; } = new();

    private IDeterministicIdSource? _idSource;
    private bool _hasStartingPosition;

    /// <summary>
    /// CR 613.7 — the game's logical clock, owned from build
    /// (<see cref="GameSetup.Clock"/>): what is built, placed and run in this
    /// game is stamped by it, so a starting position is older than anything
    /// that enters in the game.
    /// </summary>
    public ILogicalClock Clock { get; private set; }

    /// <summary>
    /// CR 613.7 — the game's one timestamp authority: every stamp an object,
    /// a counter or a continuous effect of this game has is made by it, on
    /// <see cref="Clock"/>.
    /// </summary>
    public TimestampAuthority Timestamps => _timestamps ??= new TimestampAuthority(() => Clock, PlayersInApnapOrder);

    /// <summary>CR 101.4 — the players from the active player on, in turn
    /// order; in seat order before the first turn.</summary>
    private IReadOnlyList<Player> PlayersInApnapOrder() =>
        Services.Effects.ActivePlayer is { } active ? ApnapOrdering.Players(Players, active) : Players;

    private TimestampAuthority? _timestamps;

    /// <summary>
    /// Make this game the current async flow's game until disposed: the static
    /// registries resolve this game's stores
    /// (<see cref="GameServices.Registries"/>), its <see cref="Clock"/> is the
    /// ambient one and, once the game has been started, so is its id source.
    /// Whatever builds, changes or runs the game does it inside this scope.
    /// Scopes nest: a simulated copy entered on a live game's flow restores the
    /// live game's on dispose.
    /// </summary>
    public IDisposable EnterScope() => new CompositeScope(
        EnterRegistryScope(),
        LogicalClockScope.Push(Clock),
        _idSource is { } ids ? DeterministicIdScope.Push(ids) : null);

    /// <summary>
    /// A new card named <paramref name="name"/> for <paramref name="owner"/>,
    /// built from the game's card data by the route a deck card takes
    /// (<see cref="DeckCardBuilder"/>). In no zone: <see cref="Place"/> puts it
    /// in one.
    /// </summary>
    public ICard CreateCard(Player owner, string name)
    {
        RequireSeated(owner);
        var entity = Services.Cards?.GetByName(name)
            ?? throw new ArgumentException(
                Services.Cards is null ? "This game has no card data." : $"unknown card: {name}", nameof(name));
        using var scope = EnterScope();
        return DeckCardBuilder.BuildForGame(DeckCardShellBuilder.Build(entity), owner, this);
    }

    /// <summary>
    /// The driver of this game with <paramref name="agents"/> answering for its
    /// players, in seat order: to run it (<see cref="GameDriver.RunGameAsync"/>)
    /// or to take its turns apart (<see cref="GameDriver.Open"/>).
    /// </summary>
    /// <param name="rng">The run's random source; null seeds one at random.</param>
    public GameDriver Drive(
        IReadOnlyDictionary<Player, Majik.Core.Players.Agents.IPlayerAgent> agents,
        Majik.Core.Random.GameRandom? rng = null)
    {
        using var scope = EnterScope();
        return new GameDriver(this, Players, agents, rng);
    }

    private void RequireSeated(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!Players.Any(seated => ReferenceEquals(seated, player)))
            throw new ArgumentException($"{player.Name} is not seated in this game.", nameof(player));
    }

    /// <summary>
    /// Put <paramref name="card"/> into <paramref name="player"/>'s
    /// <paramref name="zone"/> as part of a starting position: the card as it
    /// would be had it got there on an earlier turn. It leaves whatever zone
    /// list holds it. On the battlefield it is under <paramref name="player"/>'s
    /// control, what it registers while there is made in this game's services
    /// (CR 611.3a), it is in the game's layers (CR 613), stamped by the game's
    /// <see cref="Clock"/> (CR 613.7d), a planeswalker has its printed loyalty
    /// (CR 306.5b) and it has no summoning sickness (CR 302.6). In every zone its
    /// triggered abilities are bound for that zone. A card that changes zone
    /// this way is a new object, as after any zone change (CR 400.7): an
    /// <see cref="ObjectRef"/> taken before no longer names it.
    ///
    /// <para>Nothing of an entry happens: no move is announced, so nothing
    /// triggers on it (CR 603.6a) or counts it as having entered, no
    /// replacement applies (enters tapped, enters with counters, "as enters"
    /// choices, CR 614.1c-e) and nothing is attached. A caller that needs those
    /// moves the card through the game.</para>
    /// </summary>
    /// <returns><paramref name="card"/>.</returns>
    public ICard Place(Player player, ICard card, ZoneType zone)
    {
        RequireSeated(player);
        ArgumentNullException.ThrowIfNull(card);

        using var scope = EnterScope();
        // What the card registers as it arrives goes into the game's stores. The
        // seats' services, which that looks up, are lent for the placement only:
        // registering them is the run's (RegisterSeatServices).
        using var seats = GameRegistries.InstallSeatLookups();
        RegisterSeatServices(Players, Services.EventBus, Services.Zones, Services.Effects, Services.Triggers);
        ReplayInstances.Setup(this, player, card, zone.ToString());
        Services.Zones.CommitStartingPosition((Card)card, (Zone)player.Zones.GetZone(zone));
        // CR 903.9a — a commander that starts in a graveyard or in exile got
        // there on an earlier turn, when its owner left it there.
        if (zone is ZoneType.Graveyard or ZoneType.Exile && Commanders.IsCommander(card))
            Commanders.NoteOwnerLeftItThere(card);
        // No move is announced, which is what binds a card's abilities otherwise.
        Services.Triggers.BindCard(card);
        _hasStartingPosition = true;
        return card;
    }

    /// <summary>
    /// Register a game's services for its seats in the current registry stores
    /// (<see cref="GameRegistries.InstallSeatLookups"/> lists those), which is
    /// how card behaviour finds them (CR 603.6a, 614, 613): a run does this as
    /// it starts, and <see cref="Place"/> for as long as it places. The one list
    /// of what a seat is given; the run adds its random source and agents.
    /// </summary>
    /// <param name="turnOrder">The seated players; "each opponent" reads them in this order (CR 102.4).</param>
    internal static void RegisterSeatServices(
        IReadOnlyList<Player> turnOrder,
        IEventBus? eventBus,
        ZoneService zones,
        ContinuousEffectsService? effects,
        TriggerManager triggers)
    {
        foreach (var p in turnOrder)
        {
            if (eventBus is not null) EventBusRegistry.Set(p, eventBus);
            ZoneServiceRegistry.Set(p, zones);
            if (effects is not null) ContinuousEffectsServiceProvider.Set(p, effects);
        }
        GamePlayersRegistry.Set(turnOrder);
        TriggerManagerRegistry.Set(triggers);
        // CR 603.3b — triggers go on the stack player by player in turn order.
        triggers.TurnOrder = turnOrder;
        if (eventBus is not null) EventBusRegistry.SetDefault(eventBus);
        if (effects is not null) ContinuousEffectsServiceProvider.SetDefault(effects);
        // No ZoneServiceRegistry default: a player of no seat finds no zone service.
    }

    /// <summary>This game's registry stores only, for work off the run's flow
    /// that may happen at any time (a snapshot for a client, a concession): the
    /// caller's clock and id source stay, so it cannot advance the sequence a
    /// replay depends on.</summary>
    internal IDisposable EnterRegistryScope() => Services.Registries.Install();

    /// <summary>The clock a run of this game uses: <see cref="Clock"/>, unless
    /// the start supplies its own, which becomes the game's. A game with a
    /// starting position refuses another clock: its permanents are already
    /// stamped by this one.</summary>
    internal ILogicalClock UseClock(ILogicalClock? supplied)
    {
        if (supplied is null || ReferenceEquals(supplied, Clock)) return Clock;
        if (_hasStartingPosition)
            throw new InvalidOperationException(
                "This game has a starting position stamped by its own clock (CR 613.7d): "
                + "give the clock when the game is built (GameSetup.Clock), not when it is started.");
        Clock = supplied;
        // CR 613.7d: the cards were stamped by the clock the game was built
        // with. The run's clock stamps them again in the same order, so no
        // stamp of the old clock is left to compare with one of the new.
        foreach (var player in Players)
        {
            foreach (var zone in ZoneTypes)
            {
                foreach (var card in player.Zones.GetZone(zone).CardsView)
                    if (card is Card set) set.StampAsSetUp(Timestamps);
            }
        }

        return Clock;
    }

    /// <summary>The id source the game is started with. Before that (the deck
    /// build) the caller's ambient one applies, which is what fixes a replay's
    /// ids.</summary>
    internal void StartWith(IDeterministicIdSource idSource)
    {
        ArgumentNullException.ThrowIfNull(idSource);
        // A copy keeps the source it was built with: a run of it, started on
        // the flow of the game it copies, must not mint that game's ids.
        if (CopyIdSource is null) _idSource = idSource;
    }

    /// <summary>The id source a run of this game uses whatever the caller's
    /// ambient one is: a simulated copy's own (#4757). Null in every other
    /// game.</summary>
    internal IDeterministicIdSource? CopyIdSource { get; private init; }

    /// <summary>The id source this game mints from once started; before that,
    /// null (the caller's ambient one applies).</summary>
    internal IDeterministicIdSource? IdSource => _idSource;

    /// <summary>A simulated copy's game: it mints its ids from
    /// <paramref name="ids"/> from the start.</summary>
    internal static Game ForACopy(
        IReadOnlyList<Player> players, GameServices services, GameOptions options, ILogicalClock clock,
        IDeterministicIdSource ids, CommanderState commanders, Game? source)
    {
        var game = new Game(players, services, options, clock) { CopyIdSource = ids, _idSource = ids, Commanders = commanders };
        if (source is not null) game.DayNight.RestoreDesignation(source.DayNight.Designation);
        // CR 506 — a copy made during a combat is in that combat: the record
        // names cards and players by id, which are the same in the copy.
        if (source?.Combat is { } combat) game.Combat = new Majik.Core.Combat.CombatState(game, combat);
        return game;
    }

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
            foreach (var permission in player.ManaPaymentPermissions)
                if (permission.Ref == reference) return permission;
            foreach (var zone in ZoneTypes)
            {
                var cards = player.Zones.GetZone(zone).CardsView;
                for (var i = 0; i < cards.Count; i++)
                {
                    if (cards[i] is Card card && card.Ref.CardId == reference.CardId)
                        return card.Ref == reference ? card : null;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// CR 603.10a / 608.2h — the object <paramref name="reference"/> names, as it
    /// last existed on the battlefield or the stack. The record the move that
    /// ended it took: later moves of the same card do not change it. Null for an
    /// object that has not left either zone, and for one that nothing has
    /// referred to since an earlier turn.
    /// </summary>
    public ObjectSnapshot? LastKnown(ObjectRef reference) => Memory.Of(reference);

    /// <summary>
    /// CR 608.2h — what an effect that asks about the object
    /// <paramref name="reference"/> names reads: the object while it exists,
    /// otherwise <see cref="LastKnown"/>.
    /// </summary>
    public IObjectView? CurrentOrLastKnown(ObjectRef reference) =>
        TryGet(reference) is { } card ? new CurrentObjectView(card) : LastKnown(reference);

    /// <summary>
    /// CR 607.2a — the cards exiled with the object <paramref name="source"/>
    /// names that are still there. They stay linked to that object, never to a
    /// later object of the same card (CR 400.7).
    /// </summary>
    public IReadOnlyList<ICard> ExiledWith(ObjectRef source) => ExileLinks.Of(source);

    /// <summary>
    /// CR 608.2h — drop the last known information nothing can ask for any more:
    /// of every object that no spell or ability on the stack, trigger waiting for
    /// it, delayed trigger or continuous effect refers to. Done as a turn begins,
    /// so a turn keeps all of its own.
    /// </summary>
    internal void ForgetUnreferencedObjects()
    {
        var holders = Services.Stack.GetAll().Cast<object>()
            .Concat(Services.Triggers.WaitingOrDelayed)
            .Concat(Services.Effects.RegisteredEffects)
            .OfType<IHoldsObjects>();
        var held = holders.SelectMany(h => h.HeldObjects).ToHashSet();
        Memory.KeepOnly(held);
        // A link nothing can read any more goes with it.
        ExileLinks.Prune(source => held.Contains(source) || TryGet(source) is not null);
    }

    /// <summary>How many objects' last known information is being kept.</summary>
    internal int RememberedObjectCount => Memory.Count;
}
