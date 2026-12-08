using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Api;

/// <summary>
/// Per-game aggregate exposed to the outside world. Wraps a live engine
/// (event bus, stack, players, trigger manager, priority loop) with a
/// command/state/events interface that's safe to ship over HTTP/JSON.
///
/// Two run modes:
/// - <see cref="StartAsync"/> runs a single priority round starting with the
///   first seat (legacy Phase-9 behavior used by most existing tests).
/// - <see cref="StartFullGameAsync"/> runs the full
///   <see cref="GameDriver"/> loop: shuffle, mulligan, multi-turn,
///   state-based actions, combat, win-condition checks (Phase 10).
///
/// A game seats <see cref="MinSeats"/> to <see cref="MaxSeats"/> players
/// (<see cref="Seats"/>), each addressed by player id. Two players are the
/// smallest table, not a special case.
/// </summary>
public sealed partial class GameFacade : IDisposable
{
    /// <summary>The smallest table.</summary>
    public const int MinSeats = 2;

    /// <summary>The largest table.</summary>
    public const int MaxSeats = 5;

    /// <summary>
    /// Process-wide sink invoked when a per-match <see cref="EventBus"/>
    /// handler throws. Without this wired, <see cref="EventBus.OnHandlerError"/>
    /// stays null and every handler exception vanishes silently — a thrown
    /// trigger / SBA / wire-bridge handler would never surface, freezing a
    /// match with no diagnostic. The server composition root assigns this
    /// to a structured logger at startup (see
    /// <c>MatchRegistration.AddMajikMatches</c>); tests can swap it to
    /// capture failures. Majik.Core intentionally takes no dependency on
    /// Microsoft.Extensions.Logging, so this is a plain delegate seam.
    ///
    /// <para>In DEBUG builds the default (when left null) FAILS FAST: a
    /// handler exception is rethrown on a background thread so it surfaces
    /// loudly in tests / dev runs instead of being swallowed. In RELEASE
    /// the default is a no-op (the bus still continues delivery to other
    /// handlers) — the server overrides it with a logger so production
    /// failures are observed, never silent.</para>
    /// </summary>
    public static Action<Exception, GameEvent>? OnEventHandlerError { get; set; }

    /// <summary>
    /// Process-wide sink for engine faults that are CONTAINED rather than
    /// fatal (the second argument says where: e.g. which card's gate threw
    /// while building a prompt's legal-action hint, or what was unwinding
    /// after a concession). Same seam as <see cref="OnEventHandlerError"/>
    /// (the server bridges both to its logger) but never fails fast: when
    /// left null the fault goes to <see cref="System.Diagnostics.Trace"/>.
    /// </summary>
    public static Action<Exception, string>? OnEngineDiagnostic { get; set; }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, HashSet<string>> ReportedFaults = new();

    /// <summary>
    /// Report a contained fault at most once per <paramref name="scope"/> object
    /// (a card or ability instance, an agent — all per game) and
    /// <paramref name="key"/>, so a faulting card does not report at every
    /// priority window.
    /// </summary>
    internal static void ReportContainedFaultOnce(object scope, string key, Exception ex, string context)
    {
        var seen = ReportedFaults.GetValue(scope, _ => new HashSet<string>(StringComparer.Ordinal));
        lock (seen)
        {
            if (!seen.Add(key + "|" + ex.GetType().FullName)) return;
        }
        ReportContainedFault(ex, context);
    }

    // The engine's contained-fault channel (Majik.Core) is the facade's too,
    // and its reports reach the host's sink. A static constructor, so it is
    // wired before the first facade exists.
    static GameFacade()
    {
        Majik.Core.Game.EngineDiagnostics.Reported += ForwardToHostSink;
    }

    /// <summary>A fault the facade contains. It goes the way of the engine's
    /// own, so a collector of the flow gets both
    /// (<see cref="Majik.Core.Game.EngineDiagnostics.Collect"/>).</summary>
    internal static void ReportContainedFault(Exception ex, string context) =>
        Majik.Core.Game.EngineDiagnostics.Report(ex, context);

    private static void ForwardToHostSink(Exception ex, string context)
    {
        var sink = OnEngineDiagnostic;
        if (sink is null)
        {
            System.Diagnostics.Trace.TraceWarning($"Majik engine: contained fault ({context}): {ex}");
            return;
        }
        try { RunOffEngineFlow(() => sink(ex, context)); }
        catch { /* a faulty sink must not take the engine down */ }
    }

    /// <summary>
    /// Feature flag (DEFAULT TRUE): when on, factory-backed NON-LAND deck
    /// cards are built through their <c>[CardName]</c> <c>*Factory</c> during
    /// <see cref="Create"/> rather than arriving as ability-less binder-chain
    /// shells. The per-card factories were historically TEST-ONLY (only
    /// <c>NamedCardFactory.Create</c> dispatched to them, which prod never
    /// called), so bespoke factory abilities — Agatha's Soul Cauldron's
    /// <c>{T}</c>, Dredger's Insight's JSON ETB triggers, … — did nothing in a
    /// real match even though their unit tests passed. Routing closes that
    /// gap. Flip to <c>false</c> to fall back to the pure binder chain without
    /// a revert (kill-switch). Lands are NEVER routed regardless — their
    /// factories deliberately omit enters-tapped/shock and rely on the binder
    /// chain (see <c>SurveilLandCycleFactory</c> / <c>ShockLandBinder</c>).
    /// </summary>
    public static bool RouteThroughNamedFactories
    {
        get => Majik.Core.CardData.FactoryRouting.RouteThroughNamedFactories;
        set => Majik.Core.CardData.FactoryRouting.RouteThroughNamedFactories = value;
    }

    /// <summary>The game: players, services and options. The facade owns what is
    /// around it (agents, prompts, events, views, the action log).</summary>
    private readonly Majik.Core.Game.Game _game;

    /// <summary>What the facade keeps per player: the wire-facing agent, and
    /// the agent that answers for the seat (the same one, unless replaced).</summary>
    private sealed class FacadeSeat(int index, RemoteAgent remote)
    {
        /// <summary>Position in <see cref="Seats"/>.</summary>
        public int Index { get; } = index;
        public Player Player => Remote.Player;
        public RemoteAgent Remote { get; } = remote;
        public IPlayerAgent Agent { get; set; } = remote;
    }

    /// <summary>In seat order.</summary>
    private readonly FacadeSeat[] _seats;
    private readonly Dictionary<Guid, FacadeSeat> _seatsById;

    /// <summary>The viewer of the envelope's Spectator variant: a player of no
    /// seat, so every masking rule treats it as someone who may look at no
    /// hidden card (CR 706, 708.2). Never in the game.</summary>
    private readonly Player _spectatorViewer;
    private PriorityLoop _loop;
    private Task? _loopTask;
    private Task<GameDriver.GameResult>? _fullGameTask;
    private readonly List<Action<EventDto>> _subscribers = new();
    private readonly List<Action<EventEnvelope>> _envelopeSubscribers = new();
    private readonly ActionLog _log = new();

    // Replay (PLAN 08 / Phase 29.x). When true, BridgeEvent still folds the
    // event into the facade's tracked state + seq (so GetState stays correct)
    // but DOES NOT fan the event out to any external subscriber — the
    // historical events of a replayed command log must never re-reach the
    // wire. FromSnapshot flips this on for the fast-forward and back off once
    // the rebuilt facade has caught up to the captured state. See FromSnapshot.
    private volatile bool _suppressEventFanout;

    // The RNG seed this facade was started with (StartFullGameAsync rng.Seed).
    // Captured into GameSnapshot so FromSnapshot can rebuild with the SAME
    // seed. Null until a full game starts; surfaced as 0 in the snapshot.
    private int? _gameSeed;

    // PLAN 08 (body) — a per-game deterministic id source the SERVER pinned at
    // facade-create time (seeded from the match seed) and pushed around the deck-
    // card construction. Stashed here so StartFullGameAsync can forward the SAME
    // instance into the driver, keeping ONE monotonic id counter across both the
    // board build and the run. Without this the driver would start a FRESH
    // seed-derived source (PushIfNone, since the create-time scope is already
    // disposed by the time the game starts on a later HTTP call) and restart the
    // counter — colliding run-minted ids with board ids and breaking the
    // id-identity a rehydrate (which uses ONE scope spanning board+run) needs.
    private Majik.Core.Game.IDeterministicIdSource? _pinnedIdSource;

    /// <summary>
    /// PLAN 08 (body) — record the deterministic id source the caller pushed
    /// around this facade's construction, so <see cref="StartFullGameAsync"/>
    /// continues the SAME counter when the game later starts. No-op contribution
    /// when null (the driver mints its own seed-derived source — today's path).
    /// </summary>
    public void UsePinnedIdSource(Majik.Core.Game.IDeterministicIdSource source)
        => _pinnedIdSource = source;

    // PLAN 04 — per-game monotonic sequence counter. Every event stamped in
    // BridgeEvent draws the next value; a state snapshot reports _lastEventSeq
    // (the seq of the last event folded in) WITHOUT advancing the counter, so
    // snapshot.Seq == the most recent event's Seq. The portal drops any
    // snapshot older than its current state and detects dropped events by
    // contiguity (next event seq must equal current+1). One game runs on one
    // logical thread; Interlocked guards against any incidental concurrency.
    private long _seq;
    private long _lastEventSeq;

    private long NextSeq() => Interlocked.Increment(ref _seq);

    // Synchronization signal that pulses every time an agent registers a
    // new prompt. StartAsync / SubmitAsync capture this BEFORE poking the
    // engine, then await it — so they return only once the engine has
    // settled at its next prompt (or the round/game has finished). This
    // replaces the previous `Task.Delay(1)` magic sleep, which was racy
    // on slow CI runners and produced flaky "Agent has no pending prompt"
    // failures on subsequent submits.
    private TaskCompletionSource<bool> _nextPromptSignal = NewSignal();

    private static TaskCompletionSource<bool> NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void PulsePromptSignal()
    {
        var prev = Interlocked.Exchange(ref _nextPromptSignal, NewSignal());
        prev.TrySetResult(true);
    }
    private int _currentTurn = 1;
    private StepStateType _currentPhase = StepStateType.PreCombatMain;
    private Player? _currentActivePlayer;
    // Since Slice 3 the phase value already carries the precombat /
    // postcombat distinction (CR 505), so the wire/UI labels need no
    // disambiguation. The turn-level (phase) state is still tracked here,
    // fed by TurnDriver's PhaseStateChangedEvent, for turn-state consumers.
    private PhaseStateType? _currentTurnState;

    public Guid GameId { get; private set; } = Guid.NewGuid();

    /// <summary>
    /// PLAN 08 (body) — re-stamp this facade's <see cref="GameId"/> so a
    /// rehydrated replica serves state under the ORIGINAL game id (the portal
    /// keys its state DTO on it, and the registry / Match doc key on it). The
    /// facade's GameId is the one id deliberately left non-deterministic (it's a
    /// facade-level handle, not carried in <see cref="GameSnapshot"/>), so a
    /// rehydrate mints a fresh one; this aligns it back to the match's gid.
    /// Idempotent; only valid before the facade is handed to live callers.
    /// </summary>
    public void OverrideGameId(Guid gameId) => GameId = gameId;

    public bool IsRoundComplete => _loopTask?.IsCompleted ?? false;

    /// <summary>The players in seat order, <see cref="MinSeats"/> to
    /// <see cref="MaxSeats"/> of them. Every per-player member of the facade
    /// takes one's <see cref="Player.Id"/>.</summary>
    public IReadOnlyList<Player> Seats => _game.Players;

    /// <summary>
    /// CR 104.2a, 800.4 — the result of the game as it stands: every player's
    /// place, who has left, how and on which turn, and the winner once one
    /// player is left. Final once the game is over; the same record for two
    /// players as for five. On the wire it is <see cref="GameStateDto.Standing"/>.
    /// </summary>
    public GameStanding Standing => _game.Standing;

    /// <summary>The players in the order the setup listed their seats, for a
    /// host that needs to know which player each of its seats became. The same
    /// as <see cref="Seats"/> unless the setup asked for a random seating
    /// (<see cref="GameSetup.SeatingSeed"/>, CR 806.3).</summary>
    public IReadOnlyList<Player> SeatsAsSetUp => _game.PlayersAsSetUp;

    /// <summary>
    /// Test-only: the live spell stack for this facade. Exposed as internal so
    /// simulation tests (SandboxParityTests) can pass it to
    /// <see cref="Majik.Core.Simulation.SandboxGame.From"/> when building a
    /// mid-game sandbox from a live facade state.
    /// </summary>
    internal Majik.Core.Stack.Stack LiveStack => _game.Services.Stack;

    /// <summary>The game this facade runs.</summary>
    internal Majik.Core.Game.Game Game => _game;

    /// <summary>The game's live services (#3654 stage 1).</summary>
    internal GameServices Services => _game.Services;

    /// <summary>
    /// Test-only: the live per-turn state tally. Exposed as internal so
    /// simulation tests (SandboxParityTests) can pass it to
    /// <see cref="Majik.Core.Simulation.SandboxGame.From"/>.
    /// </summary>
    internal Majik.Core.Game.TurnState? LiveTurnState => null; // TurnDriver owns TurnState; facade tracks only PhaseStateType. Pass null — acceptable for sandbox seeding.

