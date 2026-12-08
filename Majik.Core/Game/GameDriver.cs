using Majik.Core.Abilities;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// Top-level game loop. Alternates active player each turn, calls
/// <see cref="TurnDriver"/>, and stops as soon as a player has lost OR
/// the turn cap is reached.
///
/// Phase 25 wiring:
///   1. Shuffle each player's library via <see cref="Majik.Core.Random.GameRandom"/>
///   2. Choose starting player — caller-supplied (CR 103.2/103.4/103.7
///      decision made upstream) or, when unspecified, a random coin flip
///   3. Each player runs the <see cref="MulliganController"/> (London)
///   4. Normal turn loop; whether the first player skips their first draw is
///      the game's <see cref="StartRules"/> (CR 103.8a, 103.8c)
/// </summary>
public sealed class GameDriver
{
    private readonly IReadOnlyList<Player> _players;
    private readonly IReadOnlyDictionary<Player, IPlayerAgent> _agents;
    private readonly TurnDriver _turnDriver;
    private readonly StateBasedActions _sba;
    private readonly Majik.Core.Random.GameRandom _rng;
    private readonly Majik.Core.Events.IEventBus? _eventBus;
    private readonly ZoneService _zoneService;
    private readonly TriggerManager _triggerManager;
    private readonly Majik.Core.Effects.ContinuousEffectsService? _continuousEffects;
    private readonly ExtraTurnQueue _extraTurns;

    // Determinism (PLAN 08 prerequisite): the per-game monotonic logical clock
    // that assigns ORDER-DETERMINING timestamps (trigger APNAP, layer ordering,
    // legend / planeswalker-uniqueness ETB order, delayed-trigger event fences).
    // Installed as the ambient clock for the whole RunGameAsync flow so every
    // object constructed while the game advances — on any threadpool thread the
    // async continuation resumes on — reads from THIS game's clock. A fresh
    // clock per game replaces wall-clock UtcNow; given (seed, command order) the
    // sequence of assigned timestamps is reproducible.
    private readonly ILogicalClock _logicalClock;

    // PLAN 08 — the per-game deterministic OBJECT-ID source. Installed as the
    // ambient id source for the whole RunGameAsync flow (same AsyncLocal pattern
    // as the logical clock above), so every Card / Spell / ability / Target /
    // Emblem constructed while the game advances mints its portal-facing id from
    // THIS game's seed-derived sequence instead of Guid.NewGuid(). Given the
    // same (seed, command order) the Nth id is reproducible — the load-bearing
    // piece that makes GameFacade.FromSnapshot replay ID-IDENTICAL. Seeded from
    // the game RNG seed by default so it's reproducible without extra plumbing.
    private readonly IDeterministicIdSource _idSource;

    // CR 720 — per-game registry of "control another player" grants. Effects
    // (Mindslaver, Emrakul) call ControlPlayer.Grant against this; the
    // TurnDriver consumes a pending grant at the controlled player's
    // turn-start and the ControlAware agent map reroutes that player's
    // decisions to the controller for the turn.
    private readonly Majik.Core.Players.ControlPlayerRegistry _controlPlayers;

    /// <summary>Effects that grant an extra turn enqueue here; the loop
    /// consults this before round-robin advancement.</summary>
    public ExtraTurnQueue ExtraTurns => _extraTurns;

    /// <summary>CR 720 — registry of active "control another player" grants.
    /// Effects (Mindslaver's activated ability, Emrakul's cast trigger) call
    /// <see cref="Majik.Core.Players.ControlPlayerRegistry.GrantControl"/> on
    /// this to take control of an opponent's next turn.</summary>
    public Majik.Core.Players.ControlPlayerRegistry ControlPlayers => _controlPlayers;

    /// <summary>Determinism (PLAN 08 prerequisite): the per-game logical clock
    /// this driver installs as ambient for the duration of <see cref="RunGameAsync"/>.</summary>
    public ILogicalClock LogicalClock => _logicalClock;

    /// <summary>
    /// The result of a run. <see cref="Winner"/> is the one player left in the
    /// game, or null (a draw, or a run that stopped with two or more in it).
    /// </summary>
    public sealed record GameResult(int TurnsPlayed, Player? Winner, Player? StartingPlayer)
    {
        /// <summary>
        /// The result as a standing: every player, how and on which turn they
        /// left, and the winner if there is one. The same record for two
        /// players (two rows) as for five.
        /// </summary>
        public GameStanding Standing { get; init; } =
            new(Array.Empty<StandingRow>(), Winner);
    }

    /// <summary>The result of a run that stopped after <paramref name="turns"/> turns.</summary>
    private GameResult ResultAfter(int turns, Player? winner, Player? startingPlayer) =>
        new(turns, winner, startingPlayer)
        {
            Standing = _game?.Standing ?? GameStanding.Of(_players, Array.Empty<Departure>()),
        };

    /// <summary>The game's own attack restrictions, installed as the ambient
    /// registry while the game runs; null installs a fresh one.</summary>
    private readonly Majik.Core.Combat.AttackRestrictionRegistry? _attackRestrictions;

    /// <summary>The game being driven; null for a driver over services
    /// assembled by hand.</summary>
    private readonly Game? _game;

    /// <summary>The rules of the game's start (<see cref="Game.Start"/>).</summary>
    private readonly StartRules _start;

    /// <summary>The driver of <paramref name="game"/>: every service is the
    /// game's own. <paramref name="turnOrder"/> is the game's players, first
    /// player first.</summary>
    internal GameDriver(
        Game game,
        IReadOnlyList<Player> turnOrder,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        Majik.Core.Random.GameRandom? rng = null,
        Func<Player, IAutoPassPrefsView?>? autoPassPrefsProvider = null,
        Func<GameContext, bool>? isPassOnlyDeadWindow = null,
        Func<DateTime>? clock = null,
        ILogicalClock? logicalClock = null,
        IDeterministicIdSource? idSource = null)
        : this(turnOrder, agents,
            game.Services.Stack, game.Services.Zones, game.Services.Triggers, game.Services.Resolver,
            game.Services.StateBasedActions, game.Services.Priority, game.Services.Combat,
            game.Services.ControlPlayers, game.Services.ExtraTurns, game.Services.TurnState,
            rng, game.Services.EventBus,
            // Without card data there is no resolver, and an instant or sorcery
            // is rotated back into hand instead of cast.
            Majik.Core.CardData.SpellDefinitionResolverFactory.Create(game.Services.Cards, game.Services),
            game.Services.Effects, game.Services.LandDrops,
            autoPassPrefsProvider, isPassOnlyDeadWindow, clock, game.UseClock(logicalClock), idSource, game.Start,
            DecisionsOf(game))
    {
        _game = game;
    }

    /// <summary>The agent the driver asks <paramref name="player"/>'s questions
    /// of: the controller's while another player controls them (CR 720.1),
    /// through the game's decisions channel when the driver has a game.</summary>
    internal IPlayerAgent AgentFor(Player player) => _agents[player];

    private static Majik.Core.Decisions.DecisionChannel DecisionsOf(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return game.Services.Decisions;
    }

    /// <summary>A driver over services assembled by hand (unit harnesses); a
    /// game is driven through the <see cref="Game"/> constructor.</summary>
    public GameDriver(
        IReadOnlyList<Player> players,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        Majik.Core.Stack.Stack stack,
        ZoneService zoneService,
        TriggerManager triggerManager,
        StackResolver stackResolver,
        StateBasedActions stateBasedActions,
        PriorityManager priorityManager,
        CombatFlow combatFlow,
        Majik.Core.Random.GameRandom? rng = null,
        Majik.Core.Events.IEventBus? eventBus = null,
        Func<Majik.Core.Cards.ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?>? spellDefinitionResolver = null,
        Majik.Core.Effects.ContinuousEffectsService? continuousEffects = null,
        LandDropTracker? landDropTracker = null,
        Func<Player, IAutoPassPrefsView?>? autoPassPrefsProvider = null,
        Func<GameContext, bool>? isPassOnlyDeadWindow = null,
        Func<DateTime>? clock = null,
        ILogicalClock? logicalClock = null,
        IDeterministicIdSource? idSource = null)
        : this(players, agents, stack, zoneService, triggerManager, stackResolver, stateBasedActions,
            priorityManager, combatFlow, new Majik.Core.Players.ControlPlayerRegistry(), new ExtraTurnQueue(),
            new TurnState(), rng, eventBus, spellDefinitionResolver, continuousEffects, landDropTracker,
            autoPassPrefsProvider, isPassOnlyDeadWindow, clock, logicalClock, idSource,
            // No game to ask: the rules follow the number of players given (CR 800.1).
            StartRules.For(players?.Count ?? 0))
    {
    }