    /// <summary>
    /// True when the seat with this id is driven by a HUMAN agent — i.e. its
    /// effective agent is still the wire-facing <see cref="RemoteAgent"/> (a
    /// seat whose prompts come over the wire and are answered by
    /// <see cref="SubmitAsync"/>), as opposed to a bot seat whose
    /// <see cref="IPlayerAgent"/> was swapped to a self-driving
    /// <see cref="Majik.Bot.BotPlayerAgent"/>. Used by the replay loop to decide
    /// whether a prompt consumes a logged command (human) or is answered
    /// in-engine by the seat's own agent (bot — never logged). Unknown ids count
    /// as non-human.
    /// </summary>
    public bool IsHumanSeat(Guid playerId) =>
        _seatsById.TryGetValue(playerId, out var seat) && ReferenceEquals(seat.Agent, seat.Remote);

    /// <summary>
    /// The id of the engine's current active player (CR 102.1 / 103.7 —
    /// "the active player is the player whose turn it is"). Tracked from
    /// <see cref="TurnStartedEvent"/>; falls back to the priority holder
    /// and finally to the first seat before any turn has started so
    /// the server clock and wire contract always have a non-empty id to
    /// DERIVE the clock holder / seat identity from rather than recompute.
    /// </summary>
    public Guid ActivePlayerId => (_currentActivePlayer ?? _game.Services.Priority.CurrentPlayer ?? Seats[0]).Id;

    // Read-only turn/phase context for fault-log diagnostics (e.g. OnEngineErrorAsync).
    // Pure exposure of the existing TurnStarted/StepStarted-fed fields; no behavior change.
    public int CurrentTurn => _currentTurn;
    public StepStateType CurrentPhase => _currentPhase;

    /// <summary>
    /// The game's replacement-effect bus. Binders (e.g. ShockLandBinder)
    /// register handlers here during deck load; ZoneService reads from it on
    /// every card move so replacements fire correctly at the table.
    /// </summary>
    public ReplacementBus Replacements => _game.Services.Replacements;

    /// <summary>
    /// CR 613 layer-system executor for this game. Binders that produce
    /// keyword-style continuous effects (Prowess pump, until-end-of-turn
    /// buffs/debuffs, combat restrictions) register onto this instance;
    /// creatures consult it via <see cref="Majik.Core.Cards.Creature.ActiveEffects"/>
    /// to compute current characteristics. TurnDriver expires EOT effects
    /// during the cleanup step.
    /// </summary>
    public ContinuousEffectsService ContinuousEffects => _game.Services.Effects;

    /// <summary>
    /// CR 305.2 — per-turn land-drop counter. Shared between the legacy
    /// single-round <see cref="StartAsync"/> path and the
    /// <see cref="StartFullGameAsync"/> driver loop so both enforce the
    /// one-land-per-turn cap against the same instance. Without this
    /// sharing, the priority loop would have no tracker and bots could
    /// play multiple lands per turn.
    /// </summary>
    public LandDropTracker LandDrops => _game.Services.LandDrops;

    /// <summary>Read-only access to the trigger manager (used by fuzz/diagnostic observers).</summary>
    public TriggerManager Triggers => _game.Services.Triggers;

    /// <summary>The game's zone service (diagnostics for real-game tests).</summary>
    internal ZoneService Zones => _game.Services.Zones;

    /// <summary>Read-only access to the event bus (used by fuzz/diagnostic observers).
    /// <para>This is the engine's own bus: its handlers run synchronously ON
    /// THE ENGINE FLOW, as engine callees (unlike <see cref="Subscribe"/> /
    /// <see cref="SubscribeEnvelopes"/> / <see cref="SubscribePrompts"/>, which
    /// run off it). A handler here may read live state on its own thread but
    /// must not hand state reads to another thread (Task.Run, timers, an await
    /// that resumes elsewhere): such work would inherit the engine-flow mark
    /// and read live objects without a lock while the engine runs. Wrap any
    /// such hand-off in <see cref="Majik.Core.Game.EngineFlow.RunExternal"/>,
    /// or use the public subscription methods instead.</para></summary>
    public EventBus EventBus => (EventBus)_game.Services.EventBus;

    private GameFacade(Majik.Core.Game.Game game)
    {
        _game = game;
        _spectatorViewer = game.Spectator!;

        // Route per-match EventBus handler exceptions to the process-wide
        // sink so a throwing trigger / SBA / wire-bridge handler can't vanish
        // and freeze the match with no diagnostic. Fail loud: log (server) or
        // fail-fast (DEBUG default) instead of swallowing silently.
        EventBus.OnHandlerError = HandleBusHandlerError;
        // The engine's loop safety net ended the game as a draw: report it.
        EventBus.Subscribe<Majik.Core.Game.LoopSafetyNetTrippedEvent>(e =>
            ReportContainedFault(new Majik.Core.Game.LoopSafetyNetException(e.Message), e.Message));

        _seats = new FacadeSeat[game.Players.Count];
        for (var i = 0; i < _seats.Length; i++)
        {
            var player = game.Players[i];
            var remote = new RemoteAgent(player, id => LookupCard(id, player), LookupPlayer) { Layers = ContinuousEffects };
            remote.PromptRaised = (kinds, payload) => OnPromptRaised(player, kinds, payload);
            _seats[i] = new FacadeSeat(i, remote);
        }
        _seatsById = _seats.ToDictionary(s => s.Player.Id);

        // Register every seat's agent so effect closures that can't receive
        // an agent parameter (the v1 sync effect model — fetchland tutors,
        // Sakura-Tribe Elder sacrifice, Path to Exile, Wish, Mox Diamond,
        // etc.) can prompt the right player at resolution. Pre-fix this was
        // never called and AgentRegistry.Get(player) always returned null,
        // so every closure silently fell back to candidates[0] — the user
        // never saw a prompt at the live table.
        RegisterSeatAgents();

        _loop = BuildPriorityLoop();

        // Publication order for clients (C21): the bridge sees an event before
        // any handler can publish a follow-up (a trigger on a move).
        EventBus.SubscribeObserver(BridgeEvent);
        EventBus.Subscribe<TurnStartedEvent>(e => { _currentTurn = e.TurnNumber; _currentActivePlayer = e.Player; });
        EventBus.Subscribe<StepStartedEvent>(e => { _currentPhase = e.StepType; });
        EventBus.Subscribe<PhaseStateChangedEvent>(e => { _currentTurnState = e.CurrentState; });
        EventBus.Subscribe<PlayerLostEvent>(e => { lock (_concedeLock) _lossPublished.Add(e.Player.Id); });
        // Quiescent points between prompts (bot seats raise none): a player
        // receiving priority (CR 117.3, after SBAs and triggers, CR 117.5) and
        // a step starting. Refresh only the views an off-engine reader asked for.
        EventBus.Subscribe<Majik.Core.Domain.DomainEvents.PriorityReceivedEvent>(_ => PublishOnEngineFlow(allViews: false));
        EventBus.Subscribe<StepStartedEvent>(_ => PublishOnEngineFlow(allViews: false));
        // CR 117.1 / 117.5 — the snapshot's priority holder is the player the
        // engine is actually waiting on for a priority decision (PriorityLoop
        // opens the window after SBAs and the trigger drain, and closes it once
        // the choice is made), null otherwise — so it never names a seat while
        // the engine is prompting another seat for a trigger's targets. Every
        // prompt republishes all views, so a prompt never ships next to a
        // stale holder.
        _game.Services.Priority.DecidingPlayerChanged += player =>
        {
            try
            {
                _priorityHolder = player;
                if (player != null) PublishOnEngineFlow(allViews: false);
                else ClearPublishedPriorityHolder();
            }
            catch (Exception ex)
            {
                ReportContainedFault(ex, "publishing the priority holder");
            }
        };
    }

    /// <summary>
    /// CR 117.3c — the decision just closed, so nobody holds priority. Nothing
    /// changed game state since the decision opened and published (the agent
    /// only chose; the loop applies the choice after this), so the published
    /// views are patched in place instead of rebuilt: a record copy per view,
    /// no snapshot walk, a few hundred nanoseconds per priority pass.
    /// </summary>
    private void ClearPublishedPriorityHolder()
    {
        if (!_engineRunning || !ReferenceEquals(Majik.Core.Game.EngineFlow.Current, this)) return;
        var previous = Volatile.Read(ref _published);
        if (previous is null) return;
        Volatile.Write(ref _published, new PublishedStates(
            WithoutPriorityHolder(previous.Spectator),
            Array.ConvertAll(previous.BySeat, WithoutPriorityHolder)));

        static GameStateDto? WithoutPriorityHolder(GameStateDto? view) =>
            view is { PriorityPlayerId: not null } ? view with { PriorityPlayerId = null } : view;
    }

    private Dictionary<Player, IPlayerAgent> AgentsByPlayer() =>
        _seats.ToDictionary(s => s.Player, s => s.Agent);

    private void RegisterSeatAgents()
    {
        foreach (var seat in _seats) AgentRegistry.Set(seat.Player, seat.Agent);
    }

    private void PublishOnEngineFlow(bool allViews)
    {
        // Not running: foreign reads build live, nothing to publish. Off the
        // engine flow: must not touch live objects.
        if (_engineRunning && ReferenceEquals(Majik.Core.Game.EngineFlow.Current, this))
        {
            PublishSnapshot(allViews);
        }
    }