    private GameDriver(
        IReadOnlyList<Player> players,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        Majik.Core.Stack.Stack stack,
        ZoneService zoneService,
        TriggerManager triggerManager,
        StackResolver stackResolver,
        StateBasedActions stateBasedActions,
        PriorityManager priorityManager,
        CombatFlow combatFlow,
        Majik.Core.Players.ControlPlayerRegistry controlPlayers,
        ExtraTurnQueue extraTurns,
        TurnState turnState,
        Majik.Core.Random.GameRandom? rng,
        Majik.Core.Events.IEventBus? eventBus,
        Func<Majik.Core.Cards.ICard, Player, Majik.Core.Stack.Stack?, SpellDefinition?>? spellDefinitionResolver,
        Majik.Core.Effects.ContinuousEffectsService? continuousEffects,
        LandDropTracker? landDropTracker,
        Func<Player, IAutoPassPrefsView?>? autoPassPrefsProvider,
        Func<GameContext, bool>? isPassOnlyDeadWindow,
        Func<DateTime>? clock,
        ILogicalClock? logicalClock,
        IDeterministicIdSource? idSource,
        StartRules startRules,
        Majik.Core.Decisions.DecisionChannel? decisions = null)
    {
        _start = startRules;
        _controlPlayers = controlPlayers;
        _extraTurns = extraTurns;
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _attackRestrictions = combatFlow.AttackRestrictions;
        // Determinism (PLAN 08 prerequisite): own a logical clock for the game.
        // Callers that want reproducible ordering (replay / determinism tests)
        // pass an explicit clock; otherwise default to a fresh per-game one.
        _logicalClock = logicalClock ?? new LogicalClock();
        // CR 720 — route every agent lookup through the control registry so a
        // controlled player's decisions go to the controller's agent during
        // the controlled turn. Transparent when no control is active (the
        // wrapper returns the queried player's own agent). Every downstream
        // consumer (TurnDriver, PriorityLoop, CombatFlow, mulligan / opening-
        // hand subscribers) reads from this single wrapped map.
        IReadOnlyDictionary<Player, IPlayerAgent> controlAware = new Majik.Core.Players.Agents.ControlAwareAgentMap(
            agents ?? throw new ArgumentNullException(nameof(agents)),
            _controlPlayers);
        // #4609 — then each seat's agent is asked through the game's decisions
        // channel (DecisionChannel.Through): every question the driver, its
        // turns and what resolves in them put to an agent is a decision of the
        // channel. Control is applied first, so a controlled player's question
        // is a decision for that player, answered by the controller's agent
        // (CR 720.1); the other order would record it as the controller's own.
        _agents = decisions is null ? controlAware : decisions.Through(controlAware);
        _sba = stateBasedActions ?? throw new ArgumentNullException(nameof(stateBasedActions));
        _rng = rng ?? new Majik.Core.Random.GameRandom();
        // PLAN 08 — default the deterministic id source to one seeded from this
        // game's RNG seed. Replay rebuilds with the SAME seed (GameSnapshot.Seed)
        // so the rebuilt game mints the SAME id sequence → id-identical replay.
        // Callers can pass an explicit source to pin a different sequence.
        _idSource = idSource ?? new DeterministicIdSource(_rng.Seed);
        _eventBus = eventBus;
        _zoneService = zoneService ?? throw new ArgumentNullException(nameof(zoneService));
        _triggerManager = triggerManager ?? throw new ArgumentNullException(nameof(triggerManager));
        _continuousEffects = continuousEffects;

        // CR 500.7 — Emrakul's "After that turn, that player takes an extra
        // turn" rider. When a control grant carrying the rider ends (the
        // controlled turn finishes, TurnDriver calls ClearActiveControl), the
        // registry asks us to schedule the controlled player's extra turn.
        // Enqueue onto the same ExtraTurnQueue the turn loop already drains
        // before round-robin advancement, so the extra turn is taken directly
        // after the controlled turn.
        _controlPlayers.ScheduleExtraTurnAfterControl =
            controlled => _extraTurns.EnqueueExtraTurn(controlled);

        // CR 305.2 — a full game ALWAYS needs a LandDropTracker so the
        // per-turn one-land cap is enforced in PriorityLoop. Default-
        // construct one when callers don't supply one (older call sites
        // pre-date the param). Without this, bots — whose PlayLand
        // proposals are validated only inside PriorityLoop against this
        // tracker — could play unbounded lands in a single main phase.
        var tracker = landDropTracker ?? new LandDropTracker();

        _turnDriver = new TurnDriver(
            // CR 720 — pass the control-aware wrapped map (not the raw
            // agents) so the driver's per-player agent lookups reroute to
            // the controller during a controlled turn, plus the registry so
            // the driver can consume/clear control at turn boundaries.
            players, _agents, stack, zoneService, triggerManager,
            stackResolver, stateBasedActions, priorityManager, combatFlow,
            eventBus: eventBus,
            spellDefinitionResolver: spellDefinitionResolver,
            continuousEffects: continuousEffects,
            // CR 514.2 / CR 615 — the game's replacement bus (the one every
            // zone move consults), so "this turn" replacement and prevention
            // effects expire at cleanup.
            replacements: zoneService.Replacements,
            landDropTracker: tracker,
            // Slice 5a — forward server-side auto-pass plumbing down to
            // each per-round PriorityLoop. Null = pre-Slice-5a behaviour.
            autoPassPrefsProvider: autoPassPrefsProvider,
            isPassOnlyDeadWindow: isPassOnlyDeadWindow,
            clock: clock,
            controlRegistry: _controlPlayers,
            turnState: turnState,
            startRules: startRules);
    }