    private PriorityLoop BuildPriorityLoop()
    {
        // Each seat's agent, asked through the game's decisions channel, as a
        // GameDriver's are.
        var agents = _game.Services.Decisions.Through(AgentsByPlayer());

        // Mirror TurnDriver.PriorityRound's dispatcher wiring (Majik.Core/Game/TurnDriver.cs)
        // so the legacy single-round StartAsync path can also accept
        // CastSpellCommand / activated-ability commands without throwing
        // "PriorityLoop received CastSpell but no castDispatcher was supplied."
        //
        // GameFacade has no spellDefResolver, so instants/sorceries without
        // a binder match are skipped (the card is rotated in hand). Permanents
        // and abilities still resolve through SpellCastFlow + AbilityActivator.
        var castFlow = new SpellCastFlow(_game.Services.Stack, _game.Services.Zones, EventBus);
        var manaResolver = new Majik.Core.Costs.ManaPaymentResolver(ContinuousEffects, EventBus);

        async Task<bool> DispatchCast(Player actor, PriorityAction.CastSpell cast, GameContext ctx)
        {
            var isPermanent = cast.Card.HasType(Majik.Core.Cards.Types.CardType.Creature)
                || cast.Card.HasType(Majik.Core.Cards.Types.CardType.Artifact)
                || cast.Card.HasType(Majik.Core.Cards.Types.CardType.Enchantment)
                || cast.Card.HasType(Majik.Core.Cards.Types.CardType.Planeswalker);
            if (!isPermanent)
            {
                // No spell-def resolver in this facade — skip non-permanent
                // casts rather than waste the card.
                return false; // not committed: non-permanent with no resolver
            }

            var agent = agents[actor];
            // CR 117.7 / 601.2f — pass the live player roster so the
            // three-arg overload folds in SpellCostIncreaseAbility riders
            // (Sphere of Resistance, Trinisphere, Thalia, Damping Sphere)
            // at cast-time, matching TurnDriver.PriorityRound.
            // CR 601.2f — the same single calculation as TurnDriver.DispatchCast:
            // an alternative cost is taxed and reduced like the mana cost (issue 3779).
            var cost = Majik.Core.Costs.CostReduction.TotalCost(
                cast.Card, actor, ctx.AllPlayers, cast.AlternativeCost, cast.AdditionalCosts);

            // CR 601.2b / 601.2e / 601.2f — variable-X permanent spell (Walking
            // Ballista, Hangarback Walker, Endless One): announce X NOW, BEFORE
            // the mana-source prompt + payment below, and fold it into the
            // dispatcher's cost. Mirrors the already-fixed
            // TurnDriver.DispatchCast twin (keep-in-sync invariant): pre-fix this
            // facade path prompted/paid the printed cost with X folded to generic
            // 0, while SpellCastFlow.CastAsync computed the X-inclusive totalCost
            // AFTER the prompt and the payManaCost callback paid the X-free cost —
            // so an X-spell cast through this loop underpaid (X effectively free).
            // The card's effective ManaCost carries the {X} pip (HasX), so we key
            // off that rather than a SpellDefinition flag (this facade path uses a
            // Vanilla def). The chosen X is forwarded to CastAsync (preChosenX) so
            // the flow reuses it (no double-prompt) and threads it into the
            // resolving effect (ChosenSpellParams.X) + ETB-with-X (PendingCastX).
            // One rule for every cast (SpellX, CR 107.3): asked when the cost
            // being paid has {X}; each {X} symbol is paid with X.
            // CR 601.2b / 601.2h — a printed alternative cost's objects are
            // chosen before the mana prompt, as in TurnDriver.DispatchCast, so
            // the prompt keeps them out of the mana abilities that would use
            // them up (CastSpend).
            if (cast.AlternativeCost is Majik.Core.Costs.PrintedAlternativeCost printedAlternative)
            {
                if (!printedAlternative.IsLegalOnTurnOf(ctx.ActivePlayer, actor)
                    || !printedAlternative.CanCastFor(cast.Card, actor))
                {
                    return false;
                }
                await Majik.Core.Game.AlternativeCostChoice.ChooseAsync(
                    printedAlternative, actor, cast.Card, agent, ctx, reask: true, CancellationToken.None);
            }

            int? chosenX = null;
            if (Majik.Core.Game.SpellX.IsAnnounced(definition: null, cost))
            {
                // A CastCancelledException here propagates to PriorityLoop,
                // which treats the cancel as a no-op (nothing moved or paid).
                chosenX = await agent.ChooseXAsync(ctx, cast.Card, CancellationToken.None);
                // CR 601.2f — X is part of the one calculation (issue 3803).
                cost = Majik.Core.Costs.CostReduction.TotalCost(
                    cast.Card, actor, ctx.AllPlayers, cast.AlternativeCost, cast.AdditionalCosts,
                    xValue: chosenX);
            }


            // CR 601.2f-h — delve, improvise and convoke: what pays part of
            // the locked-in total is chosen before the mana prompt, which asks
            // for the rest. Mirrors TurnDriver.DispatchCast (#4860, #3858).
            var baseSpend = Majik.Core.Game.CastSpend.For(cast.Card, actor, cast.AlternativeCost);
            var partPayments = await Majik.Core.Costs.TotalCostPayments.ChooseAsync(
                cast.Card, actor, agent, ctx, cost, cast.AdditionalCosts, cast.AlternativeCost,
                (rest, tapped) => manaResolver.CanPayWithAnySource(actor, rest, baseSpend.Withholding(tapped)), CancellationToken.None);
            var castAdditionalCosts = partPayments.Count == 0
                ? cast.AdditionalCosts
                : (cast.AdditionalCosts ?? Array.Empty<Majik.Core.Costs.IAdditionalCost>()).Concat(partPayments).ToList();
            cost = Majik.Core.Costs.TotalCostPayments.Remaining(cost, partPayments);
            var castSpend = Majik.Core.Game.CastSpend.For(cast.Card, actor, cast.AlternativeCost, partPayments);

            // CR 609.4b — a cast from exile under a "spend mana as though it were
            // mana of any color" grant (Robber of the Rich). Mirrors TurnDriver.
            // DispatchCast: every check before payment uses the cost Pay pays.
            var spendAsAnyColor =
                cast.AlternativeCost is Majik.Core.Costs.ExileCastAlternativeCost
                && cast.Card is Card grantCard
                && grantCard.RuntimeExileCastSpendAsAnyColor
                && ReferenceEquals(grantCard.RuntimeExileCastAllowedCaster, actor);
            var payableCost = spendAsAnyColor ? cost.WithColoredFoldedToGeneric() : cost;

            // CR 601.2g + CR 106.4 — pay from floating pool first when it
            // fully covers the cost (drag-to-cast UX: float via
            // ActivateManaAbilityCommand, then cast silently). Mirrors
            // TurnDriver.DispatchCast — see comment there for rationale
            // and the hybrid/Phyrexian guardrail.
            var canAutoPayFromPool = cost.PhyrexianPips.Count == 0
                && actor.SpendablePool(castSpend).CanPay(payableCost);

            ManaPayment payment;
            if (canAutoPayFromPool)
            {
                payment = ManaPayment.Empty;
            }
            else
            {
                var auto = manaResolver.CanAfford(actor, payableCost, castSpend);
                var subject = new ManaPaymentSubject(
                    cast.Card, castFlow.PeekNextCastId(cast.Card), auto)
                {
                    Spend = castSpend,
                    Options = Majik.Core.Costs.ActivationMana.OptionsFor(actor, payableCost, exclude: null, castSpend, manaResolver, auto),
                    // CR 601.2g / 106.4 — the same rule as an ability's mana: an
                    // answer naming sources that cannot pay is refused and the
                    // prompt stays open.
                    Refusal = answer => Majik.Core.Costs.ActivationMana.RefusalFor(
                        actor, payableCost, answer, exclude: null,
                        castSpend, manaResolver,
                        // An empty answer goes on to payment when auto-pay
                        // works or nothing can pay (the cast then fails and is
                        // reversed, CR 732.1); otherwise it is refused with why.
                        Majik.Core.Costs.ActivationMana.EmptyAnswerGoesToPayment(actor, payableCost, castSpend, manaResolver, auto),
                        cast.Card.Name),
                };
                payment = await agent.ChooseManaSourcesForAsync(ctx, cost, subject, CancellationToken.None);
                // CR 601.2 / CR 727 — CancelCastCommand surfaces as the
                // Cancelled sentinel. Spell stays in hand, nothing fires.
                if (payment.IsCancelled)
                {
                    // CR 601.2 / CR 727 — player explicitly cancelled. Nothing
                    // has been paid; PriorityLoop treats the cancel as a no-op
                    // and asks the same player again.
                    throw new Majik.Core.Players.Agents.CastCancelledException();
                }

                // Portal "Auto-pay" — empty (non-cancelled) source list means
                // "tap my untapped lands for me". When the floating pool can't
                // already cover the cost, auto-select untapped sources.
                // Mirrors TurnDriver.DispatchCast.
                if (payment.Sources.Count == 0
                    && !actor.SpendablePool(castSpend).CanPay(payableCost)
                    && manaResolver.TryAutoSelectSources(actor, payableCost, payment, out var autoPayment, exclude: null,
                        spend: castSpend))
                {
                    payment = autoPayment;
                }
            }
            try
            {
                var def = Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<IEffect>());
                // CR 601.2c / 601.2h / CR 732.1 — the mana payment runs INSIDE
                // the cast flow, after target collection, via the payManaCost
                // callback (mirrors TurnDriver.DispatchCast). A cast that
                // becomes illegal earlier in the flow throws before any mana
                // is paid or any source is tapped — nothing to rewind.
                await castFlow.CastAsync(
                    actor, cast.Card, def, agent, ctx, CancellationToken.None,
                    additionalCosts: castAdditionalCosts,
                    alternativeCost: cast.AlternativeCost,
                    preChosenMana: payment,
                    // CR 106.4 — the spell is what the mana is spent on, as in
                    // TurnDriver: the checks above used its spend context.
                    payManaCost: flowCost => manaResolver.Pay(actor, cost, payment, spentOn: cast.Card, spendAsAnyColor, out _, out _),
                    preChosenX: chosenX);
            }
            catch (Majik.Core.Players.Agents.CastCancelledException)
            {
                throw; // CR 732.1 — the player backed out: a no-op for PriorityLoop
            }
            catch (InvalidOperationException)
            {
                // Swallow — same posture as TurnDriver. Failure leaves the
                // card in hand; bot/agent memo prevents re-proposing.
                return false; // not committed: CastAsync threw
            }
            return true; // committed: spell put on the stack
        }

        async Task DispatchActivate(Player actor, PriorityAction.ActivateAbility activate, GameContext ctx)
        {
            // CR 602.5c / 305.7 — an ability an effect says can't be activated
            // (Pithing Needle, Stony Silence, a land under Blood Moon) is not
            // offered; one sent anyway is refused before anything is paid.
            if (Majik.Core.Rules.ActivatedAbilityRestrictions.IsActivatedAbilityRestricted(activate.Ability))
            {
                agents[actor].NotifyActionReversed(
                    $"Cannot activate {(activate.Ability.Source as Majik.Core.Cards.ICard)?.Name ?? "that ability"}: an effect says it can't be activated (CR 602.5c).");
                return;
            }
            // CR 602.2b / 732.1 — until the mana step, nothing is paid: the
            // targets and X prompts below can be cancelled (CancelCastCommand),
            // which unwinds as CastCancelledException to PriorityLoop.
            using var announcing = ctx.BeginActivation(actor);
            var targets = new List<Majik.Core.Targeting.ITarget>();
            if (activate.Ability is Majik.Core.Abilities.ActivatedAbility aa)
            {
                // CR 602.2b — collect the chosen targets per TargetRequest AND
                // record them on the source ability via SetChosenTargets so the
                // resolution-time effect closures (which read aa.ChosenTargets)
                // see them. AbilityActivator copies sourceAbility.ChosenTargets
                // onto the stack object, but the effect closures captured the
                // SOURCE ability — without this stamp the chosen target was
                // dropped (e.g. Yawgmoth's "-1/-1 on up to one target" never
                // placed a counter). Mirrors DispatchLoyalty / TurnDriver.
                // CR 601.2c / 602.2b — the shared pipeline: the legal pool for every
                // seat kind, each chosen target checked against it, and an activation
                // without its required targets reversed before anything is paid
                // (CR 732.1); the player is told why.
                List<IReadOnlyList<object>> chosenTargets;
                try
                {
                    chosenTargets = await Majik.Core.Targeting.TargetCollection.CollectAsync(
                        aa.TargetRequests, card: null, ctx, agents[actor], throwOnInsufficient: true,
                        ct: default, labelSource: aa.Source, verb: "activate", chooser: actor);
                }
                catch (InvalidOperationException ex) when (ex is not Majik.Core.Players.Agents.CastCancelledException)
                {
                    agents[actor].NotifyActionReversed(ex.Message);
                    return;
                }
                foreach (var obj in chosenTargets.SelectMany(slot => slot))
                {
                    if (Majik.Core.Targeting.Target.Wrap(obj) is { } wrapper) targets.Add(wrapper);
                }
                if (chosenTargets.Count > 0)
                {
                    aa.SetChosenTargets(chosenTargets);
                }

                // CR 601.2d / CR 119.4 — divide-damage announcement for a "deals
                // N damage divided as you choose among …" ACTIVATED ability.
                // Prompt the activating player's agent for the per-target split
                // right after targets are chosen; recorded on the source ability,
                // mirrored onto the stack copy by AbilityActivator, threaded into
                // ResolutionContext.DamageDivision at resolve time. Even-split
                // fallback when no spec / empty slot. Mirrors TurnDriver.
                if (aa.DamageDivision is { } divSpec
                    && aa.Source is Majik.Core.Cards.ICard divSource)
                {
                    var slot = divSpec.TargetSlotIndex;
                    var divTargets = slot >= 0 && slot < chosenTargets.Count
                        ? chosenTargets[slot]
                        : (IReadOnlyList<object>)Array.Empty<object>();
                    var division = await Majik.Core.Players.Agents.DamageDivisionDefaults
                        .PromptAsync(agents[actor], ctx, divSource, divSpec.TotalDamage, divTargets, ct: default)
                        .ConfigureAwait(false);
                    aa.SetChosenDamageDivision(division);
                }
            }

            // CR 700.6 / 701.17 — if a "Sacrifice another creature" / "Sacrifice
            // a creature" COST is on the ability, prompt the controller to choose
            // WHICH creature to sacrifice (the same ChooseAsync prompt the portal
            // renders) and stamp it onto the cost BEFORE payment. Without this the
            // cost silently auto-picks the first creature (live-play bug).
            await Majik.Core.Game.SacrificeCostPrompt.ChooseSacrificesAsync(
                actor, activate.Ability, agents[actor], ctx);

            // GAP 2 — variable-X cost (CR 601.2e analogue). Mirrors
            // TurnDriver.DispatchActivate: when the ability's mana cost contains
            // {X} (ManaCost.HasX), prompt the agent for X, record it on the
            // source ability (ResolutionContext.ChosenX, mirrored onto the stack
            // copy by AbilityActivator), and expand {X} → X generic in the costs
            // via the spell path's ManaCost.AddGenericCost machinery. A non-X
            // ability pays its printed costs unchanged.
            var costsToPay = activate.Ability.Costs;
            if (activate.Ability is Majik.Core.Abilities.ActivatedAbility aaForX
                && Majik.Core.Costs.VariableXCostExpansion.HasVariableX(activate.Ability.Costs)
                && activate.Ability.Source is Majik.Core.Cards.ICard xSource)
            {
                // A cancel propagates to PriorityLoop as a no-op: nothing is
                // paid before the activation itself.
                var x = await agents[actor].ChooseXAsync(ctx, xSource, ct: default);
                aaForX.SetChosenX(x);
                costsToPay = Majik.Core.Costs.VariableXCostExpansion.Expand(
                    activate.Ability.Costs, x);
            }

            // CR 601.2g / 602.2b — the mana cost is paid from the pool and the
            // player's untapped mana sources, as for a spell (#3692): the
            // player is asked for sources (empty means auto-pay) and their
            // mana is added to the pool before the costs are paid. A cancel
            // is a no-op for PriorityLoop, as for a cast.
            announcing.Dispose();
            var produced = await Majik.Core.Costs.ActivationMana.EnsureInPoolAsync(
                    actor, activate.Ability, costsToPay, agents[actor], ctx, manaResolver)
                ?? throw new Majik.Core.Players.Agents.CastCancelledException();
            // CR 732.1 — an activation that turns out illegal is reversed with
            // the mana abilities its mana step activated: nothing stays tapped.
            var activated = false;

            var activator = new Majik.Core.Services.AbilityActivator(_game.Services.Stack, EventBus);
            try
            {
                activator.ActivateAbility(activate.Ability, actor, targets, costsToPay);
                activated = true;
            }
            catch (InvalidOperationException)
            {
                // Cost-payment or zone-gate failed — let the priority loop move on.
            }
            finally
            {
                if (!activated)
                {
                    produced.Reverse();
                    agents[actor].NotifyActionReversed(
                        $"Cannot activate {(activate.Ability.Source as Majik.Core.Cards.ICard)?.Name ?? "that ability"}: the activation was illegal" +
                        (produced.IsEmpty ? " (CR 732.1)." : "; the mana abilities activated for it were reversed (CR 732.1)."));
                }
            }
        }

        async Task DispatchLoyalty(Player actor, PriorityAction.ActivateLoyaltyAbility activate, GameContext ctx)
        {
            // CR 606.3 — activate a planeswalker loyalty ability. Mirrors
            // TurnDriver.DispatchLoyalty (Majik.Core/Game/TurnDriver.cs) so the
            // legacy single-round StartAsync path accepts
            // ActivateLoyaltyAbilityCommand instead of throwing
            // "PriorityLoop received ActivateLoyaltyAbility but no loyaltyDispatcher".
            // Loyalty abilities are sorcery-speed (active player + main phase +
            // empty stack) and once-per-turn; re-verify here so a stale / out-
            // of-window proposal is swallowed rather than mutating state.
            var loyalty = activate.Ability;
            if (!loyalty.CanActivate()) return;
            var inSorceryWindow = ReferenceEquals(ctx.ActivePlayer, actor)
                && ctx.CurrentPhase is { } phase && phase.IsMain()
                && ctx.Stack.Count == 0
                && ReferenceEquals(loyalty.Source.Controller, actor);
            if (!inSorceryWindow) return;

            // CR 602.2b — collect targets from the loyalty ability's
            // TargetRequests via the activating player's agent.
            // CR 602.2b / 732.1 — targets come before the loyalty cost is paid:
            // cancellable (CancelCastCommand), nothing to rewind.
            using var announcing = ctx.BeginActivation(actor);
            var targetWrappers = new List<Majik.Core.Targeting.ITarget>();
            // CR 601.2c / 602.2b — the shared pipeline: the legal pool for every
            // seat kind, each chosen target checked against it, and an activation
            // without its required targets reversed before anything is paid
            // (CR 732.1); the player is told why.
            List<IReadOnlyList<object>> chosenTargets;
            try
            {
                chosenTargets = await Majik.Core.Targeting.TargetCollection.CollectAsync(
                    loyalty.TargetRequests, card: null, ctx, agents[actor], throwOnInsufficient: true,
                    ct: default, labelSource: loyalty.Source, verb: "activate", chooser: actor);
            }
            catch (InvalidOperationException ex) when (ex is not Majik.Core.Players.Agents.CastCancelledException)
            {
                agents[actor].NotifyActionReversed(ex.Message);
                return;
            }
            foreach (var obj in chosenTargets.SelectMany(slot => slot))
            {
                if (Majik.Core.Targeting.Target.Wrap(obj) is { } wrapper) targetWrappers.Add(wrapper);
            }
            announcing.Dispose();
            // CR 606.3/606.5 — pay the loyalty cost as the ability is put on the
            // stack (add/remove loyalty + mark once-per-turn).
            try
            {
                loyalty.PayLoyaltyCost();
            }
            catch (InvalidOperationException)
            {
                return; // raced out of the activation window — no state change.
            }

            // Build the ActivatedAbility stack object from the loyalty template
            // (loyalty cost pre-paid; effects resolve later off the stack).
            var stackObject = new Majik.Core.Abilities.ActivatedAbility(
                source: loyalty.Source,
                controller: actor,
                targets: targetWrappers.Count > 0 ? targetWrappers : null,
                costs: null,
                effects: loyalty.Effects,
                targetRequests: loyalty.TargetRequests.Count > 0 ? loyalty.TargetRequests : null,
                sorcerySpeed: true,
                damageDivision: loyalty.DamageDivision);
            if (chosenTargets.Count > 0)
            {
                stackObject.SetChosenTargets(chosenTargets);
            }

            // CR 601.2d / CR 119.4 — divide-damage announcement for a loyalty
            // ability dealing N damage divided among its chosen targets. Mirrors
            // TurnDriver.DispatchLoyalty / GameFacade.DispatchActivate.
            if (loyalty.DamageDivision is { } loyaltyDivSpec
                && loyalty.Source is Majik.Core.Cards.ICard loyaltyDivSource)
            {
                var slot = loyaltyDivSpec.TargetSlotIndex;
                var divTargets = slot >= 0 && slot < chosenTargets.Count
                    ? chosenTargets[slot]
                    : (IReadOnlyList<object>)Array.Empty<object>();
                var division = await Majik.Core.Players.Agents.DamageDivisionDefaults
                    .PromptAsync(agents[actor], ctx, loyaltyDivSource, loyaltyDivSpec.TotalDamage, divTargets, ct: default)
                    .ConfigureAwait(false);
                stackObject.SetChosenDamageDivision(division);
            }

            _game.Services.Stack.Push(stackObject);
            EventBus.Publish(new Majik.Core.Domain.DomainEvents.AbilityActivatedEvent(stackObject));
        }

        var manaActivator = new ManaAbilityActivator(EventBus);
        void DispatchManaAbility(Player actor, PriorityAction.ActivateManaAbility ma)
        {
            try
            {
                manaActivator.ActivateManaAbility(ma.Ability, actor);
            }
            catch (InvalidOperationException)
            {
                // CanActivate / wrong-controller failure — swallow so the
                // priority pump keeps moving. Same posture as DispatchCast /
                // DispatchActivate above.
            }
            catch (Majik.Core.Domain.Exceptions.InvalidPlayerActionException)
            {
                // Mirrors ManaAbilityActivator's own validation throw
                // (wrong controller / CanActivate false).
            }
        }