    // ── Taking a run apart: what a test or a scenario drives (Game.Drive) ──

    /// <summary>
    /// Open a run without playing it: this game's registry stores, clock and id
    /// source on the current async flow, and its services, random source and
    /// agents registered for its seats, as <see cref="RunGameAsync"/> does as
    /// it starts. No shuffle, mulligan or turn. It is the first player's turn 1,
    /// precombat main. Dispose to leave.
    /// </summary>
    public IDisposable Open()
    {
        var scope = EnterRunScope();
        RegisterAmbientRegistries();
        SetPosition(_players[0], 1, StepStateType.PreCombatMain);
        return scope;
    }

    /// <summary>Make it <paramref name="activePlayer"/>'s turn
    /// <paramref name="turnNumber"/>, in <paramref name="step"/>, announcing
    /// nothing (no "at the beginning of" trigger).</summary>
    public void SetPosition(Player activePlayer, int turnNumber, StepStateType step)
    {
        ArgumentNullException.ThrowIfNull(activePlayer);
        _turnDriver.SetPosition(activePlayer, turnNumber, step);
    }

    /// <summary>The step in progress ends and <paramref name="step"/> begins
    /// (CR 500.4, 500.6): mana empties and the step is announced. Its
    /// turn-based actions (untap, draw, combat declarations) are not taken:
    /// <see cref="RunTurnAsync"/> takes a whole turn.</summary>
    public void BeginStep(StepStateType step) => _turnDriver.BeginStep(step);

    /// <summary>A priority round in the current step (CR 117): state-based
    /// actions, waiting triggers, each player's agent, resolution, until all
    /// pass with the stack empty.</summary>
    public Task PriorityRoundAsync(CancellationToken ct = default) => _turnDriver.PriorityRoundAsync(ct);

    /// <summary><paramref name="actor"/> takes <paramref name="action"/> with
    /// priority in the current step, through the checks, costs and prompts of a
    /// real game. Nothing resolves. False when the engine refused it.</summary>
    public Task<bool> ActAsync(Player actor, PriorityAction action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(action);
        return _turnDriver.ActAsync(actor, action, ct);
    }

    /// <summary>The context the game gives <paramref name="self"/> with priority in the current step.</summary>
    public GameContext ContextFor(Player self) => _turnDriver.ContextFor(self);

    /// <summary>One whole turn of <paramref name="activePlayer"/>, untap to cleanup.</summary>
    public Task RunTurnAsync(Player activePlayer, int turnNumber, CancellationToken ct = default) =>
        _turnDriver.RunTurnAsync(activePlayer, turnNumber, ct);

    /// <summary>
    /// Install everything ambient a run of this game reads: its registry
    /// stores, its logical clock and its deterministic id source.
    ///
    /// <para>PLAN 08 — an id source the CALLER already installed (a replay
    /// harness that spans the board build and the run with one) is continued,
    /// not restarted, so run-minted ids do not collide with the board's; it is
    /// pushed again here so the run owns it for its whole async flow, whatever
    /// the caller's scope does next. Otherwise the driver's seed-derived source
    /// is used, so a replay with the same seed mints the same ids.</para>
    /// </summary>
    private IDisposable EnterRunScope()
    {
        // #4757 — a simulated copy mints its own ids, never those of the game
        // whose flow it is run on.
        var idSource = _game?.CopyIdSource ?? DeterministicIdScope.Current ?? _idSource;
        if (_game is not null)
        {
            _game.StartWith(idSource);
            return _game.EnterScope();
        }

        // Services assembled by hand have no Game to hold the stores: this run's own.
        return new CompositeScope(
            new GameRegistries(_attackRestrictions ?? new Majik.Core.Combat.AttackRestrictionRegistry()).Install(),
            LogicalClockScope.Push(_logicalClock),
            DeterministicIdScope.Push(idSource));
    }

    /// <summary>
    /// CR 701.20 / CR 603.6a / CR 614 — seed this game's per-player RNG, event
    /// bus and zone service into the active ambient registry stores so factory
    /// / effect closures (SearchSpellFactory tutors, Primeval Titan,
    /// fetchlands, …) can resolve the live randomness source, publish
    /// <c>LibraryShuffledEvent</c>, and route library→battlefield moves through
    /// <see cref="Majik.Core.Services.ZoneService.MoveCard"/> without a
    /// parameter-threading rewrite. Called from <see cref="RunGameAsync"/>
    /// inside <see cref="EnterRunScope"/>, so these registrations land in this
    /// game's own stores (concurrent matches stay isolated; entries are
    /// reclaimed with the game).
    /// </summary>
    private void RegisterAmbientRegistries()
    {
        // The event bus, zone service, layers, seats and trigger manager: what a
        // starting position is placed with too (Game.Place).
        Game.RegisterSeatServices(_players, _eventBus, _zoneService, _continuousEffects, _triggerManager);

        // CR 701.20 — the run's random source.
        foreach (var p in _players)
        {
            Majik.Core.Random.GameRandomRegistry.Set(p, _rng);
        }
        Majik.Core.Random.GameRandomRegistry.SetDefault(_rng);

        // CR 720 — ControlPlayerRegistryProvider is left unregistered, so
        // take-control effects do nothing in a real game, as before: a bot
        // controller faults once they work (Majik-Gaming-LLC/majik#4569).

        // Seed the per-game AgentRegistry store from the driver's own agent
        // map (the real per-seat agents — control rerouting only affects the
        // indexer, not enumeration). Effect closures that prompt a player
        // (fetchland tutors, Sakura-Tribe Elder, Path to Exile, …) resolve
        // their agent via AgentRegistry.Get; seeding it INSIDE the per-game
        // scope here means the live full-game path no longer relies on the
        // process-global static the GameFacade ctor used to write to. (The
        // GameFacade also registers its seats for the single-round StartAsync
        // path, which installs its own scope.)
        // The registry holds the seat's own agent, not the one that asks it
        // through the channel: it is where the channel finds who answers.
        foreach (var kvp in _agents)
        {
            Majik.Core.Players.Agents.AgentRegistry.Set(
                kvp.Key, kvp.Value is Majik.Core.Decisions.ChannelAgent through ? through.Agent : kvp.Value);
        }
    }