        return new PriorityLoop(
            eventBus: EventBus,
            players: Seats,
            priority: _game.Services.Priority,
            stack: _game.Services.Stack,
            stackResolver: _game.Services.Resolver,
            zoneService: _game.Services.Zones,
            agents: agents,
            turnNumberAccessor: () => 1,
            phaseAccessor: () => StepStateType.PreCombatMain,
            // CR 305.2 — share the facade's per-turn land-drop counter so
            // PlayLandCommand submissions are gated on the same instance
            // a subsequent StartFullGameAsync run also uses.
            landDropTracker: LandDrops,
            castDispatcher: DispatchCast,
            activateDispatcher: DispatchActivate,
            loyaltyDispatcher: DispatchLoyalty,
            manaAbilityDispatcher: DispatchManaAbility,
            // CR 704.1 — check SBAs before priority + after each resolution on
            // the legacy single-round StartAsync path too, so a 0/0 dies
            // immediately rather than lingering. Mirrors the TurnDriver wiring.
            checkStateBasedActions: () => _game.Services.StateBasedActions.CheckStateBasedActionsAsync(
                Seats,
                Seats.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList()));
    }

    /// <summary>Replaces the agent of <paramref name="playerId"/>'s seat
    /// (typically with a <see cref="Majik.Bot.BotPlayerAgent"/>). Must be
    /// called before <see cref="StartAsync"/> / <see cref="StartFullGameAsync"/>;
    /// throws once the game is running. After swap, <see cref="SubmitAsync"/>
    /// for that seat will throw — the bot drives itself.
    /// <para>The agent runs ON THE ENGINE FLOW (it is an engine callee and
    /// may read live state on its own thread). It must not hand state reads
    /// to other threads; callbacks it invokes for its consumer (a "thinking"
    /// notification, a decision sink, a logger) must go through
    /// <see cref="Majik.Core.Game.EngineFlow.RunExternal"/> —
    /// <c>BotPlayerAgent</c> and <c>VanillaShellTracker</c> already do.</para></summary>
    /// <exception cref="ArgumentException"><paramref name="playerId"/> is not a seat of this game.</exception>
    public void ReplaceAgent(Guid playerId, IPlayerAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var seat = RequireSeat(playerId, nameof(playerId));
        if (_loopTask != null || _fullGameTask != null)
            throw new InvalidOperationException("Cannot replace agent after the game has started.");

        seat.Agent = agent;

        // Mirror the swap into AgentRegistry so effect closures (fetchland
        // tutor, Sakura-Tribe Elder, Path to Exile, Wish, Mox Diamond, etc.)
        // prompt the seat's NEW agent — otherwise a bot swap would still
        // hit the RemoteAgent originally registered at construction time.
        using (_game.EnterScope()) AgentRegistry.Set(seat.Player, agent);

        _loop = BuildPriorityLoop();
    }

    /// <summary>Test-only: the wire-facing agent of a seat.</summary>
    internal RemoteAgent RemoteAgentOf(Guid playerId) => RequireSeat(playerId, nameof(playerId)).Remote;

    private FacadeSeat RequireSeat(Guid playerId, string parameter) =>
        _seatsById.TryGetValue(playerId, out var seat)
            ? seat
            : throw new ArgumentException($"Unknown player {playerId}.", parameter);

    /// <summary>The format the game is played in. Decks are checked against it
    /// before the game is built (<see cref="DeckCheck"/>).</summary>
    public GameFormat Format => _game.Options.Format;

    /// <summary>A facade over the game <see cref="GameBuilder"/> builds from
    /// <paramref name="setup"/> (<see cref="MinSeats"/> to
    /// <see cref="MaxSeats"/> seats): the way to give a game observers
    /// (<see cref="GameOptions.Observers"/>).</summary>
    /// <exception cref="ArgumentException">Too few or too many seats.</exception>
    public static GameFacade Create(GameSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (setup.Seats.Count is < MinSeats or > MaxSeats)
        {
            throw new ArgumentException(
                $"A GameFacade seats {MinSeats} to {MaxSeats} players, not {setup.Seats.Count}.", nameof(setup));
        }
        GameFacade? facade = null;
        GameBuilder.Build(setup, host: game => facade = new GameFacade(game));
        return facade!;
    }

    /// <summary>
    /// CR 103.1 — the seat that starts when no one chose: drawn at random from
    /// <paramref name="seed"/> among <paramref name="seats"/> players, as an
    /// index into <see cref="Seats"/>, for
    /// <see cref="StartFullGameAsync"/>'s <c>firstPlayerSlot</c>. Every host
    /// draws here, so a seed starts the same game in all of them. The values
    /// are part of what a seed means (seeded games and replays), so they must
    /// not change.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No game seats that many.</exception>
    public static int FirstPlayerSlot(int seed, int seats)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seats, MinSeats);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seats, MaxSeats);
        return new Majik.Core.Random.GameRandom(seed).Next(seats);
    }

    /// <summary>
    /// CR 100.4 / CR 408 — populate <paramref name="seat"/>'s sideboard
    /// (a.k.a. the wishboard) with live card instances built from
    /// <paramref name="sideboard"/>. Each shell runs through the SAME
    /// <see cref="GameBuilder"/> binder/factory path the main deck uses, so
    /// a wish-tutor effect ("a card you own from outside the game" — Wish,
    /// Burning Wish, Karn, the Great Creator, etc.) sees a fully-bound card,
    /// and a nominated companion can be cast from this zone.
    ///
    /// <para>The seat must be one of this facade's <see cref="Seats"/>. A null /
    /// empty list is a no-op — archetypes
    /// without a defined sideboard simply get an empty wishboard, exactly as
    /// before. Call before <see cref="StartFullGameAsync"/>; the cards land in
    /// the <see cref="ZoneType.Sideboard"/> zone, never in the opening library.</para>
    /// </summary>
    public void PopulateSideboard(Player seat, IReadOnlyList<ICard> sideboard)
    {
        ArgumentNullException.ThrowIfNull(seat);
        if (!Seats.Any(seated => ReferenceEquals(seated, seat)))
        {
            throw new ArgumentException(
                "Sideboard can only be populated for one of this facade's seats.",
                nameof(seat));
        }
        if (sideboard == null || sideboard.Count == 0) return;

        using var scope = _game.EnterScope();
        GameBuilder.AddToSideboard(_game, seat, sideboard);
    }

    /// <summary><see cref="PopulateSideboard(Player, IReadOnlyList{ICard})"/>
    /// for the seat of <paramref name="playerId"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="playerId"/> is not a seat of this game.</exception>
    public void PopulateSideboard(Guid playerId, IReadOnlyList<ICard> sideboard) =>
        PopulateSideboard(RequireSeat(playerId, nameof(playerId)).Player, sideboard);

    /// <summary>
    /// Put <paramref name="card"/> into <paramref name="seat"/>'s
    /// <paramref name="zone"/> as part of a starting position, for a test or a
    /// scenario: the card as it would be had it got there on an earlier turn,
    /// with no move announced, nothing replacing it and nothing triggering
    /// (<see cref="Majik.Core.Game.Game.Place"/>). Call before
    /// <see cref="StartFullGameAsync"/>, or while the engine waits on a prompt.
    /// </summary>
    /// <returns><paramref name="card"/>.</returns>
    public ICard Place(Player seat, ICard card, ZoneType zone) => _game.Place(seat, card, zone);

    /// <summary>
    /// Kicks off the priority round. Returns immediately; the loop awaits on
    /// the first player's agent. Submit commands via <see cref="SubmitAsync"/>
    /// to advance.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_loopTask != null)
        {
            throw new InvalidOperationException("Game already started.");
        }

        // Capture the signal BEFORE kicking the loop. The loop runs
        // synchronously up to its first agent.Prompt<T> call, which fires
        // PromptRequested → PulsePromptSignal completes the captured TCS.
        var settled = _nextPromptSignal.Task;
        // Single-round path (test-only — production drives StartFullGameAsync).
        // The full-game path enters the game's scope inside
        // GameDriver.RunGameAsync; this path has no driver, so the facade
        // enters it itself for the duration of the background loop task (the
        // scope must live on the loop's async flow, NOT this synchronous
        // StartAsync call, so it stays active across every later SubmitAsync
        // continuation that resumes the loop).
        _loopTask = StartOnEngineFlow(() => RunSingleRoundWithScopeAsync(ct));
        await WaitForPromptOrLoopAsync(settled, _loopTask, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Run the single-round priority loop inside this game's scope
    /// (<see cref="Majik.Core.Game.Game.EnterScope"/>), with every seat's
    /// effective agent registered so effect closures prompt the right player.
    /// </summary>
    private async Task RunSingleRoundWithScopeAsync(CancellationToken ct)
    {
        using var scope = _game.EnterScope();
        RegisterSeatAgents();
        // CR 102.4 — register the live seats so mana-ability "each opponent"
        // riders (Grove of the Burnwillows) resolve the opponent set at
        // activation on the single-round path too (mirrors GameDriver).
        Majik.Core.Game.GamePlayersRegistry.Set(Seats);
        try
        {
            await _loop.RunUntilRoundEndsAsync(Seats[0], ct).ConfigureAwait(false);
        }
        finally
        {
            ExitEngineRunning();
        }
    }

    /// <summary>
    /// Run the full <see cref="GameDriver"/> loop. Returns immediately;
    /// the driver runs in the background and reads its decisions from
    /// each seat's agent (a <see cref="RemoteAgent"/>, which callers drive via
    /// <see cref="SubmitAsync"/>, unless replaced). Use <see cref="FullGameTask"/> to
    /// await completion.
    ///
    /// Phase 10 entry point — shuffle, mulligan, multi-turn, SBAs,
    /// combat, win conditions all handled by the driver.
    ///
    /// <para>Turn order is the seat order starting at
    /// <paramref name="firstPlayerSlot"/>, an index into <see cref="Seats"/>
    /// (CR 103.1, 800.1). When no one chose who starts, pass
    /// <see cref="FirstPlayerSlot"/>.</para>
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No seat has that index.</exception>
    public Task StartFullGameAsync(
        int firstPlayerSlot = 0,
        int maxTurns = 30,
        CancellationToken ct = default,
        Majik.Core.Random.GameRandom? rng = null,
        Func<Player, Majik.Core.Game.IAutoPassPrefsView?>? autoPassPrefsProvider = null,
        Func<DateTime>? clock = null,
        Majik.Core.Game.ILogicalClock? logicalClock = null,
        Majik.Core.Game.IDeterministicIdSource? idSource = null)
    {
        if (_loopTask != null || _fullGameTask != null)
        {
            throw new InvalidOperationException("Game already started.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(firstPlayerSlot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(firstPlayerSlot, _seats.Length);

        // PLAN 08 / Phase 29.x — remember the seed so SaveSnapshot can capture
        // it and FromSnapshot can rebuild deterministically. When no rng is
        // supplied the driver mints its own random seed (non-reproducible);
        // record 0 (unknown) in that case.
        _gameSeed = rng?.Seed;

        // PLAN 08 (body) — if the caller didn't pass an id source but pinned one
        // at construction (server create-under-id-scope path), forward THAT same
        // instance so the run continues the board build's monotonic id counter
        // (id-identity across board+run). When neither is set the driver seeds
        // its own from the rng seed — today's behaviour.
        idSource ??= _pinnedIdSource;

        var orderedPlayers = Enumerable.Range(0, _seats.Length)
            .Select(i => Seats[(firstPlayerSlot + i) % _seats.Length])
            .ToArray();

        // Slice 5a — server-side auto-pass. Build a per-seat prefs
        // resolver that maps the engine's Player back through the
        // caller-supplied provider. Bot seats: BotPlayerAgent drives
        // itself, so the wired provider should return null for the bot
        // seat (the server's MatchService only writes prefs for the
        // human seat sub). If no provider was passed (legacy tests),
        // every seat returns null → auto-pass disabled (pre-Slice-5a
        // behaviour preserved).
        Func<Player, Majik.Core.Game.IAutoPassPrefsView?>? prefsForLoop = null;
        if (autoPassPrefsProvider != null)
        {
            prefsForLoop = player =>
            {
                // Never auto-pass for a seat whose effective agent isn't
                // a RemoteAgent — that seat is bot-driven and must reach
                // its own ChoosePriorityActionAsync to decide. Defence-
                // in-depth: even if the caller's provider returns prefs
                // for the bot sub, we suppress here.
                if (_seatsById[player.Id].Agent is not RemoteAgent) return null;
                return autoPassPrefsProvider(player);
            };
        }

        // The driver runs on the game's own services. It resets the land-drop
        // tracker per turn and every PriorityLoop it builds consults it
        // (CR 305.2).
        GameDriver driver;
        using (_game.EnterScope())
        {
            driver = new GameDriver(
                _game,
                turnOrder: orderedPlayers,
                agents: AgentsByPlayer(),
                rng: rng,
                // Slice 5a — auto-pass plumbing forwarded into every per-round
                // PriorityLoop the TurnDriver builds. PriorityKinds.Build is
                // the single source of truth for "is this a dead window?".
                autoPassPrefsProvider: prefsForLoop,
                isPassOnlyDeadWindow: ctx => PriorityKinds.IsPassOnly(PriorityKinds.Build(ctx)),
                clock: clock,
                // Determinism (PLAN 08 prerequisite): forward a caller-supplied
                // logical clock (replay / determinism harness). Null = the driver
                // mints a fresh per-game LogicalClock.
                logicalClock: logicalClock,
                // PLAN 08 — forward a caller-supplied deterministic id source. Null =
                // the driver seeds one from the game RNG seed, so replay (rebuilt with
                // GameSnapshot.Seed) mints the SAME id sequence → id-identical replay.
                idSource: idSource);
        }

        Driver = driver;
        var settled = _nextPromptSignal.Task;
        // CR 103.2 / 103.4 / 103.7 — the starting player is decided UPSTREAM
        // by the pre-game die roll + the winner's play/draw choice (see
        // MatchService.PlayDrawAsync), which orders the intended first player
        // into orderedPlayers[0] above. Tell the driver to honour that seat
        // (index 0) instead of re-rolling at random; the random flip is only
        // a fallback for callers (bot-vs-bot sims) that don't specify a
        // starting player.
        _fullGameTask = StartOnEngineFlow(() =>
            RunDriverAsync(driver.RunGameAsync(maxTurns, startingPlayerIndex: 0, ct: ct), orderedPlayers[0]));
        return WaitForPromptOrLoopAsync(settled, _fullGameTask, ct);
    }

    /// <summary>The driver of the full game started by
    /// <see cref="StartFullGameAsync"/>; null before then. Lets the
    /// composition test walk the live object graph.</summary>
    internal GameDriver? Driver { get; private set; }

    /// <summary>
    /// Await the driver run. On a concession (CR 104.3a) the run ends through
    /// the engine's own game-over gate; if a declined prompt surfaced as a
    /// cancellation instead, absorb it so <see cref="FullGameTask"/> completes
    /// rather than faulting. Publishes the conceder's
    /// <see cref="PlayerLostEvent"/> once the engine is quiescent and before
    /// the task completes.
    /// </summary>
    private async Task<GameDriver.GameResult> RunDriverAsync(Task<GameDriver.GameResult> run, Player startingPlayer)
    {
        try
        {
            GameDriver.GameResult result;
            try
            {
                result = await run.ConfigureAwait(false);
            }
            catch (Exception ex) when (ConcedingPlayer is not null)
            {
                // CR 104.3a — the game ended by concession. Declined prompts
                // can surface as a cancellation, or as a fault in engine/card
                // code that consumed a decline it didn't expect (e.g. indexed
                // [0] of an empty choice). Either way the concession decides the
                // game: contain it (a fault is reported, not rethrown) and end
                // with the concession result, settled by FixGameResult below.
                if (ex is not OperationCanceledException)
                {
                    ReportContainedFault(ex, "engine fault while unwinding after a concession; game ended by the concession");
                }
                result = new GameDriver.GameResult(_currentTurn, null, startingPlayer);
            }
            // CR 104.3a — a concession the run stopped before taking up.
            if (_game.HasPendingConcession)
            {
                using var scope = _game.EnterRegistryScope();
                _game.SettleConcessions();
            }
            BeforeGameResultForTest?.Invoke();
            result = FixGameResult(result);
            AfterGameResultForTest?.Invoke();
            PublishConcessionLoss();
            return result;
        }
        finally
        {
            // Game over (won, conceded, or faulted): final snapshot, CR 104.
            ExitEngineRunning();
        }
    }

    /// <summary>
    /// The driver has stopped: fix the result, under the concede lock, so a
    /// concession either happened before this point (and decides the result)
    /// or arrives after it (and is a no-op, see <see cref="ConcedeAsync"/>).
    /// CR 104.3a — after a concession the conceder has lost; the one player
    /// left wins (CR 104.2a), and if none is left it is a draw (CR 104.4a).
    /// </summary>
    private GameDriver.GameResult FixGameResult(GameDriver.GameResult driverResult)
    {
        lock (_concedeLock)
        {
            _gameResultFixed = true;
            // The standing as the game stands now: the driver's result was
            // made before a concession that came as it stopped.
            var standing = _game.Standing;
            if (_concedingPlayer is null) return driverResult with { Standing = standing };
            return driverResult with { Winner = standing.Winner, Standing = standing };
        }
    }

    /// <summary>Task representing the in-flight full-game run, or null
    /// when only <see cref="StartAsync"/> was called.</summary>
    public Task<GameDriver.GameResult>? FullGameTask => _fullGameTask;

    private readonly object _concedeLock = new();
    private Player? _concedingPlayer;
    private bool _concessionPublished;
    private bool _gameResultFixed;

    // Players whose PlayerLostEvent has gone out (SBA or concession), so a
    // loss is published at most once per player.
    private readonly HashSet<Guid> _lossPublished = new();

    /// <summary>Test hook: runs on the engine flow right after the game
    /// result is fixed, before <see cref="FullGameTask"/> completes.</summary>
    internal Action? AfterGameResultForTest { get; set; }

    /// <summary>Test hook: runs on the engine flow after the driver stopped,
    /// right before the game result is fixed.</summary>
    internal Action? BeforeGameResultForTest { get; set; }

    private Player? ConcedingPlayer
    {
        get { lock (_concedeLock) return _concedingPlayer; }
    }

    /// <summary>
    /// CR 104.3a — <paramref name="playerId"/> concedes: they leave the game
    /// and lose it. Conceding twice, or once the game is already over, or by a
    /// player who has already left, is a no-op.
    ///
    /// <para><b>The concession ends the game</b> (at most one other player is
    /// in it; CR 104.2a, that player wins). The loser is marked lost at once
    /// (so every engine game-over gate sees it), every seat's pending prompts
    /// are completed with their decline value and later prompts are answered
    /// the same way, the engine runs to its game-over gate, the
    /// <see cref="PlayerLostEvent"/> is published, and
    /// <see cref="FullGameTask"/> completes without faulting. The returned task
    /// completes once the game has ended (for a full game: once
    /// <see cref="FullGameTask"/> has completed — after a bot seat that is
    /// mid-decision returns).</para>
    ///
    /// <para><b>Two or more other players stay</b> (CR 800.4): the game goes on
    /// without the player. Only their seat is closed: their pending prompt is
    /// answered with its decline value and they are asked nothing more. They
    /// leave the next time the game checks its state (before a player would
    /// receive priority), by the same procedure as a loss (CR 800.4a), and the
    /// <see cref="PlayerLostEvent"/> is published then. The returned task
    /// completes once they have left; while another player's prompt is pending
    /// that is after that player has answered.</para>
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="playerId"/> is not a seat of this game.</exception>
    public async Task ConcedeAsync(Guid playerId)
    {
        var seat = RequireSeat(playerId, nameof(playerId));
        Player? player = seat.Player;
        // CR 800.4 — set when the game goes on after this concession.
        Task? left = null;

        // Ordering (all under _concedeLock, then every seat's agent lock):
        //   1. decide: a concession already recorded, a fixed game result
        //      (FixGameResult), a finished run, one player left, or this
        //      player already lost ⇒ no-op;
        //   2. record the conceder;
        //   3. with EVERY seat's agent lock held: mark the conceder lost
        //      (CR 104.3a: immediately) and close every seat — so no Submit on
        //      any seat is accepted after this point or interleaves with it;
        //   4. release the agent locks, decline the outstanding prompts.
        // The lost flag is a volatile write (Player._hasLost): a single
        // monotonic false→true flag the engine reads at its game-over gates,
        // so it needs visibility, not a lock. An answer accepted before the
        // close but not yet picked up by the engine is replaced with the
        // decline value (RemoteAgent.DeliverUnlessClosed); one the engine was
        // already applying when the concession landed finishes — it was
        // made before the concession.
        lock (_concedeLock)
        {
            var gameOver = _concedingPlayer != null
                || _gameResultFixed
                || (_fullGameTask?.IsCompleted ?? false)
                || Seats.Count(p => !p.HasLost) <= 1;
            if (gameOver || player.HasLost)
            {
                player = null;
            }
            else
            {
                var conceder = player;
                if (Seats.Count(p => !p.HasLost && !ReferenceEquals(p, conceder)) > 1)
                {
                    // CR 800.4 — the others play on. The game takes the
                    // concession up on its own flow, between two actions; only
                    // the conceder's seat stops answering.
                    left = _game.ConcedeWhenNextChecked(conceder);
                    seat.Remote.Close();
                    player = null;
                }
                else
                {
                    _concedingPlayer = conceder;
                    RemoteAgent.CloseAll(
                        _seats.Select(s => s.Remote).ToList(), () => _game.ConcedeEndingTheGame(conceder));
                }
            }
        }

        var run = (Task?)_fullGameTask ?? _loopTask;
        if (left != null)
        {
            if (run != null && !run.IsCompleted)
            {
                await Task.WhenAny(left, run).ConfigureAwait(false);
            }
            if (!left.IsCompleted)
            {
                // No flow is running the game (not started, between rounds), or
                // it stopped first: a full game settles it as it stops
                // (RunDriverAsync); otherwise it is taken up here.
                if (_fullGameTask is { } full && ReferenceEquals(run, full))
                {
                    try { await full.ConfigureAwait(false); }
                    catch { /* the run's own fault, reported by FullGameTask */ }
                }
                if (!left.IsCompleted)
                {
                    using var scope = _game.EnterRegistryScope();
                    _game.SettleConcessions();
                }
            }
            await left.ConfigureAwait(false);
            return;
        }

        if (run != null)
        {
            try
            {
                await run.ConfigureAwait(false);
            }
            catch (Exception ex) when (ConcedingPlayer is not null)
            {
                // Single-round loop: a cancelled decline is the expected exit;
                // any other fault while unwinding is contained (see RunDriverAsync).
                if (ex is not OperationCanceledException)
                {
                    ReportContainedFault(ex, "engine fault while unwinding after a concession; game ended by the concession");
                }
            }
        }
        if (player != null && _fullGameTask == null)
        {
            // No driver to publish from (not started / single-round loop).
            PublishConcessionLoss();
        }
    }

    private void PublishConcessionLoss()
    {
        Player? loser;
        lock (_concedeLock)
        {
            if (_concedingPlayer == null || _concessionPublished) return;
            _concessionPublished = true;
            loser = _concedingPlayer;
            if (!_lossPublished.Add(loser.Id)) return;
        }
        // Published after the run (or with none): handlers still belong to
        // this game.
        using var scope = _game.EnterRegistryScope();
        var turn = _game.Departures.LastOrDefault(d => ReferenceEquals(d.Player, loser))?.Turn ?? _currentTurn;
        EventBus.Publish(new PlayerLostEvent(loser, LeaveReason.Conceded, turn));
    }

    /// <summary>
    /// Submit a player command. Returns when the engine has processed it
    /// (which may include resolving stack objects and reaching the next
    /// prompt).
    /// </summary>
    public async Task SubmitAsync(GameCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!_seatsById.TryGetValue(command.PlayerId, out var seat))
            throw new InvalidOperationException($"Unknown player {command.PlayerId}.");
        var agent = seat.Remote;

        // After a seat-swap the effective agent for that seat is no longer
        // the RemoteAgent — the bot drives itself, so external Submit calls
        // are nonsensical.
        if (!ReferenceEquals(seat.Agent, agent))
            throw new InvalidOperationException("Cannot submit to a bot seat.");

        // Capture the signal BEFORE submitting. agent.Submit resolves the
        // TCS the engine is awaiting; the engine then resumes on the
        // threadpool and (typically) reaches the next agent prompt, which
        // pulses our signal. Awaiting here guarantees the next SubmitAsync
        // sees a registered prompt instead of "Agent has no pending prompt".
        var settled = _nextPromptSignal.Task;

        agent.Submit(command);
        _log.Append(command);

        var loop = _loopTask ?? _fullGameTask;
        await WaitForPromptOrLoopAsync(settled, loop, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for either the next-prompt signal to fire or the active
    /// engine task to complete (whichever comes first). Re-throws if the
    /// engine task ended in a faulted state so the test/HTTP caller sees
    /// the real exception instead of a silent hang on the next submit.
    /// </summary>
    private static async Task WaitForPromptOrLoopAsync(
        Task settled,
        Task? loop,
        CancellationToken ct)
    {
        if (loop == null)
        {
            await settled.WaitAsync(ct).ConfigureAwait(false);
            return;
        }
        var done = await Task.WhenAny(settled, loop).ConfigureAwait(false);
        if (done == loop && loop.IsFaulted)
        {
            await loop.ConfigureAwait(false); // surface the exception
        }
    }

    /// <summary>Append-only log of every command submitted via SubmitAsync.</summary>
    public ActionLog Log => _log;

    /// <summary>
    /// Full snapshot including action log + the deterministic-replay inputs
    /// (RNG seed, seat ids, instance-id → card-name map). Pair with
    /// <see cref="FromSnapshot"/> to fast-forward a fresh facade to this state.
    /// </summary>
    public GameSnapshot SaveSnapshot() => new(
        State: GetState(),
        Log: _log.Actions.Select(a => new LoggedCommand(a.At, a.Command)).ToList(),
        Seed: _gameSeed ?? 0,
        SeatIds: Seats.Select(p => p.Id).ToList(),
        InstanceNames: BuildInstanceNameMap());

    /// <summary>
    /// Map every live card instance id → its name, so <see cref="FromSnapshot"/>
    /// can translate the action log's id-bearing commands onto the rebuilt
    /// facade's freshly-minted cards by name + position (the verbatim ids
    /// don't survive the rebuild — deferred id-reseeding). We snapshot the
    /// whole board, not just ids that appear in the log, so a later id-bearing
    /// command always resolves.
    /// </summary>
    private IReadOnlyDictionary<Guid, string> BuildInstanceNameMap()
    {
        var zoneTypes = new[]
        {
            ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard,
            ZoneType.Library, ZoneType.Exile, ZoneType.Stack,
        };
        // Last-wins on a duplicate InstanceId, matching the original nested-loop
        // indexer assignment. (A card lives in exactly one zone, so InstanceIds
        // are unique here in practice; the indexer keeps the prior semantics
        // rather than throwing as ToDictionary would on a collision.)
        var map = new Dictionary<Guid, string>();
        foreach (var card in Seats
                     .SelectMany(player => zoneTypes
                         .SelectMany(zoneType => player.Zones.GetZone(zoneType).GetCards())))
        {
            map[card.InstanceId] = card.Name;
        }
        return map;
    }

    /// <summary>
    /// Replay-from-command-log (PLAN 08 / Phase 29.x). Rebuild a fresh facade
    /// from <paramref name="snapshot"/> and fast-forward it to the captured
    /// state by re-applying every logged command, with event fan-out
    /// SUPPRESSED so the historical events never re-reach a subscriber.
    ///
    /// <para>The fresh facade is produced by <paramref name="buildFreshFacade"/>
    /// — the caller's own deck/board-seeding code, reused verbatim so the
    /// initial position matches. The game is then started with the SAME
    /// <see cref="GameSnapshot.Seed"/> + a FRESH <see cref="LogicalClock"/>, so
    /// shuffles, draws, and order-determining timestamps replay identically.
    /// As each prompt arrives we pop the next logged command, rebind its
    /// nondeterministic ids (seat + card-by-name) onto the rebuilt facade's
    /// live objects, and submit it through the real <see cref="SubmitAsync"/>
    /// path. Suppression is lifted once the log is exhausted, so the returned
    /// facade is a normal LIVE facade (its subscribers simply saw none of the
    /// replayed history).</para>
    ///
    /// <para>Replay is STRUCTURAL, not id-identical — the rebuilt facade mints
    /// new Guids. Full id-identical replay (client-facing rehydration) needs
    /// the deferred id-reseeding step.</para>
    /// </summary>
    /// <param name="snapshot">The saved game (seed + ordered command log).</param>
    /// <param name="buildFreshFacade">Builds a fresh facade with the SAME
    /// initial board/decks the original snapshot started from.</param>
    /// <param name="onFacadeCreated">Optional hook invoked the instant the
    /// fresh facade exists, BEFORE replay starts — used by tests to attach a
    /// subscriber and prove fan-out suppression holds across the fast-forward.</param>
    public static async Task<GameFacade> FromSnapshot(
        GameSnapshot snapshot,
        Func<GameFacade> buildFreshFacade,
        Action<GameFacade>? onFacadeCreated = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(buildFreshFacade);

        return await ReplayInternalAsync(
            buildFreshFacade,
            seed: snapshot.Seed,
            originalSeatIds: snapshot.OriginalSeatIds,
            instanceNames: snapshot.InstanceNames,
            log: snapshot.Log,
            onFacadeCreated: onFacadeCreated,
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// PLAN 08 (body) — replica rehydration entry point. Reconstructs a LIVE
    /// <see cref="GameFacade"/> from the pinned game <paramref name="seed"/> + the
    /// ordered command log (<paramref name="commandsSinceCheckpoint"/> — the whole
    /// log when there is no checkpoint, or the checkpoint's bundled prefix
    /// concatenated with the commands issued since), reaching the live state by
    /// re-applying every command through the real <see cref="SubmitAsync"/> path
    /// with event fan-out SUPPRESSED across the replay (the bridge attaches only
    /// AFTER replay completes, so a rehydrated facade never re-emits history).
    ///
    /// <para>Unlike <see cref="FromSnapshot"/>, this OWNS the per-game
    /// <see cref="DeterministicIdScope"/> (seeded from <paramref name="seed"/>),
    /// installing it around BOTH <paramref name="buildFreshFacade"/> (initial
    /// board construction) AND the replay. With the same seed + same command
    /// order, every portal-facing id (<c>Player.Id</c>, <c>Card.InstanceId</c>,
    /// stack ids) is reproduced byte-for-byte — the property the portal reducer
    /// needs for a crashed game to resume seamlessly on another replica.</para>
    ///
    /// <para>Because the rebuild is id-identical, the logged commands' verbatim
    /// ids already match the rebuilt facade's live objects — id rebinding is a
    /// no-op safety net rather than a correctness requirement.</para>
    /// </summary>
    /// <param name="buildFreshFacade">Builds a fresh facade with the SAME initial
    /// board/decks the original started from (deck composition is reconstructable
    /// from the persisted match seed + deck snapshot).</param>
    /// <param name="seed">The pinned per-game RNG seed (<c>Match.GameSeed</c>).</param>
    /// <param name="commandsSinceCheckpoint">The ordered command log to replay.</param>
    /// <param name="onFacadeCreated">Optional hook invoked the instant the fresh
    /// facade exists, BEFORE replay starts (tests attach a subscriber to prove
    /// fan-out suppression holds).</param>
    public static async Task<GameFacade> Rehydrate(
        Func<GameFacade> buildFreshFacade,
        int seed,
        IReadOnlyList<LoggedCommand> commandsSinceCheckpoint,
        Action<GameFacade>? onFacadeCreated = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(buildFreshFacade);
        ArgumentNullException.ThrowIfNull(commandsSinceCheckpoint);

        // OWN the id scope so the caller doesn't have to: install a per-game
        // deterministic id source seeded from the game seed around BOTH the
        // board build and the replay. The driver continues this source via
        // PushIfNone, so run-minted ids continue the same monotonic sequence —
        // the rehydrated facade comes out id-identical to the original.
        using var idScope = DeterministicIdScope.Push(new DeterministicIdSource(seed));

        return await ReplayInternalAsync(
            buildFreshFacade,
            seed: seed,
            originalSeatIds: [],
            instanceNames: null,
            log: commandsSinceCheckpoint,
            onFacadeCreated: onFacadeCreated,
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Shared replay engine behind <see cref="FromSnapshot"/> and
    /// <see cref="Rehydrate"/>: build a fresh facade, start it with the given
    /// seed (on its game's own, fresh logical clock), and fast-forward by re-applying every logged
    /// command (rebinding nondeterministic ids when a seat/name map is supplied —
    /// a no-op under an id-identical rehydrate) with event fan-out suppressed.
    /// </summary>
    private static async Task<GameFacade> ReplayInternalAsync(
        Func<GameFacade> buildFreshFacade,
        int seed,
        IReadOnlyList<Guid> originalSeatIds,
        IReadOnlyDictionary<Guid, string>? instanceNames,
        IReadOnlyList<LoggedCommand> log,
        Action<GameFacade>? onFacadeCreated,
        CancellationToken ct)
    {
        var facade = buildFreshFacade();
        onFacadeCreated?.Invoke(facade);

        // Map the snapshot's original seat ids onto the rebuilt facade's
        // freshly-minted seats so each logged command's PlayerId rebinds.
        var seatById = new Dictionary<Guid, Player>();
        if (originalSeatIds.Count > 0 && originalSeatIds.Count != facade.Seats.Count)
        {
            throw new ArgumentException(
                $"The snapshot has {originalSeatIds.Count} seats and the rebuilt game {facade.Seats.Count}.",
                nameof(buildFreshFacade));
        }
        for (var i = 0; i < originalSeatIds.Count; i++)
        {
            if (originalSeatIds[i] != default) seatById[originalSeatIds[i]] = facade.Seats[i];
        }

        var names = instanceNames ?? new Dictionary<Guid, string>();

        // Fan-out suppression for the whole fast-forward. Folding into state
        // still happens (GetState stays correct); only external broadcast is
        // gated.
        facade._suppressEventFanout = true;
        try
        {
            var channel = System.Threading.Channels.Channel.CreateUnbounded<PromptDto>();
            using var sub = facade.SubscribePrompts(p => channel.Writer.TryWrite(p));

            // No clock: the rebuilt game runs on its own, as the original did.
            await facade.StartFullGameAsync(
                maxTurns: 30,
                rng: new Majik.Core.Random.GameRandom(seed),
                ct: ct).ConfigureAwait(false);

            var game = facade._fullGameTask!;
            var pending = new Queue<LoggedCommand>(log);

            // Prompt-driven replay: the rebuilt game raises prompts in the
            // SAME order as the original (same seed). The original command log
            // is 1:1 with the original's HUMAN prompts only — bot seats answer
            // in-engine via IPlayerAgent.ChooseAsync and are NEVER logged
            // (SubmitAsync rejects bot seats, so RecordCommand only fires on
            // accepted human commands). For a vs-bot match the rehydrated facade
            // re-installs the deterministic BotPlayerAgent (same archetype +
            // seed), so the bot seat re-makes the SAME decisions in-engine and
            // its prompts never reach this channel (they don't go through the
            // RemoteAgent.PromptRequested path SubscribePrompts listens on). The
            // IsHumanSeat guard below is the explicit contract: only HUMAN
            // prompts consume a logged command; any non-human prompt that
            // somehow surfaces is answered by its own agent, not by dequeuing a
            // human command (which would desync the human log against the wrong
            // prompt).
            while (pending.Count > 0)
            {
                if (game.IsCompleted) break;

                var read = channel.Reader.WaitToReadAsync(ct).AsTask();
                var winner = await Task.WhenAny(read, game).ConfigureAwait(false);
                if (winner == game) break;
                if (!await read.ConfigureAwait(false)) break;
                if (!channel.Reader.TryRead(out var prompt)) continue;

                // Bot-seat prompt (defensive — normally never reaches here):
                // do NOT consume a logged human command; the seat's own
                // re-installed agent answers it in-engine.
                if (!facade.IsHumanSeat(prompt.PlayerId)) continue;

                var logged = pending.Dequeue();
                var rebound = RebindForReplay(
                    facade, logged.Command, prompt, seatById, names);

                try
                {
                    await facade.SubmitAsync(rebound, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    // A closed/bot seat or already-finished game — stop
                    // replaying; the state fold has already advanced as far as
                    // the engine accepted.
                    break;
                }
            }
        }
        finally
        {
            facade._suppressEventFanout = false;
        }

        return facade;
    }

    /// <summary>
    /// Rebind a logged command onto the rebuilt facade's live objects: its
    /// <see cref="GameCommand.PlayerId"/> is set to the seat the current prompt
    /// targets (authoritative — the engine is asking THAT seat), and every
    /// card instance id it carries is translated old-id → name (via
    /// <paramref name="instanceNames"/>) → the rebuilt facade's matching live
    /// card. Defender/player ids in combat declarations rebind through the
    /// seat map. Ids that don't resolve are passed through unchanged (the
    /// engine validates and the worst case is a skipped action — structural
    /// equivalence is the bar, not verbatim ids).
    /// </summary>
    private static GameCommand RebindForReplay(
        GameFacade facade,
        GameCommand command,
        PromptDto prompt,
        IReadOnlyDictionary<Guid, Player> seatById,
        IReadOnlyDictionary<Guid, string> instanceNames)
    {
        // PlayerId: trust the prompt — the engine is asking this exact seat.
        var withSeat = command with { PlayerId = prompt.PlayerId };

        Guid Card(Guid oldId)
        {
            if (oldId == default) return oldId;
            if (!instanceNames.TryGetValue(oldId, out var name)) return oldId;
            return facade.ResolveLiveCardByName(name, oldId, instanceNames) ?? oldId;
        }

        Guid PlayerId(Guid oldId) =>
            seatById.TryGetValue(oldId, out var p) ? p.Id : oldId;

        IReadOnlyList<Guid> Cards(IReadOnlyList<Guid> ids) =>
            ids.Select(Card).ToList();

        string? RemapExiledCardOption(string? optionId, string prefix) =>
            optionId is not null
            && optionId.StartsWith(prefix, StringComparison.Ordinal)
            && Guid.TryParse(optionId[prefix.Length..], out var exiled)
                ? prefix + Card(exiled)
                : null;

        return withSeat switch
        {
            PlayLandCommand c => c with { LandInstanceId = Card(c.LandInstanceId) },
            CastSpellCommand c => c with
            {
                CardInstanceId = Card(c.CardInstanceId),
                TargetInstanceIds = Cards(c.TargetInstanceIds),
                // A pitch or evoke option names the card to exile by instance id.
                CastOptionId = RemapExiledCardOption(c.CastOptionId, CastOptions.PitchIdPrefix)
                    ?? RemapExiledCardOption(c.CastOptionId, CastOptions.EvokeIdPrefix)
                    ?? c.CastOptionId,
            },
            ChooseTargetsCommand c => c with { TargetInstanceIds = Cards(c.TargetInstanceIds) },
            ChooseManaCommand c => c with { SourceInstanceIds = Cards(c.SourceInstanceIds) },
            ActivateManaAbilityCommand c => c with { PermanentInstanceId = Card(c.PermanentInstanceId) },
            ActivateAbilityCommand c => c with { PermanentInstanceId = Card(c.PermanentInstanceId) },
            ChooseCardsToBottomCommand c => c with { CardInstanceIds = Cards(c.CardInstanceIds) },
            ChooseLibraryPickCommand c => c with
            {
                SelectedInstanceId = c.SelectedInstanceId is { } id ? Card(id) : null,
            },
            ChooseSurveilCommand c => c with
            {
                ToGraveyardInstanceIds = Cards(c.ToGraveyardInstanceIds),
                TopOrderInstanceIds = Cards(c.TopOrderInstanceIds),
            },
            ChooseScryCommand c => c with
            {
                ToBottomInstanceIds = Cards(c.ToBottomInstanceIds),
                TopOrderInstanceIds = Cards(c.TopOrderInstanceIds),
            },
            ChooseFromRevealedCommand c => c with
            {
                InstanceId = c.InstanceId is { } id ? Card(id) : null,
            },
            ChoiceCommand c => c with { SelectedInstanceIds = Cards(c.SelectedInstanceIds) },
            DeclareAttackersCommand c => c with
            {
                Attackers = c.Attackers
                    .Select(a => new AttackerDeclarationDto(Card(a.AttackerInstanceId), PlayerId(a.DefenderId)))
                    .ToList(),
            },
            DeclareBlockersCommand c => c with
            {
                Blockers = c.Blockers
                    .Select(b => new BlockerDeclarationDto(Card(b.BlockerInstanceId), Card(b.AttackerInstanceId)))
                    .ToList(),
            },
            // OrderTriggersCommand carries stack-object ids (not card ids) that
            // are freshly minted per run; an empty list ("as presented") is the
            // determinism-safe replay choice and is what the scripted driver
            // emits. Pass through; the engine tolerates unknown ids.
            _ => withSeat,
        };
    }

    /// <summary>
    /// Resolve a live card by name on the rebuilt facade, biased to the seat
    /// that owned the original id when known. Returns the live InstanceId, or
    /// null if no live card of that name exists. Used by replay rebinding —
    /// best-effort, since duplicate-named cards (a legendary pair) are
    /// interchangeable for the structural bar.
    /// </summary>
    private Guid? ResolveLiveCardByName(
        string name, Guid originalId, IReadOnlyDictionary<Guid, string> instanceNames)
    {
        foreach (var player in Seats)
        {
            foreach (var zoneType in new[]
                     {
                         ZoneType.Battlefield, ZoneType.Hand, ZoneType.Graveyard,
                         ZoneType.Library, ZoneType.Exile, ZoneType.Stack,
                     })
            {
                foreach (var card in player.Zones.GetZone(zoneType).GetCards())
                {
                    if (string.Equals(card.Name, name, StringComparison.Ordinal))
                    {
                        return card.InstanceId;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Full-information snapshot (spectator view). Use
    /// <see cref="GetStateFor"/> for a per-player view that masks
    /// the other players' hidden zones.
    /// <para>Thread-safe. On the engine's own flow (engine code, event and
    /// prompt handlers, a bot deciding) and whenever no game is running, the
    /// snapshot is built from live state. From any other thread while a game
    /// runs, the immutable snapshot the engine last published is returned
    /// (refreshed before every prompt, at each priority grant / step start
    /// for views being read, and at game end) — live objects are never
    /// touched off the engine flow.</para></summary>
    public GameStateDto GetState()
    {
        if (TryReadLive(viewer: null) is { } live) return live;
        Interlocked.Or(ref _requestedViews, SpectatorView);
        return Volatile.Read(ref _published)!.Spectator!;
    }

    /// <summary>Per-player snapshot. CR 706 hidden information (the other
    /// players' hands) is masked. Pass the requesting player's id; returns null
    /// when the id matches no slot in this game. Thread-safe on the same
    /// terms as <see cref="GetState"/>.</summary>
    public GameStateDto? GetStateFor(Guid viewerPlayerId)
    {
        if (!_seatsById.TryGetValue(viewerPlayerId, out var seat)) return null;
        if (TryReadLive(seat.Player) is { } live) return live;

        Interlocked.Or(ref _requestedViews, ViewOf(seat));
        return Volatile.Read(ref _published)!.BySeat[seat.Index]!;
    }

    private GameStateDto BuildState(Player? viewer)
    {
        // The snapshot reads registries (a revealed top card): this game's, on
        // whatever flow asks, also before the start and after the end.
        using var scope = _game.EnterRegistryScope();
        return StateSnapshotter.Snapshot(
            GameId, turnNumber: _currentTurn, phase: _currentPhase,
            activePlayer: _currentActivePlayer ?? _game.Services.Priority.CurrentPlayer ?? Seats[0],
            players: Seats,
            stack: _game.Services.Stack,
            viewer: viewer,
            turnState: _currentTurnState,
            // PLAN 04 — report the last event's seq; reading does NOT advance it.
            seq: Interlocked.Read(ref _lastEventSeq),
            priorityPlayer: _priorityHolder);
    }

    /// <summary>CR 117.1 — the player holding priority, or null. Written only
    /// on the engine flow; read by snapshot builds (engine flow, or not running).</summary>
    private volatile Player? _priorityHolder;

    // ── Published snapshot (thread-safe state reads) ──────────────────────
    // The engine flow is the only flow that walks live game objects (layer
    // Compute writes ContinuousEffectsService caches, so even a "read" from a
    // foreign thread races the engine and can corrupt it). The engine flow is
    // identified by an AsyncLocal set where the driver / single-round loop is
    // started: it flows into every engine continuation (and into handlers the
    // engine invokes synchronously), but not into a foreign caller's thread.

    // One bit per view: the spectator's, then one per seat.
    private const int SpectatorView = 1;
    private static int ViewOf(FacadeSeat seat) => SpectatorView << (seat.Index + 1);
    private int AllViews => (SpectatorView << (_seats.Length + 1)) - 1;

    /// <param name="BySeat">Indexed like <see cref="Seats"/>; never written once published.</param>
    private sealed record PublishedStates(GameStateDto? Spectator, GameStateDto?[] BySeat);

    private PublishedStates? _published;
    private int _requestedViews;
    private volatile bool _engineRunning;

    private readonly object _liveReadLock = new();

    /// <summary>
    /// Invoke an EXTERNAL callback (a public subscriber) with the engine-flow
    /// tag cleared, restoring it afterwards. Anything the callback does
    /// synchronously, and anything it schedules (Task.Run, timers, await
    /// continuations capture the ExecutionContext at that moment), is then a
    /// foreign caller: GetState returns the published snapshot. Internal
    /// engine callees (bus handlers, bots, card closures) are not routed
    /// through here and keep live reads.
    /// </summary>
    internal static void RunOffEngineFlow(Action callback) => Majik.Core.Game.EngineFlow.RunExternal(callback);


    /// <summary>Test hook: does the calling flow count as this facade's
    /// engine flow (live reads, no lock)?</summary>
    internal bool IsOnEngineFlow => ReferenceEquals(Majik.Core.Game.EngineFlow.Current, this);

    /// <summary>Test hook: the priority manager (decision window, CR 117).</summary>
    internal Majik.Core.Game.PriorityManager Priority => _game.Services.Priority;

    /// <summary>Live build when allowed: on the engine flow (single-threaded
    /// by construction, no lock), or while no engine is running (serialised,
    /// since two foreign readers would race each other on the layer caches).
    /// Null = a foreign thread while the engine runs → use the published
    /// snapshot.</summary>
    private GameStateDto? TryReadLive(Player? viewer)
    {
        if (_engineRunning && ReferenceEquals(Majik.Core.Game.EngineFlow.Current, this)) return BuildState(viewer);
        if (_engineRunning) return null;
        lock (_liveReadLock)
        {
            // Re-check: the engine may have started while we waited.
            return _engineRunning ? null : BuildState(viewer);
        }
    }

    /// <summary>Start an engine task on the engine flow: publish the opening
    /// snapshot, switch foreign reads to it, and tag the task's async flow
    /// (every continuation, and every handler the engine calls synchronously,
    /// inherits the tag; the caller's flow is restored before returning).</summary>
    private TTask StartOnEngineFlow<TTask>(Func<TTask> start) where TTask : Task
    {
        lock (_liveReadLock)
        {
            PublishSnapshot(allViews: true);
            _engineRunning = true;
        }
        var previous = Majik.Core.Game.EngineFlow.Current;
        Majik.Core.Game.EngineFlow.Current = this;
        try { return start(); }
        finally { Majik.Core.Game.EngineFlow.Current = previous; }
    }

    /// <summary>
    /// Rebuild and publish the snapshot. Engine flow (or engine not running)
    /// only. <paramref name="allViews"/> = rebuild every view (before a prompt,
    /// at start and end); otherwise only the views an off-engine reader has
    /// asked for (zero cost when nobody reads off-engine, e.g. bot sims).
    /// </summary>
    private void PublishSnapshot(bool allViews)
    {
        var mask = allViews ? AllViews : Volatile.Read(ref _requestedViews);
        if (mask == 0) return;
        try
        {
            var previous = Volatile.Read(ref _published);
            var next = new PublishedStates(
                (mask & SpectatorView) != 0 ? BuildState(null) : previous?.Spectator,
                Array.ConvertAll(_seats, seat =>
                    (mask & ViewOf(seat)) != 0 ? BuildState(seat.Player) : previous?.BySeat[seat.Index]));
            Volatile.Write(ref _published, next);
        }
        catch (Exception) when (!allViews)
        {
            // Event-driven refresh: keep the previous snapshot rather than
            // throwing out of an engine event handler (DEBUG fail-fast).
        }
    }

    /// <summary>Engine finished (normally, by concession, or faulted): publish
    /// the final snapshot, then let reads go live (nothing else mutates).</summary>
    private void ExitEngineRunning()
    {
        // Nobody holds priority once the engine stopped (game over, or the
        // single round ended).
        _priorityHolder = null;
        try { PublishSnapshot(allViews: true); }
        catch (Exception) { /* a faulted game may not snapshot; reads go live below */ }
        lock (_liveReadLock) _engineRunning = false;
    }

    /// <summary>
    /// Stream events. Returned <see cref="IDisposable"/> unsubscribes.
    /// <para>
    /// <b>Full information — never send these to a player.</b> Each
    /// <see cref="EventDto"/> is <see cref="EventEnvelope.Public"/>, built with
    /// no viewer (<c>EventPayloadBuilder.Build(e, viewer: null)</c>): it names
    /// cards moving between hidden zones (CR 706), the card a player drew, the
    /// cards surveilled to the top of a library, and the card underneath a
    /// face-down permanent (CR 708.2). It is for spectator/replay, logs, tests
    /// and in-process tools. To deliver events to a seat, use
    /// <see cref="SubscribeEnvelopes"/> and send that seat
    /// <see cref="EventEnvelope.PerPlayer"/>[playerId] whenever
    /// <see cref="EventEnvelope.PerPlayer"/> is non-null (it is non-null
    /// exactly when <c>EventPayloadBuilder.RequiresPerViewerMasking</c> says the
    /// payload differs per viewer); <see cref="EventEnvelope.Public"/> is safe
    /// to broadcast only when it is null.
    /// </para>
    /// </summary>
    public IDisposable Subscribe(Action<EventDto> handler)
    {
        _subscribers.Add(handler);
        return new Subscription(() => _subscribers.Remove(handler));
    }

    /// <summary>
    /// Stream <see cref="EventEnvelope"/>s — same firing cadence as
    /// <see cref="Subscribe(Action{EventDto})"/> but the handler receives
    /// the full envelope (public payload + optional per-player overrides).
    /// Used by <c>MatchFacadeBridge</c> so it can route per-recipient
    /// publishes for events that mask card identity (CR 706).
    /// </summary>
    public IDisposable SubscribeEnvelopes(Action<EventEnvelope> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _envelopeSubscribers.Add(handler);
        return new Subscription(() => _envelopeSubscribers.Remove(handler));
    }

    /// <summary>
    /// Subscribe to prompt envelopes. Fires once each time the engine
    /// transitions to awaiting a command from a player. Returned
    /// <see cref="IDisposable"/> detaches the handler.
    /// </summary>
    public IDisposable SubscribePrompts(Action<PromptDto> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_promptSubscribers) _promptSubscribers.Add(handler);
        return new Subscription(() =>
        {
            lock (_promptSubscribers) _promptSubscribers.Remove(handler);
        });
    }

    private readonly List<Action<PromptDto>> _promptSubscribers = new();

    /// <summary>
    /// A seat's agent is about to wait (engine flow). In order:
    /// <list type="number">
    ///   <item>publish every state view (quiescent point; a client reading
    ///     state on receipt of the prompt sees this prompt's state);</item>
    ///   <item>build the <see cref="PromptDto"/> ONCE, from the payload the
    ///     agent captured when it raised the prompt;</item>
    ///   <item>hand that same instance to every observer, off the engine flow;</item>
    ///   <item>only then release <see cref="SubmitAsync"/> / <see cref="StartAsync"/>
    ///     waiters — so no submitter they release can answer the prompt before
    ///     every observer has it (and even an observer that answers at once
    ///     can't strip the payload: it was captured up front).</item>
    /// </list>
    /// </summary>
    private void OnPromptRaised(Player player, IReadOnlyList<Type> kinds, PromptPayload? payload)
    {
        PublishOnEngineFlow(allViews: true);
        var prompt = BuildPrompt(player, kinds, payload);
        // Swap the signal BEFORE the fan-out: a SubmitAsync an observer starts
        // during the fan-out captures the NEW signal and is released by the
        // engine's next prompt (or the end of the run), not by this one's
        // pulse — so it returns only once the engine processed its command.
        // Waiters that captured the old signal are released after the fan-out.
        var previousSignal = Interlocked.Exchange(ref _nextPromptSignal, NewSignal());
        Action<PromptDto>[] observers;
        lock (_promptSubscribers) observers = _promptSubscribers.ToArray();
        foreach (var observer in observers)
        {
            try { RunOffEngineFlow(() => observer(prompt)); }
            catch { /* one observer's fault must not starve the others or the engine */ }
        }
        previousSignal.TrySetResult(true);
    }

    // Forward the agent's per-prompt payload (currently: library-search
    // candidate list + label + full library view,
    // see RemoteAgent.ChooseLibraryPickAsync) onto the wire PromptDto.
    // The payload is the one RemoteAgent captured under its lock when it
    // raised the prompt (see OnPromptRaised), so it is populated for the
    // kinds that need it (null otherwise) even if an answer already arrived.
    // Privacy: the PromptDto is published only to the seat whose agent fired
    // PromptRequested (per-recipient SignalR routing in MatchFacadeBridge).
    // LibraryView is therefore never visible to another player.
    private PromptDto BuildPrompt(Player player, IReadOnlyList<Type> kinds, PromptPayload? payload)
    {
        return new PromptDto(
            GameId: GameId,
            PlayerId: player.Id,
            ExpectedKinds: kinds.Select(t => t.Name).ToList(),
            Candidates: payload?.Candidates,
            Label: payload?.Label,
            LibraryView: payload?.LibraryView,
            SurveilView: payload?.SurveilView,
            YesNoView: payload?.YesNoView,
            RevealView: payload?.RevealView,
            BottomCount: payload?.BottomCount,
            ChoiceView: payload?.ChoiceView,
            DamageDivisionView: payload?.DamageDivisionView,
            PlayerCandidates: payload?.PlayerCandidates,
            StackCandidates: payload?.StackCandidates,
            ScryView: payload?.ScryView,
            LegalActions: payload?.LegalActions,
            EligibleAttackerIds: payload?.EligibleAttackerIds,
            AttackerIds: payload?.AttackerIds,
            EligibleBlockerIds: payload?.EligibleBlockerIds,
            TriggerOptions: payload?.TriggerOptions,
            MinX: payload?.MinX,
            MaxX: payload?.MaxX,
            ModeOptions: payload?.ModeOptions,
            MinModes: payload?.MinModes,
            MaxModes: payload?.MaxModes,
            ChoiceOptions: payload?.ChoiceOptions,
            ManaPayment: payload?.ManaPayment,
            Notice: payload?.Notice,
            AttackOptions: payload?.AttackOptions,
            BlockOptions: payload?.BlockOptions,
            AttackerBlockRules: payload?.AttackerBlockRules,
            RequirementsToObey: payload?.RequirementsToObey,
            TargetsView: payload?.TargetsView,
            CardNameView: payload?.CardNameView);
    }

    /// <summary>
    /// #3983 — the card names a person searching for <paramref name="query"/> may
    /// choose at a "choose a card name" prompt (CR 201.3): names that start with
    /// it first, then names that contain it, at most <paramref name="limit"/>.
    /// With <paramref name="nonlandOnly"/> (the prompt's
    /// <see cref="CardNameViewDto.NonlandOnly"/>) land names are left out.
    /// </summary>
    public static IReadOnlyList<string> SearchCardNames(string? query, bool nonlandOnly = false, int limit = 50) =>
        Majik.Core.CardData.CardNameChoice.SearchNames(query, nonlandOnly, Math.Clamp(limit, 1, 500));

    private void BridgeEvent(GameEvent e)
    {
        var type = e.GetType().Name;
        // Snapshot the currently-tracked turn state for the payload builder.
        // Phase labels are already first-class (PreCombatMain / PostCombatMain)
        // since Slice 3; turn state is carried for PhaseStateChangedEvent and
        // other turn-state consumers.
        var turnState = _currentTurnState;

        // PLAN 04 — stamp the seq ONCE per engine event, BEFORE the subscriber
        // fan-out, and record it as _lastEventSeq so a subsequent GetState
        // reports this same value. Every per-player masked variant of this one
        // engine event shares this seq (they already share EventId), so the
        // portal's gap-detect on the public seq never sees a false gap across
        // seats.
        var seq = NextSeq();
        _lastEventSeq = seq;

        // Wire timestamp: stamp wall-clock UTC at the EventDto build seam, NOT
        // e.Timestamp. Since the LogicalClock change e.Timestamp is a logical
        // epoch (2000-01-01 + tick offset) used only for deterministic ordering
        // inside the engine; surfacing it on the wire made the portal render
        // "Jan 1 2000". Seq remains the load-bearing ordering field; At is the
        // human-facing wall-clock display value. Read once per engine event so
        // every per-viewer variant of this event shares the same At.
        var wireAt = DateTime.UtcNow;

        var publicDto = new EventDto(
            EventId: e.EventId,
            Type: type,
            At: wireAt,
            Payload: EventPayloadBuilder.Build(e, viewer: null, turnState: turnState, stack: _game.Services.Stack),
            Seq: seq);

        IReadOnlyDictionary<Guid, EventDto>? perPlayer = null;
        if (EventPayloadBuilder.RequiresPerViewerMasking(e))
        {
            // Build a payload per seated player. Same EventId / Type /
            // timestamp / Seq on each variant — only the inner payload differs.
            // Spectators receive the public DTO via the legacy
            // Subscribe(Action<EventDto>) channel; the bridge picks up
            // the per-player variants from the envelope and routes them
            // through PublishPerRecipient.
            perPlayer = _seats.ToDictionary(
                seat => seat.Player.Id,
                seat => new EventDto(
                    EventId: e.EventId,
                    Type: type,
                    At: wireAt,
                    Payload: EventPayloadBuilder.Build(e, seat.Player, turnState, _game.Services.Stack),
                    Seq: seq));
        }

        // CR 706 — what a recipient that is not a seated player may see.
        var spectator = perPlayer is null ? null : new EventDto(
            EventId: e.EventId,
            Type: type,
            At: wireAt,
            Payload: EventPayloadBuilder.Build(e, _spectatorViewer, turnState, _game.Services.Stack),
            Seq: seq);
        var envelope = new EventEnvelope(publicDto, perPlayer, spectator);

        // Replay suppression (PLAN 08 / Phase 29.x): the state fold + seq stamp
        // above ALWAYS run (so the rebuilt facade's GetState catches up to the
        // captured state), but during a FromSnapshot fast-forward we must NOT
        // re-broadcast the historical events to any subscriber — they already
        // happened in the original game. Skip the external fan-out only.
        if (_suppressEventFanout)
        {
            return;
        }

        foreach (var sub in _subscribers.ToList())
        {
            RunOffEngineFlow(() => sub(publicDto));
        }
        foreach (var sub in _envelopeSubscribers.ToList())
        {
            RunOffEngineFlow(() => sub(envelope));
        }
    }

    private Player? LookupPlayer(Guid playerId) =>
        _seatsById.TryGetValue(playerId, out var seat) ? seat.Player : null;

    // A command names a card by the id its sender was given (CR 708.2, 406.3):
    // a face-down object the sender may not look at, by its face-down id only.
    private ICard? LookupCard(Guid id, Player sender)
    {
        foreach (var player in Seats)
        {
            foreach (var zoneType in new[] { ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Library, ZoneType.Exile, ZoneType.Stack })
            {
                foreach (var card in player.Zones.GetZone(zoneType).GetCards())
                {
                    if (StateSnapshotter.IdFor(card, sender) == id)
                    {
                        return card;
                    }
                }
            }
        }

        return null;
    }

    // Per-match EventBus error routing. The bus already isolates handlers
    // (a throwing handler doesn't abort delivery to the rest); this just
    // makes the failure VISIBLE instead of dropping it on the floor.
    private static void HandleBusHandlerError(Exception ex, GameEvent @event)
    {
        var sink = OnEventHandlerError;
        if (sink != null)
        {
            // External callback: never let it (or work it schedules) count
            // as the engine flow.
            RunOffEngineFlow(() => sink(ex, @event));
            return;
        }

#if DEBUG
        // No sink wired (typically a unit test that didn't opt into one):
        // fail loud. Rethrow on a background thread so the exception isn't
        // swallowed by the bus's catch — surfaces as an unhandled-exception
        // / test-crash rather than a silent freeze. This deliberately
        // encodes "handler exceptions must not be invisible".
        var captured = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
        ThreadPool.QueueUserWorkItem(_ => captured.Throw());
#endif
        // RELEASE with no sink: bus continues delivery (handlers stay
        // isolated) but we have nowhere to log. Production always wires
        // OnEventHandlerError, so this no-op path is dev/test-only.
    }

    private sealed class Subscription : IDisposable
    {
        private readonly Action _dispose;
        public Subscription(Action dispose) { _dispose = dispose; }
        public void Dispose() => _dispose();
    }

    /// <summary>
    /// Unregister this facade's players from the game's agent, RNG, event
    /// bus and zone service stores. The stores belong to the game and go with
    /// it, so nothing outlives the facade either way. A game still running
    /// keeps its entries. Idempotent. Called from <c>GameRegistry.Remove</c>
    /// when a finished match is evicted.
    /// </summary>
    public void Dispose()
    {
        if (_engineRunning) return;
        using var scope = _game.EnterScope();
        foreach (var player in Seats)
        {
            AgentRegistry.Remove(player);
            Majik.Core.Random.GameRandomRegistry.Remove(player);
            Majik.Core.Events.EventBusRegistry.Remove(player);
            Majik.Core.Services.ZoneServiceRegistry.Remove(player);
        }
    }
}