    public async Task<GameResult> RunGameAsync(
        int maxTurns = 30,
        int? startingPlayerIndex = null,
        CancellationToken ct = default)
    {
        // This game's registry stores, logical clock and deterministic id
        // source, for the whole run: the AsyncLocal values flow across every
        // await continuation, so everything constructed or resolved while the
        // game advances reads THIS game's, and concurrent games stay apart.
        using var scope = EnterRunScope();
        RegisterAmbientRegistries();

        // CR 103.1 — shuffle libraries.
        foreach (var p in _players)
        {
            ShuffleLibrary(p);
        }

        var startingIndex = ResolveStartingIndex(startingPlayerIndex);
        var startingPlayer = _players[startingIndex];

        await RunMulligansAsync(startingIndex, ct);

        // CR 103.5 — opening-hand check (Leyline alt-cost + reveal-from-hand).
        if (_eventBus is not null)
        {
            await RunOpeningHandCheckAsync(startingIndex);
        }

        return await RunTurnLoopAsync(startingIndex, startingPlayer, maxTurns, ct);
    }

    /// <summary>CR 103.2 / 103.4 / 103.7 — resolve the starting seat. In a
    /// real match the pre-game die roll + play/draw decision is settled
    /// upstream and encoded in <paramref name="startingPlayerIndex"/>. When
    /// no index is supplied (bot-vs-bot sims, unit tests that want CR 103.2
    /// randomness) fall back to a random pick (coin flip for 2 players,
    /// generalised to N).</summary>
    private int ResolveStartingIndex(int? startingPlayerIndex)
    {
        if (startingPlayerIndex is not { } idx) return _rng.Next(_players.Count);
        if (idx < 0 || idx >= _players.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startingPlayerIndex),
                $"startingPlayerIndex {idx} is outside [0,{_players.Count}).");
        }
        return idx;
    }

    /// <summary>CR 103.5 — the London mulligan, each player in turn order
    /// from the starting player. CR 103.5c — the game's start rules say how
    /// many of a player's mulligans are free.</summary>
    private async Task RunMulligansAsync(int startingIndex, CancellationToken ct)
    {
        var mulligan = new MulliganController();
        var startingPlayer = _players[startingIndex];
        for (var i = 0; i < _players.Count; i++)
        {
            var p = _players[(startingIndex + i) % _players.Count];
            var ctx = new GameContext(
                p, _players, startingPlayer, 0, StepStateType.Untap,
                new Majik.Core.Stack.Stack());
            await mulligan.RunAsync(p, _agents[p], ctx, ct: ct, freeMulligans: _start.FreeMulligans);
        }
    }

    /// <summary>CR 103.5 — attach the opening-hand subscribers (Leyline
    /// alt-cost CR 702.95, reveal-from-opening-hand CR 603.7 follow-ups),
    /// then publish OpeningHandCheckEvent in turn order ("starting with the
    /// starting player").</summary>
    private async Task RunOpeningHandCheckAsync(int startingIndex)
    {
        var leylineAltCost = new OpeningHandLeylineAlternativeCost(_zoneService, _agents);
        leylineAltCost.Attach(_eventBus!);

        // Leyline subscribes first → reveals run after Leylines settle.
        var revealLook4 = new OpeningHandRevealLook4Trigger(_agents, _triggerManager);
        revealLook4.Attach(_eventBus!);

        // Chancellor-style "reveal → add mana at first main phase" riders.
        var revealAddMana = new OpeningHandRevealAddManaTrigger(_agents, _triggerManager);
        revealAddMana.Attach(_eventBus!);

        for (var i = 0; i < _players.Count; i++)
        {
            var seat = _players[(startingIndex + i) % _players.Count];
            var snapshot = seat.Zones.Hand.GetCards().ToList();
            await _eventBus!.PublishAsync(
                new Majik.Core.Events.OpeningHandCheckEvent(seat, snapshot));
        }
    }

    /// <summary>Main turn loop: SBA → loss check → pick next active seat
    /// (CR 500.7 extra-turn queue takes precedence over round-robin) →
    /// RunTurnAsync. Stops when only one (or zero) players remain alive or
    /// the turn cap is hit.</summary>
    private Task<GameResult> RunTurnLoopAsync(
        int startingIndex, Player startingPlayer, int maxTurns, CancellationToken ct)
        => RunTurnsFromAsync(
            startingActiveIndex: startingIndex,
            startingTurnNumber: 0,
            maxTurns: maxTurns,
            startingPlayer: startingPlayer,
            ct: ct);

    /// <summary>
    /// Shared turn-loop body. Runs FULL turns (via
    /// <see cref="TurnDriver.RunTurnAsync"/>) starting at
    /// <paramref name="startingTurnNumber"/> + 1, advancing the active-seat
    /// index from <paramref name="startingActiveIndex"/>, up to
    /// <paramref name="maxTurns"/> total turns played in this call.
    ///
    /// <para>Both <see cref="RunTurnLoopAsync"/> (which seeds it with
    /// startingTurnNumber=0) and <see cref="ResumeGameAsync"/> (which seeds it
    /// with the already-resumed turn number so subsequent FULL turns follow)
    /// delegate here — one loop, no forking.</para>
    /// </summary>
    private async Task<GameResult> RunTurnsFromAsync(
        int startingActiveIndex,
        int startingTurnNumber,
        int maxTurns,
        Player startingPlayer,
        CancellationToken ct)
    {
        var turnNumber = startingTurnNumber;
        var activeIndex = startingActiveIndex;
        while (turnNumber < maxTurns)
        {
            await _sba.CheckStateBasedActionsAsync(
                _players,
                _players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList()).ConfigureAwait(false);

            if (TryFinalizeOnSurvivorCount(turnNumber, startingPlayer) is { } early)
                return early;

            // CR 500.7 — extra-turn queue takes precedence over round-robin.
            Player active;
            if (_extraTurns.TryDequeueNext(out var extra))
            {
                active = extra!;
            }
            else
            {
                active = _players[activeIndex];
                activeIndex = (activeIndex + 1) % _players.Count;
            }

            // CR 800.4k — the turn of a player who has left the game does not
            // begin: it is no turn, so it has no number. CR 800.4m — what
            // lasted until that turn ends now, when it would have begun.
            if (active.HasLost)
            {
                _turnDriver.TurnOfAPlayerWhoLeftWouldBegin(active, turnNumber + 1);
                continue;
            }

            turnNumber++;
            await _turnDriver.RunTurnAsync(active, turnNumber, ct);
        }

        await _sba.CheckStateBasedActionsAsync(
            _players,
            _players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList()).ConfigureAwait(false);
        var stillAlive = _players.Where(p => !p.HasLost).ToList();
        return ResultAfter(
            turnNumber, stillAlive.Count == 1 ? stillAlive[0] : null, startingPlayer);
    }

    /// <summary>
    /// Resume the engine at a cloned mid-game position WITHOUT shuffling
    /// libraries or running mulligans — preserving the cloned board state.
    ///
    /// <para>Enters the same scope as <see cref="RunGameAsync"/>
    /// (<see cref="EnterRunScope"/>) so all subsystem closures resolve the
    /// correct per-sandbox instances. Then:</para>
    /// <list type="number">
    ///   <item>Runs the partial (resumed) turn via
    ///     <see cref="TurnDriver.RunTurnFromPhaseAsync"/> — skipping untap,
    ///     upkeep, draw, and turn-tracker resets — from
    ///     <paramref name="resumePhase"/> to end of turn.</item>
    ///   <item>Continues FULL turns from <paramref name="turnNumber"/> + 1 up
    ///     to <paramref name="maxTurns"/> via the shared
    ///     <see cref="RunTurnsFromAsync"/> loop, alternating from
    ///     <paramref name="activePlayer"/>'s opponent.</item>
    /// </list>
    /// </summary>
    /// <param name="resumePhase">The phase at which to re-enter the current turn.</param>
    /// <param name="activePlayer">The active player for the current (partial) turn.</param>
    /// <param name="turnNumber">The turn number of the current (partial) turn.</param>
    /// <param name="maxTurns">Total turn cap (same semantics as
    ///   <see cref="RunGameAsync"/>). Must be &gt; <paramref name="turnNumber"/>
    ///   for any subsequent turns to run.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="attackersDeclared">Root block search: this game is a copy
    ///   made in the declare blockers step, and its combat
    ///   (<see cref="Game.Combat"/>) is the source game's declared attack.
    ///   Only meaningful when <paramref name="resumePhase"/> is
    ///   <see cref="PhaseStateType.Combat"/> — the partial turn then enters
    ///   combat PAST the declaration (CR 509, the blocker ask). False runs
    ///   the combat phase from its beginning.</param>
    public async Task<GameResult> ResumeGameAsync(
        PhaseStateType resumePhase,
        Player activePlayer,
        int turnNumber,
        int maxTurns,
        CancellationToken ct = default,
        bool attackersDeclared = false)
    {
        // The same scope RunGameAsync enters, so every trigger / effect / id /
        // registry call inside this sandbox run resolves against THIS game's
        // instances, not the live game's flow it was started on. A copy's
        // stores already hold the casting restrictions it was copied with
        // (#4441).
        using var scope = EnterRunScope();
        RegisterAmbientRegistries();

        // Check terminal condition before doing any work.
        if (TryFinalizeOnSurvivorCount(turnNumber, activePlayer) is { } early)
            return early;

        // Resume the partial turn at the requested phase (no untap/upkeep/draw).
        await _turnDriver.RunTurnFromPhaseAsync(activePlayer, turnNumber, resumePhase, ct, attackersDeclared);

        // After the resumed partial turn, check terminal again.
        if (TryFinalizeOnSurvivorCount(turnNumber, activePlayer) is { } afterPartial)
            return afterPartial;

        // Find the index of the active player so the next turn advances to their opponent.
        var activeIndex = 0;
        for (var i = 0; i < _players.Count; i++)
        {
            if (ReferenceEquals(_players[i], activePlayer)) { activeIndex = i; break; }
        }
        // Advance to the next seat (the opponent's seat).
        var nextActiveIndex = (activeIndex + 1) % _players.Count;

        // Run full turns from turnNumber+1 up to maxTurns via the shared loop.
        return await RunTurnsFromAsync(
            startingActiveIndex: nextActiveIndex,
            startingTurnNumber: turnNumber,
            maxTurns: maxTurns,
            startingPlayer: activePlayer,
            ct: ct);
    }

    /// <summary>If exactly one (or zero) players remain alive, build the
    /// terminating <see cref="GameResult"/>. Returns null when the game
    /// should continue.</summary>
    private GameResult? TryFinalizeOnSurvivorCount(int turnNumber, Player startingPlayer)
    {
        var alive = _players.Where(p => !p.HasLost).ToList();
        if (alive.Count == 1) return ResultAfter(turnNumber, alive[0], startingPlayer);
        if (alive.Count == 0) return ResultAfter(turnNumber, null, startingPlayer);
        return null;
    }

    private void ShuffleLibrary(Player p)
    {
        // CR 103.1 — pre-game shuffle. Use the new IZone.Shuffle primitive
        // so the shared LibraryShuffle helper publishes a single
        // LibraryShuffledEvent ("game-start" reason) on the event bus.
        Majik.Core.Zones.LibraryShuffle.ShuffleLibrary(p, "game-start");
    }
}
