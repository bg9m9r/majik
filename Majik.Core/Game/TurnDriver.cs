using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.Game;

/// <summary>
/// Async driver for one full turn. Implements the simplified phase sequence:
///   1. Beginning: Untap → Upkeep (priority) → Draw (skip on turn 1)
///   2. Main 1 (priority)
///   3. Combat: BeginningOfCombat (priority) → DeclareAttackers (CombatFlow
///      handles attacker/blocker declaration + damage; SBA cleans up)
///   4. Main 2 (priority)
///   5. End: End step (priority) → Cleanup (discard to hand size, empty
///      mana pools, remove damage from creatures)
///
/// Triggers fired by phase transitions / damage are pumped through
/// <see cref="PriorityLoop"/> at each step.
/// </summary>
public sealed class TurnDriver
{
    private readonly IReadOnlyList<Player> _players;
    private readonly IReadOnlyDictionary<Player, IPlayerAgent> _agents;
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly ZoneService _zoneService;
    private readonly TriggerManager _triggerManager;
    private readonly StackResolver _stackResolver;
    private readonly StateBasedActions _sba;
    private readonly PriorityManager _priorityManager;
    private readonly CombatFlow _combatFlow;
    private readonly Majik.Core.Effects.ContinuousEffectsService? _continuousEffects;
    private readonly Majik.Core.Effects.ReplacementBus? _replacements;
    private readonly LandDropTracker _landDropTracker;
    // CR 506.4 — the additional-combat-phase queue. Resolved LAZILY from the
    // per-game provider (NOT captured in a field) so a card's trigger (Fear of
    // Missing Out, Aggravated Assault) that reaches
    // AdditionalCombatRegistryProvider.Current at resolution time enqueues onto
    // the SAME per-game instance the turn loop drains. The TurnDriver is
    // constructed outside the run, before Game.EnterScope installs the per-game
    // store, so a field capture would grab the stale process-wide fallback;
    // reading the AsyncLocal-backed Current per access always yields this
    // game's queue once the scope is active (and is stable within the run).
    private AdditionalCombatQueue _additionalCombats
        => AdditionalCombatRegistryProvider.Current;
    private StepStateType _currentPhase;
    // True from SetPhase until that step or phase ends (EndStep).
    private bool _stepInProgress;
    private int _currentTurnNumber;
    // The running turn's token, for the one prompt raised from synchronous code.
    private CancellationToken _turnCancellation;

    // CR 505 — the phase value itself distinguishes PreCombatMain from
    // PostCombatMain (Slice 3), so phase/step labels are unambiguous. We
    // still track the outer turn-level state (CR 500.1 turn structure) here
    // and publish a PhaseStateChangedEvent at each turn-state boundary for
    // PhaseStateChangedEvent consumers (GameFacade._currentTurnState).
    // Starts null; the first SetTurnState at turn start populates it.
    private PhaseStateType? _currentTurnState;

    /// <summary>
    /// Per-turn event tally — creatures died, permanents left, cards drawn.
    /// Reset at the start of each turn; consulted by revolt / connive / draw-watchers.
    /// </summary>
    public TurnState TurnState { get; }

    /// <summary>
    /// The game-level day/night designation (CR 730, "Day and Night").
    /// Starts at <see cref="DayNightDesignation.Neither"/>; the untap-step
    /// check (CR 502.2 / 730.2) is applied at the start of each turn from
    /// the previous turn's active player's spell count. Daybound/nightbound
    /// permanents (CR 702.145) and "becomes day/night" effects drive it day
    /// or night.
    /// </summary>
    public DayNightState DayNight { get; } = new();

    // CR 502.2 / 730.2 — the untap-step day/night check inspects the
    // PREVIOUS turn's active player and how many spells they cast THAT turn.
    // TurnState.Reset() (run at the top of each RunTurnAsync) wipes the
    // per-turn spell tally, so we snapshot the just-ended turn's active
    // player + their cast count here before the reset and feed it into the
    // check during this turn's untap step. Null before the first turn ends.
    private Player? _previousTurnActivePlayer;
    private int _previousTurnActivePlayerSpellsCast;

    /// <summary>Effects that grant the current turn an additional combat
    /// phase (Aggravated Assault, Combat Celebrant, Relentless Assault)
    /// enqueue here. The turn loop re-runs the combat sequence as long
    /// as the queue is non-empty.</summary>
    public AdditionalCombatQueue AdditionalCombats => _additionalCombats;

    private readonly Majik.Core.Events.IEventBus? _eventBus;
    private readonly Func<ICard, Player, Majik.Core.Stack.Stack?, Majik.Core.Game.SpellDefinition?>? _spellDefResolver;
    // Slice 5a — server-side auto-pass plumbing forwarded into every
    // per-round PriorityLoop. Null = pre-Slice-5a behaviour (always
    // prompt). Wired by GameFacade.StartFullGameAsync.
    private readonly Func<Player, IAutoPassPrefsView?>? _autoPassPrefsProvider;
    private readonly Func<GameContext, bool>? _isPassOnlyDeadWindow;
    private readonly Func<DateTime>? _clock;

    // CR 720 — registry of "control another player" grants (Mindslaver,
    // Emrakul, the Promised End). At turn-start the driver consumes any
    // grant pending for the active player so every agent lookup for that
    // player (priority, targets, combat, mana) routes to the controller's
    // agent for the duration of the turn; at turn-end the grant is cleared.
    // Null in legacy / unit harnesses that don't wire control — control is
    // then simply never active.
    private readonly Majik.Core.Players.ControlPlayerRegistry? _controlRegistry;

    /// <summary>The rules of the game's start (<see cref="Game.Start"/>).</summary>
    private readonly StartRules _startRules;

    public TurnDriver(
        IReadOnlyList<Player> players,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        Majik.Core.Stack.Stack stack,
        ZoneService zoneService,
        TriggerManager triggerManager,
        StackResolver stackResolver,
        StateBasedActions stateBasedActions,
        PriorityManager priorityManager,
        CombatFlow combatFlow,
        Majik.Core.Effects.ContinuousEffectsService? continuousEffects = null,
        LandDropTracker? landDropTracker = null,
        Majik.Core.Events.IEventBus? eventBus = null,
        Func<ICard, Player, Majik.Core.Stack.Stack?, Majik.Core.Game.SpellDefinition?>? spellDefinitionResolver = null,
        Majik.Core.Effects.ReplacementBus? replacements = null,
        Func<Player, IAutoPassPrefsView?>? autoPassPrefsProvider = null,
        Func<GameContext, bool>? isPassOnlyDeadWindow = null,
        Func<DateTime>? clock = null,
        Majik.Core.Players.ControlPlayerRegistry? controlRegistry = null,
        TurnState? turnState = null,
        StartRules? startRules = null)
    {
        TurnState = turnState ?? new TurnState();
        // The game's own (Game.Start); a driver over services assembled by
        // hand has no game, so the rules follow its player list.
        _startRules = startRules ?? StartRules.For(players.Count);
        _controlRegistry = controlRegistry;
        _autoPassPrefsProvider = autoPassPrefsProvider;
        _isPassOnlyDeadWindow = isPassOnlyDeadWindow;
        _clock = clock;
        _continuousEffects = continuousEffects;
        // CR 514.2 / CR 615 — the game's replacement bus: the one supplied, or
        // else the one every zone move consults. A live game passes it
        // (GameDriver); a unit harness without one falls back to the zone
        // service's, so the driver never holds a second, disconnected bus.
        _replacements = replacements ?? zoneService?.Replacements;
        // CR 616.1 — a simulated copy has its own bus, so its choices reach
        // only its own agents.
        if (_replacements is not null)
        {
            _replacements.OrderChooser = ChooseReplacementOrder;
            _replacements.AskNow = WaitFor;
        }
        // CR 305.2 — PriorityLoop requires a non-null LandDropTracker. Callers
        // that don't supply one get a fresh per-driver instance; the rule is
        // enforced uniformly regardless.
        _landDropTracker = landDropTracker ?? new LandDropTracker();
        _eventBus = eventBus;
        _spellDefResolver = spellDefinitionResolver;
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _zoneService = zoneService ?? throw new ArgumentNullException(nameof(zoneService));
        _triggerManager = triggerManager ?? throw new ArgumentNullException(nameof(triggerManager));
        _stackResolver = stackResolver ?? throw new ArgumentNullException(nameof(stackResolver));
        _sba = stateBasedActions ?? throw new ArgumentNullException(nameof(stateBasedActions));
        _priorityManager = priorityManager ?? throw new ArgumentNullException(nameof(priorityManager));
        _combatFlow = combatFlow ?? throw new ArgumentNullException(nameof(combatFlow));
        // CR 511.3 — creatures stay in combat through the end of combat step.
        _combatFlow.TurnEndsCombat = true;

        // Subscribe to zone-move and draw events to keep TurnState current.
        _eventBus?.Subscribe<CardMovedEvent>(OnCardMoved);
        _eventBus?.Subscribe<CardDrawnEvent>(OnCardDrawn);
        _eventBus?.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(OnSpellCast);
        _eventBus?.Subscribe<CardCycledEvent>(OnCardCycled);
        _eventBus?.Subscribe<Majik.Core.Domain.DomainEvents.AttackersDeclaredEvent>(OnAttackersDeclared);
    }

    // CR 616.1 — counters are put from synchronous code (effects, costs,
    // damage), so the engine's thread waits for the answer.
    private int ChooseReplacementOrder(Player affected, IReadOnlyList<string> orders) =>
        _agents.TryGetValue(affected, out var agent)
            ? WaitFor(ct => agent.ChooseReplacementOrderAsync(
                new GameContext(affected, _players, _activePlayerForStepEvents ?? affected,
                    _currentTurnNumber, _currentPhase, _stack),
                orders, ct))
            : 0;

    // The one place the engine's thread waits for a player: a replacement
    // effect applied by synchronous code (a move, counters, damage) that has a
    // question the game may not answer itself (CR 616.1, 903.9b). It goes when
    // those callers are asynchronous.
    private T WaitFor<T>(Func<CancellationToken, Task<T>> question) =>
        question(_turnCancellation).GetAwaiter().GetResult();

    // -----------------------------------------------------------------
    // TurnState event handlers
    // -----------------------------------------------------------------

    private void OnCardMoved(CardMovedEvent e)
    {
        // CR 701.16a — Hand → Graveyard moves are discards. Track the
        // discarder (= moved card's owner) for "for each card you've
        // discarded this turn" reducers (Hollow One). Counts every
        // hand → graveyard move regardless of source — player discard,
        // opponent-forced discard, "discard a card" cost payments all
        // qualify per CR 701.16a. Spells leaving the hand to the stack
        // do NOT match this branch (they move Hand → Stack), so casting
        // Hollow One itself does not pre-bump its own reducer.
        if (e.FromZone == ZoneType.Hand && e.ToZone == ZoneType.Graveyard)
        {
            TurnState.RecordCardDiscarded(e.ArrivedCard.Owner);
        }

        // Track lands entering under a player's control this turn (CR 702.142
        // landfall + landfall-conditional spells like Searing Blaze). This
        // fires off the same CardMovedEvent funnel as the leavers below; the
        // entering branch must run BEFORE the early-return for non-leavers.
        if (e.ToZone == ZoneType.Battlefield && CurrentTypes.HasType(e.ArrivedCard, CardType.Land))
        {
            TurnState.RecordLandEnteredBattlefield(e.ArrivedCard.Controller);
        }

        // Per-permanent ETB-this-turn ledger (CR 700.6 — read by
        // Force of Despair's "creatures that entered the battlefield this
        // turn" filter at resolution).
        if (e.ToZone == ZoneType.Battlefield && e.ArrivedCard is Majik.Core.Cards.Permanent permanent)
        {
            TurnState.RecordPermanentEnteredBattlefield(permanent);
        }

        // Only track permanents leaving the battlefield (Rule 702.104).
        if (e.FromZone != ZoneType.Battlefield) return;

        var formerController = e.DepartedCard.Controller;

        TurnState.RecordPermanentLeftBattlefield(formerController);

        // Per-card "moved to graveyard from battlefield this turn" ledger
        // (CR 121 — read by Faith's Reward at resolution). Only the
        // Battlefield → Graveyard transition qualifies (Faith's Reward's
        // printed wording is precise; exile / hand / library don't count).
        if (e.ToZone == ZoneType.Graveyard)
        {
            TurnState.RecordPermanentMovedToGraveyard(formerController, e.ArrivedCard);
        }

        // A creature dying = it had the Creature type while on the battlefield
        // and the move destination is anywhere it ceases to be a permanent
        // (typically Graveyard, Exile, hand, library — all qualify as "died"
        // from a tracking standpoint; Rule 700.4 defines "dies" as battlefield → graveyard,
        // but revolt and connive count any permanent leaving, so we record
        // both. The creature-death counter is additionally incremented here
        // only for cards that have the Creature type at the time they leave).
        if (e.LkiHasType(CardType.Creature))
        {
            TurnState.RecordCreatureDied(formerController);
        }
    }

    private void OnCardDrawn(CardDrawnEvent e)
    {
        // CR 702.94b — Miracle. Detect "the first card you drew this turn"
        // BEFORE recording this draw: at this instant the per-turn tally has
        // not yet counted the card now being drawn, so a tally of 0 means this
        // IS the first card. When that first card carries a printed miracle
        // cost (stamped at construction), open its one-shot miracle window so
        // its controller may cast it from hand for the miracle cost via
        // MiracleAlternativeCost (surfaced to the bot by MiracleAltCostProbe).
        // The window is cleared by the cast (OnResolved) or, if unused, at
        // end-of-turn cleanup. This is the engine's reveal-on-draw hook — a
        // full CardRevealedEvent is a separate deferral, so we stamp the grant
        // without publishing a reveal event.
        if (TurnState.CardsDrawnByPlayer(e.Player) == 0
            && e.Card is Card concrete
            && concrete.MiracleCost is { } miracleCost)
        {
            concrete.GrantRuntimeMiracle(miracleCost);
        }

        TurnState.RecordCardDrawn(e.Player);
    }

    private void OnCardCycled(CardCycledEvent e)
    {
        // CR 702.32 — record a cycle for the cycling player. Read by Hollow
        // One's self-cost-reduction reducer ("for each card you've cycled
        // or discarded this turn"). Note: the cycled card also moves
        // Hand → Graveyard which OnCardMoved counts as a discard — Hollow
        // One's reducer reads cycles + discards as DISTINCT counters per
        // the printed oracle text ("cycled OR discarded"), so the same
        // act of cycling contributes to BOTH tallies. Real card matches
        // (see Hollow One rulings — cycling counts as both a cycle and a
        // discard for cards that reference either).
        TurnState.RecordCardCycled(e.Player);
    }

    private void OnAttackersDeclared(Majik.Core.Domain.DomainEvents.AttackersDeclaredEvent e)
    {
        // CR 508.1 — tally the declared attacking creatures for the turn. Read
        // by dynamic-X "number of attacking creatures" effects (Raffine,
        // Scheming Seer's connive X). Mirrors how CreaturesDiedThisTurn is fed
        // off CardMovedEvent — event-driven, not polled.
        TurnState.RecordAttackersDeclared(e.Combat.Attacks.Count);
    }

    private void OnSpellCast(Majik.Core.Domain.DomainEvents.SpellCastEvent e)
    {
        // CR 105 — record the colours of every spell cast this turn so
        // "opponent has cast a [colour] spell this turn" predicates (Veil
        // of Summer) can read them at resolution.
        if (e.Spell?.Controller is { } caster && e.Spell.Card is { } card)
        {
            // CR 205.3 / 302.1 — a noncreature spell is any spell whose card is
            // not a creature spell. Feeds the per-player noncreature tally read
            // by Magebane Lizard.
            var isNoncreature = !CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Creature);
            var isInstantOrSorcery =
                Majik.Core.Cards.CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Instant)
                || Majik.Core.Cards.CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Sorcery);
            TurnState.RecordSpellCast(
                caster, Majik.Core.Cards.CardColors.GetColors(card), isNoncreature, isInstantOrSorcery);
        }
    }

    // -----------------------------------------------------------------
    // Resume-point enum — coarse phases a sim can resume at.
    // Used by RunTurnFromPhaseAsync to decide which helpers to call.
    // -----------------------------------------------------------------

    private enum ResumePoint { PreCombatMain, Combat, PostCombatMain, Ending }

    /// <summary>
    /// Maps a <see cref="PhaseStateType"/> to the coarse <see cref="ResumePoint"/>
    /// at which <see cref="RunTurnFromPhaseAsync"/> should re-enter.
    /// Beginning-phase inputs (<see cref="PhaseStateType.TurnBeginning"/>) map to
    /// <see cref="ResumePoint.PreCombatMain"/> because the beginning phase is
    /// always skipped on resume (untap/upkeep/draw and turn-tracker resets are
    /// the caller's responsibility in a cloned mid-game position).
    /// </summary>
    private static ResumePoint NormalizeResumePhase(PhaseStateType phase) => phase switch
    {
        PhaseStateType.TurnBeginning  => ResumePoint.PreCombatMain,
        PhaseStateType.PreCombatMain  => ResumePoint.PreCombatMain,
        PhaseStateType.Combat         => ResumePoint.Combat,
        PhaseStateType.PostCombatMain => ResumePoint.PostCombatMain,
        PhaseStateType.TurnEnding     => ResumePoint.Ending,
        _                             => ResumePoint.PreCombatMain,
    };

    public async Task RunTurnAsync(Player activePlayer, int turnNumber, CancellationToken ct = default)
    {
        if (activePlayer == null) throw new ArgumentNullException(nameof(activePlayer));

        _currentTurnNumber = turnNumber;
        _turnCancellation = ct;
        _activePlayerForStepEvents = activePlayer;
        if (activePlayer.Game is { } game) game.TurnNumber = turnNumber;

        // CR 720.1 — if another player was granted control of this turn's
        // player (Mindslaver / Emrakul), promote that pending grant to
        // active control now, before any decision is solicited. While
        // active, every `_agents[activePlayer]` lookup (the ControlAware
        // agent map wired by GameDriver) routes to the controller's agent,
        // so the controller makes all of this player's plays (CR 720.2/720.3
        // — only decisions move; the active player's cards, hand, life, and
        // library stay theirs and their permanents still untap below).
        // Consumed here = a grant lasts exactly one turn (CR 720.1 — "that
        // player's next turn").
        _controlRegistry?.ConsumeControlFor(activePlayer, out _);

        // #4415 — this turn's spell counts start at zero and "during your turn"
        // casting restrictions know whose turn it is.
        Majik.Core.Rules.CastingRestrictions.BeginTurn(activePlayer);

        // CR 608.2h — last known information of earlier turns that nothing
        // refers to any more.
        activePlayer.Game?.ForgetUnreferencedObjects();

        _eventBus?.Publish(new Majik.Core.Events.TurnStartedEvent(activePlayer, turnNumber));

        // CR 305.2 — land drops reset at turn start.
        _landDropTracker.ResetTurn();

        // CR 119.3 — per-player life-loss counters reset at turn start.
        // Consulted by Spectacle alt-cost, Revolt, "if you lost life this
        // turn" triggers, etc. Reset before TurnState.Reset to keep
        // turn-start zeroing of all per-turn trackers in one block.
        foreach (var p in _players)
        {
            p.ResetTurnTrackers();
        }

        // CR 502.2 / 730.2 — snapshot the JUST-ENDED turn's active player and
        // their spell count BEFORE TurnState.Reset() wipes the tally. The
        // untap-step day/night check (below) reads this snapshot; it inspects
        // the previous turn's active player, not the player whose turn is now
        // beginning.
        _previousTurnActivePlayerSpellsCast = _previousTurnActivePlayer != null
            ? TurnState.SpellsCastByPlayer(_previousTurnActivePlayer)
            : 0;

        // Reset per-turn event tally (revolt, connive X, draw watchers).
        TurnState.Reset();

        // CR 500.1 — fresh turn restarts the turn-state sequence. Clear the
        // tracked state so the TurnBeginning transition below always fires,
        // even though the previous turn ended in TurnEnding.
        _currentTurnState = null;

        var defender = DefenderFor(activePlayer);

        // CR 104.1 / 104.2a — the game ends IMMEDIATELY when at most one
        // player remains. Each phase block can end the game (lethal burn in
        // a main phase, combat damage, an upkeep trigger), so re-check
        // between blocks and abandon the rest of the turn instead of
        // marching a finished game through more phases (where step actions /
        // stale stack objects would resolve into a player who has left the
        // game, CR 800.4a).
        await RunBeginningPhaseAsync(activePlayer, turnNumber, ct);
        if (GameIsOver()) return;
        await RunPreCombatMainAsync(activePlayer, ct);
        if (GameIsOver()) return;
        await RunCombatPhaseAsync(activePlayer, defender, ct);
        if (GameIsOver()) return;
        await RunPostCombatMainAsync(activePlayer, ct);
        if (GameIsOver()) return;
        await RunEndingPhaseAsync(activePlayer, ct);
    }

    /// <summary>
    /// Sim-only: resume this turn at <paramref name="resumePhase"/>, skipping the
    /// beginning-phase init and any earlier phases, then run to end of turn exactly
    /// as RunTurnAsync would. Used by the bot search simulator to re-enter a cloned
    /// mid-game position. NOTE: does not run untap/upkeep/draw or reset turn trackers.
    /// </summary>
    internal async Task RunTurnFromPhaseAsync(Player activePlayer, int turnNumber, PhaseStateType resumePhase, CancellationToken ct = default, bool attackersDeclared = false)
    {
        _currentTurnNumber = turnNumber;
        _turnCancellation = ct;
        _activePlayerForStepEvents = activePlayer;
        if (activePlayer.Game is { } game) game.TurnNumber = turnNumber;
        Majik.Core.Rules.CastingRestrictions.SetActivePlayer(activePlayer);
        var defender = DefenderFor(activePlayer);

        var resume = NormalizeResumePhase(resumePhase);
        // A copy has its source game's combat (Game.Combat). It goes on with
        // it only when it resumes past the declaration; resumed anywhere else
        // it runs its combat phases from their beginning, with no creature
        // attacking until one is declared (CR 506.1, 508.1).
        if (!(attackersDeclared && resume == ResumePoint.Combat)) activePlayer.Game?.EndCombat();
        // CR 104.1 / 104.2a — same between-phase game-over halt as
        // RunTurnAsync (this is the bot-search resume path; a cloned position
        // can end mid-turn too).
        if (resume <= ResumePoint.PreCombatMain) await RunPreCombatMainAsync(activePlayer, ct);
        if (GameIsOver()) return;
        if (resume <= ResumePoint.Combat)
        {
            if (attackersDeclared && resume == ResumePoint.Combat)
                await RunCombatPhaseFromBlocksAsync(activePlayer, defender, ct);
            else
                await RunCombatPhaseAsync(activePlayer, defender, ct);
        }
        if (GameIsOver()) return;
        if (resume <= ResumePoint.PostCombatMain) await RunPostCombatMainAsync(activePlayer, ct);
        if (GameIsOver()) return;
        await RunEndingPhaseAsync(activePlayer, ct);
    }

    /// <summary>
    /// CR 104.1 / 104.2a — true when at most one player is still in the game.
    /// Mirrors <see cref="PriorityLoop"/>'s in-round halt and
    /// <c>GameDriver.TryFinalizeOnSurvivorCount</c>'s survivor-count rule so
    /// the turn stops advancing the moment the game has a winner.
    /// </summary>
    private bool GameIsOver() => _players.Count(p => !p.HasLost) <= 1;

    /// <summary>The player combat asks for blocks: the first other player
    /// still in the game (CR 800.4a), or the first other player when the game
    /// is over anyway.</summary>
    private Player DefenderFor(Player activePlayer) =>
        _players.FirstOrDefault(p => !ReferenceEquals(p, activePlayer) && !p.HasLost)
        ?? _players.First(p => !ReferenceEquals(p, activePlayer));

    /// <summary>
    /// CR 800.4k — the turn of <paramref name="player"/>, who has left the
    /// game, does not begin. CR 800.4m — what lasts "until your next turn" for
    /// them lasts until this moment, when that turn would have begun.
    /// </summary>
    internal void TurnOfAPlayerWhoLeftWouldBegin(Player player, int turnNumber)
    {
        _continuousEffects?.ExpireAtControllersNextUntap(player, turnNumber);
        // CR 720.1 — nor is that turn controlled by anyone.
        _controlRegistry?.PlayerLeft(player);
    }

    // -----------------------------------------------------------------
    // Phase-block helpers — ONE source of truth per phase block.
    // Called by both RunTurnAsync and RunTurnFromPhaseAsync.
    // -----------------------------------------------------------------

    /// <summary>
    /// Beginning phase (CR 501-504): Untap → Upkeep → Draw.
    /// Preserves: day/night transition, untap step restrictions, draw skip.
    /// </summary>
    private async Task RunBeginningPhaseAsync(Player activePlayer, int turnNumber, CancellationToken ct)
    {
        // Beginning phase (CR 501-504: Untap, Upkeep, Draw).
        SetTurnState(PhaseStateType.TurnBeginning);
        SetPhase(StepStateType.Untap);

        // CR 502.2 / 730.2 — the second turn-based action of the untap step:
        // the day/night check. If it's day and the previous turn's active
        // player cast no spells, it becomes night; if it's night and they
        // cast two or more, it becomes day; if it's neither, no check. Runs
        // before untap proper (order among untap turn-based actions is
        // immaterial — none interact). On the very first turn there is no
        // previous active player, so the snapshot is 0 and the game (still
        // "neither" until a daybound permanent/effect cares) is unaffected.
        CheckDayNightUntapTransition();

        UntapStep(activePlayer);

        // CR 514.2 — "until your next turn" continuous effects whose controller
        // is the active player end now that this player's turn has begun. The
        // sweep skips effects created on THIS turn number (their controller's
        // untap already elapsed when they were registered), so an effect made
        // during the controller's own turn correctly persists across the
        // intervening opponent turn(s) and drops only at the controller's NEXT
        // untap. (Differs from the end-of-turn sweep, which would drop them a
        // full turn early.)
        _continuousEffects?.ExpireAtControllersNextUntap(activePlayer, turnNumber);

        SetPhase(StepStateType.Upkeep);
        await RemoveSuspendTimeCountersAsync(activePlayer, ct);
        await PriorityRound(activePlayer, ct);

        // CR 104.1 / 104.2a — an upkeep trigger can end the game (The One
        // Ring burdens, Eidolon damage on a 1-life player). Don't draw / run
        // the draw step for a finished game.
        if (GameIsOver()) return;

        SetPhase(StepStateType.Draw);
        // CR 103.8a — in a two-player game the player who plays first skips
        // the draw step of their first turn, which is turn 1. CR 103.8c — in
        // a multiplayer game nobody does. Which applies is the game's start
        // rules, not a player count taken here.
        var skippedAtStart = turnNumber == 1 && _startRules.StartingPlayerSkipsFirstDraw;
        // CR 117.5 / 614.12 — "Skip your draw step" replacement effects
        // (Necropotence, Yawgmoth's Bargain, etc.) are consulted via
        // SkipDrawRegistry.
        // CR 800.4j — a turn whose player has left the game goes on with no
        // active player: there is nobody to draw.
        if (!skippedAtStart && !activePlayer.HasLost && !SkipDrawRegistry.ShouldSkipDraw(activePlayer))
        {
            await DrawStepDrawAsync(activePlayer, ct);
        }
        await PriorityRound(activePlayer, ct);
    }

    /// <summary>
    /// Pre-combat main phase (CR 505).
    /// Preserves: Saga lore-counter tick, SetTurnState, SetPhase, PriorityRound.
    /// </summary>
    private async Task RunPreCombatMainAsync(Player activePlayer, CancellationToken ct)
    {
        // Main 1 (CR 505 — precombat main phase).
        SetTurnState(PhaseStateType.PreCombatMain);
        SetPhase(StepStateType.PreCombatMain);
        // CR 714.2 — Saga lore-counter tick fires at the precombat main.
        await AdvanceSagasAsync(activePlayer).ConfigureAwait(false);
        await PriorityRound(activePlayer, ct);
    }

    /// <summary>
    /// The turn's combat phase (CR 506-511) and every additional combat phase
    /// granted during it.
    /// </summary>
    private async Task RunCombatPhaseAsync(Player activePlayer, Player defender, CancellationToken ct)
    {
        await RunOneCombatPhaseAsync(activePlayer, defender, ct);
        // CR 104.1 / 104.2a — combat is the most common game-ender;
        // GameDriver finalizes the result from the survivor count.
        if (GameIsOver()) return;

        // CR 506.4 / CR 505.1b — additional combat phases drain the queue.
        // Each grant is a full combat phase; grants created by "additional
        // combat phase followed by an additional main phase" effects
        // (Relentless Assault, World at War) ALSO insert an extra postcombat
        // main phase before the next grant / the turn's real postcombat main.
        // Combat-only grants (Combat Celebrant, Fear of Missing Out) do not.
        while (_additionalCombats.TryConsume(out var followedByMainPhase))
        {
            await RunOneCombatPhaseAsync(activePlayer, defender, ct);
            if (GameIsOver()) return;

            if (followedByMainPhase)
            {
                // CR 505.1b — the additional main phase. A main phase (it has
                // no defined steps) where the active player gets priority
                // (CR 505.4). It's a postcombat main (it follows a combat
                // phase) so it carries the PostCombatMain turn-state label.
                SetTurnState(PhaseStateType.PostCombatMain);
                SetPhase(StepStateType.PostCombatMain);
                await PriorityRound(activePlayer, ct);
                if (GameIsOver()) return;
            }
        }
        // Per-turn reset so the queue doesn't bleed into the next turn.
        _additionalCombats.Reset();
    }

    /// <summary>
    /// One combat phase (CR 506.1): beginning of combat, declare attackers,
    /// (declare blockers, combat damage,) end of combat. Stops where the game
    /// ends (CR 104.1).
    /// </summary>
    private async Task RunOneCombatPhaseAsync(Player activePlayer, Player defender, CancellationToken ct)
    {
        // CR 800.4a — the defender named as the turn began may have left the game.
        if (defender.HasLost) defender = DefenderFor(activePlayer);
        SetTurnState(PhaseStateType.Combat);
        // CR 508.1 — reset the per-combat attacker tally so current-combat X
        // effects (Raffine, Scheming Seer) count THIS combat's attackers, not
        // the turn sum (matters on extra-combat turns).
        TurnState.BeginCombat();
        SetPhase(StepStateType.BeginningOfCombat);
        await PriorityRound(activePlayer, ct);

        // A beginning-of-combat window can end the game (instant-speed burn).
        if (GameIsOver()) return;

        SetPhase(StepStateType.DeclareAttackers);
        await RunCombat(activePlayer, defender, ct);
        if (GameIsOver()) return;

        // CR 511 — every combat phase has its own end of combat step, so "at"
        // and "until end of combat" happen in the combat that made them, with
        // an additional one still to come.
        await RunEndOfCombatStepAsync(activePlayer, ct);
    }

    /// <summary>
    /// CR 511.1-2 — the end of combat step. "At end of combat" abilities
    /// (#4431: "exile that token at end of combat") trigger as it begins and go
    /// on the stack here. With nothing waiting, no priority round is run.
    /// </summary>
    private async Task RunEndOfCombatStepAsync(Player activePlayer, CancellationToken ct)
    {
        SetPhase(StepStateType.EndOfCombat);
        if (_triggerManager.PendingCount > 0 && !GameIsOver()) await PriorityRound(activePlayer, ct);
        // CR 511.3 — as the step ends, every creature is removed from combat.
        if (activePlayer.Game is { } game) Majik.Core.Combat.CombatFlow.EndCombat(game, _eventBus);
    }

    /// <summary>
    /// Sim-only (root block search): enter combat PAST the declaration, in the
    /// combat this copy has from its source game (<see cref="Game.Combat"/>).
    /// The declaration half already ran LIVE before the copy was made
    /// (attackers tapped, CR 508.1f triggers fired, the declare-attackers
    /// priority round completed, the declare blockers step entered), so this
    /// method must not re-publish those step events or re-run that half — it
    /// assigns the backing phase fields directly instead of
    /// <see cref="SetTurnState"/>/<see cref="SetPhase"/> (which publish), then
    /// runs <see cref="CombatFlow.RunCombatFromBlocksAsync"/> with the same
    /// priority and step callbacks <see cref="RunCombat"/> uses.
    /// No additional-combat drain: extra-combat grants belong to the live
    /// game's queue, not the resumed clone.
    /// </summary>
    private async Task RunCombatPhaseFromBlocksAsync(
        Player activePlayer, Player defender, CancellationToken ct)
    {
        // SetTurnState/SetPhase field writes WITHOUT their event publications:
        // the live game already emitted PhaseStateChangedEvent(Combat) and the
        // StepStartedEvents up to declare blockers (CR 509.1) before the clone.
        _currentTurnState = PhaseStateType.Combat;
        _currentPhase = StepStateType.DeclareBlockers;
        _stepInProgress = true;

        // No creature is attacking in the copy: there is no combat to resume.
        if (activePlayer.Game?.Combat is not { } combat || combat.AttackingCreatures().Count == 0) return;

        var ctx = new GameContext(
            activePlayer, _players, activePlayer, _currentTurnNumber, _currentPhase, _stack) { RefusesUnimplementedCards = true };

        await _combatFlow.RunCombatFromBlocksAsync(
            activePlayer, defender, _agents[defender], ctx, ct,
            // CR 509.4 — same in-step priority machinery RunCombat supplies.
            grantStepPriority: (_, roundCt) => PriorityRound(activePlayer, roundCt),
            attackerAgent: _agents[activePlayer],
            enterStep: EnterStep);

        if (GameIsOver()) return;

        // Priority round after combat damage (CR 510.4 — mirrors RunCombat).
        await PriorityRound(activePlayer, ct);
        if (GameIsOver()) return;

        // CR 511 — end of combat step (mirrors RunOneCombatPhaseAsync's tail).
        await RunEndOfCombatStepAsync(activePlayer, ct);
    }

    /// <summary>
    /// Post-combat main phase (CR 505).
    /// </summary>
    private async Task RunPostCombatMainAsync(Player activePlayer, CancellationToken ct)
    {
        // Main 2 (CR 505 — postcombat main phase).
        SetTurnState(PhaseStateType.PostCombatMain);
        SetPhase(StepStateType.PostCombatMain);
        await PriorityRound(activePlayer, ct);
    }

    /// <summary>
    /// Ending phase (CR 512-514): End step → Cleanup.
    /// Also records _previousTurnActivePlayer and clears active control grant.
    /// </summary>
    private async Task RunEndingPhaseAsync(Player activePlayer, CancellationToken ct)
    {
        // End phase (CR 512-514: End step, Cleanup).
        SetTurnState(PhaseStateType.TurnEnding);
        SetPhase(StepStateType.End);
        await PriorityRound(activePlayer, ct);

        await RunCleanupStepsAsync(activePlayer, ct);
        EndStep(); // the turn's last step ends with the turn

        // CR 502.2 / 730.2 — remember this turn's active player so the NEXT
        // turn's untap-step day/night check can read how many spells they
        // cast. Recorded after the turn's body so their full spell count is
        // captured (the snapshot read happens at the top of the next
        // RunTurnAsync, before TurnState.Reset()).
        _previousTurnActivePlayer = activePlayer;

        // CR 720.1 — control lasts only for "that player's next turn". Now
        // that the turn is over, drop the active control so the following
        // turn's player makes their own decisions again. No-op when no
        // control was active this turn.
        _controlRegistry?.ClearActiveControl();
    }

    /// <summary>
    /// CR 502.2 / CR 730.2 — the untap-step day/night check. If it's day and
    /// the previous turn's active player cast no spells, it becomes night; if
    /// it's night and they cast two or more, it becomes day; if it's neither,
    /// no check happens (CR 730.2c). Publishes a
    /// <see cref="Majik.Core.Events.DayNightChangedEvent"/> when the
    /// designation actually changes so daybound/nightbound transform logic
    /// (CR 702.145) and clients can react.
    /// </summary>
    private void CheckDayNightUntapTransition()
    {
        // CR 730.2 — the check inspects the PREVIOUS turn. On the very first
        // turn of the game there is no previous turn, so the check doesn't
        // happen (it can't flip day→night off a phantom zero-spell turn).
        if (_previousTurnActivePlayer == null) return;

        var changed = DayNight.CheckUntapTransition(_previousTurnActivePlayerSpellsCast);
        if (changed)
        {
            // CR 702.145c / 702.145f — transform daybound/nightbound
            // permanents to reflect the new designation BEFORE announcing
            // the change, so DayNightChangedEvent subscribers observe the
            // already-transformed faces.
            ApplyDayboundNightboundTransforms();
            _eventBus?.Publish(new Majik.Core.Events.DayNightChangedEvent(DayNight.Designation));
        }
    }

    /// <summary>
    /// CR 702.145c / 702.145f — flip every daybound/nightbound permanent on
    /// every player's battlefield to match the current day/night designation
    /// (front-face daybound → back when night; back-face nightbound → front
    /// when day). Driven by the live <see cref="DayNightState"/>.
    /// </summary>
    private void ApplyDayboundNightboundTransforms()
    {
        foreach (var p in _players)
        {
            var permanents = p.Zones.Battlefield.GetCards().OfType<Card>().ToList();
            Majik.Core.Keywords.DayboundNightbound.OnDayNightChanged(permanents, DayNight.Designation);
        }
    }

    private Player? _activePlayerForStepEvents;

    private void SetPhase(StepStateType phase)
    {
        EndStep();
        _currentPhase = phase;
        _stepInProgress = true;
        // CR 500 — emit StepStartedEvent so binders for "at the beginning
        // of your upkeep / end step / draw step" triggers can fire.
        if (_activePlayerForStepEvents != null)
        {
            _eventBus?.Publish(new Majik.Core.Events.StepStartedEvent(phase, _activePlayerForStepEvents));
        }
    }

    /// <summary>
    /// CR 500.4, 106.4 — the step or phase in progress ends: unused mana empties
    /// from every pool, except mana that lasts longer
    /// (<see cref="Majik.Core.Mana.ManaDuration"/>). The one place the turn
    /// structure empties pools: every step and every main phase is entered
    /// through <see cref="SetPhase"/>, which ends the one before.
    /// </summary>
    private void EndStep()
    {
        if (!_stepInProgress) return;
        _stepInProgress = false;

        var ending = _currentPhase switch
        {
            // The combat phase ends with it (CR 511.2).
            StepStateType.EndOfCombat => Majik.Core.Mana.ManaDuration.Combat,
            // "Until end of turn" has ended (CR 514.2).
            StepStateType.Cleanup => Majik.Core.Mana.ManaDuration.Turn,
            _ => Majik.Core.Mana.ManaDuration.Step,
        };
        foreach (var p in _players)
        {
            p.EmptyManaPool(ending);
        }
    }

    /// <summary>Enter a step combat reaches, unless already in it (SetPhase
    /// re-emits StepStartedEvent).</summary>
    private void EnterStep(StepStateType step)
    {
        if (_currentPhase != step)
        {
            SetPhase(step);
        }
    }

    /// <summary>
    /// CR 500.1 — advance the outer turn-level state and publish a
    /// <see cref="Majik.Core.Events.PhaseStateChangedEvent"/> so downstream
    /// wire code can recover which main phase we're in (CR 505). This is
    /// the only place the live turn flow surfaces the turn-state; there is
    /// no separate turn-level state machine in the production match path.
    /// No-op when the state hasn't actually
    /// changed, so repeated entries (e.g. extra combat phases re-entering
    /// Combat) don't emit redundant events.
    /// </summary>
    private void SetTurnState(PhaseStateType turnState)
    {
        if (_currentTurnState == turnState) return;
        var previous = _currentTurnState;
        _currentTurnState = turnState;
        _eventBus?.Publish(new Majik.Core.Events.PhaseStateChangedEvent(previous, turnState));
    }

    private void UntapStep(Player active)
    {
        var permanents = active.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();

        // CR 502.1 — first pass: collect tapped permanents not already
        // gated by ShouldSkipUntap (Mana Vault self-skip, Choke symmetric
        // subtype filter, Stasis-style global skip). These are the
        // "candidates" the count caps then thin further.
        var candidates = new List<Permanent>();
        foreach (var card in permanents)
        {
            if (!card.IsTapped) continue;
            if (Majik.Core.Effects.UntapStepRestrictions.ShouldSkipUntap(card, active)) continue;
            candidates.Add(card);
        }

        // CR 502.1 — second pass: apply count caps (Static Orb / Winter
        // Orb / Smoke "can't untap more than N <filter>"). Returns the
        // set of permanents blocked by at least one active cap; remaining
        // candidates untap normally. Empty set when no caps registered.
        var blockedByCap = Majik.Core.Effects.UntapStepRestrictions
            .ApplyCountCaps(candidates, active);

        foreach (var card in permanents)
        {
            if (!Majik.Core.Effects.UntapStepRestrictions.ShouldSkipUntap(card, active)
                && !blockedByCap.Contains(card))
            {
                // CR 502.3 — stun counters are applied by the funnel (CR 122.1d).
                Majik.Core.Primitives.Fx.Untap(card);
            }
            // CR 502 — clears summoning sickness, loyalty-once-per-turn,
            // and any other turn-scoped per-permanent flags. Always runs,
            // even for permanents whose untap was gated by a skip or cap.
            card.ResetTurnState();
        }

        // CR 502.3 + the printed static — "untap this permanent during each
        // OTHER player's untap step" (Endbringer). Permanents controlled by
        // a non-active player that carry the extra-untap rider also untap
        // now. Their ResetTurnState is NOT run here (that belongs to their
        // own controller's turn-beginning); only the untap fires.
        foreach (var extra in Majik.Core.Effects.UntapStepRestrictions
                     .ExtraUntapsDuring(active))
        {
            Majik.Core.Primitives.Fx.Untap(extra);
        }
    }

    private async Task AdvanceSagasAsync(Player active)
    {
        // CR 714.2 / 714.2b — at the precombat main, each Saga its controller
        // controls adds a lore counter and triggers the matching chapter
        // ability. When the Saga was bound with a live TriggerManager (the
        // production path), AdvanceAndChapterAsync ENQUEUES the chapter ability as a
        // triggered ability rather than resolving it in-line; the PreCombatMain
        // PriorityRound that runs immediately after this call drains it onto the
        // stack (CR 603.3), so an opponent gets a priority window to respond
        // before the chapter resolves (e.g. before a transforming Saga's
        // chapter III flips). Sagas bound without a TriggerManager resolve the
        // chapter in-line.
        foreach (var perm in active.Zones.Battlefield.GetCards()
                     .OfType<Permanent>().ToList())
        {
            if (perm.SagaState is { } saga) await saga.AdvanceAndChapterAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// CR 504.1, 614.1a — the draw step's draw is a draw like any other: the
    /// game's replacement effects apply to it (dredge, CR 702.52a; Laboratory
    /// Maniac), with the player's agent answering a replacement that asks
    /// (#4006). Without a bus or an agent (a bare driver), the plain draw.
    /// </summary>
    private async Task DrawStepDrawAsync(Player player, CancellationToken ct)
    {
        if (player.Replacements is null || !_agents.TryGetValue(player, out var agent))
        {
            DrawCard(player);
            return;
        }
        var ctx = new GameContext(player, _players, player, _currentTurnNumber, _currentPhase, _stack);
        await Fx.DrawCardsAsync(player, 1, ResolutionContext.For(player, agent, ctx, chosenTargets: null, ct));
    }

    private void DrawCard(Player player)
    {
        var top = player.Zones.Library.GetCards().FirstOrDefault();
        if (top == null)
        {
            // CR 704.5b — draw from empty library flags the player for
            // state-based loss. Without this flag, the game can stall
            // forever (no win condition fires).
            player.TriedToDrawFromEmptyLibrary = true;
            return;
        }
        Fx.CompleteDraw(player, top);
    }

    /// <summary>
    /// CR 702.62a — suspend's two triggered abilities, for each card the active
    /// player owns that is suspended: "At the beginning of your upkeep, if this
    /// card is suspended, remove a time counter from it", and "When the last
    /// time counter is removed from this card, if it's exiled, you may cast it
    /// without paying its mana cost" (a creature cast this way has haste,
    /// SpellCastFlow, CR 702.62a). Both are done as the upkeep begins, before
    /// anyone gets priority: the counter removal does not use the stack here,
    /// and the cast spell is put on the stack, so players can respond to it.
    /// A card that cannot be cast then (no legal targets) stays in exile, no
    /// longer suspended.
    /// </summary>
    private async Task RemoveSuspendTimeCountersAsync(Player activePlayer, CancellationToken ct)
    {
        var ready = new List<Majik.Core.Cards.Card>();
        foreach (var card in activePlayer.Zones.Exile.GetCards().OfType<Majik.Core.Cards.Card>().ToList())
        {
            if (!card.IsSuspended || !ReferenceEquals(card.Owner, activePlayer)) continue;
            var left = Math.Max(0, card.SuspendTimeCounters!.Value - 1);
            card.SetSuspendTimeCounters(left);
            if (left == 0) ready.Add(card);
        }
        if (ready.Count == 0 || !_agents.TryGetValue(activePlayer, out var agent)) return;

        var castFlow = new SpellCastFlow(_stack, _zoneService, _eventBus ?? new Majik.Core.Events.EventBus());
        foreach (var card in ready)
        {
            card.SetSuspendTimeCounters(null);
            if (card.Zone != Majik.Core.Zones.ZoneType.Exile || GameIsOver()) continue;
            var def = _spellDefResolver?.Invoke(card, activePlayer, _stack)
                ?? Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>());
            // #4156 — a card the engine does not implement is not cast, by any
            // way to cast it: it stays exiled.
            if (!Majik.Core.CardData.CardImplementation.IsFacePlayable(card, backFace: false, out _)) continue;
            var ctx = new GameContext(activePlayer, _players, activePlayer, _currentTurnNumber, _currentPhase, _stack)
            {
                RefusesUnimplementedCards = true,
            };
            // CR 702.62a — "you MAY cast it without paying its mana cost. If
            // you don't, it remains exiled."
            var cast = await agent.ChooseAsync(ctx, new Majik.Core.Players.Agents.ChoiceRequest(
                Majik.Core.Players.Agents.ChoiceKind.YesNo,
                $"{card.Name}: its last time counter was removed. Cast it without paying its mana cost?",
                Min: 0, Max: 1, Candidates: Array.Empty<object>(),
                Intent: Majik.Core.Cards.BotIntent.CardAdvantage, Optional: true), ct).ConfigureAwait(false);
            if (cast.Count == 0) continue;
            try
            {
                await castFlow.CastAsync(
                    activePlayer, card, def, agent, ctx, ct,
                    alternativeCost: new Majik.Core.Costs.CastFromExileAlternativeCost(
                        $"Cast {card.Name} from suspend", Majik.Core.ValueObjects.ManaCost.Zero, isSuspendCast: true),
                    preChosenMana: Majik.Core.Players.Agents.ManaPayment.Empty,
                    payManaCost: _ => true);

                // CR 702.62a — "If you cast a creature spell this way, it
                // gains haste until you lose control of the spell or the
                // permanent it becomes."
                if (card is Permanent creature && CurrentTypes.HasType(creature, Majik.Core.Cards.Types.CardType.Creature))
                    _continuousEffects?.Register(new Majik.Core.Effects.SuspendHasteEffect(creature, activePlayer));
            }
            catch (Majik.Core.Players.Agents.CastCancelledException)
            {
                // CR 702.62a — "you may": the player declined; it stays exiled.
            }
            catch (InvalidOperationException ex)
            {
                // CR 702.62a — it cannot be cast now (no legal targets); it
                // stays exiled. The player is told why.
                agent.NotifyActionReversed(ex.Message);
            }
        }
    }

    private async Task PriorityRound(Player activePlayer, CancellationToken ct) =>
        await CreatePriorityLoop(ct).RunUntilRoundEndsAsync(activePlayer, ct);

    // ── One step, one action at a time (GameDriver's SetPosition, ActAsync,
    //    PriorityRoundAsync): a turn taken apart, not a second rules path ──

    /// <summary>Make it <paramref name="activePlayer"/>'s turn
    /// <paramref name="turnNumber"/>, in <paramref name="step"/>, announcing
    /// nothing: a starting position, as <see cref="Game.Place"/> is for cards.</summary>
    internal void SetPosition(Player activePlayer, int turnNumber, StepStateType step)
    {
        _currentTurnNumber = turnNumber;
        _activePlayerForStepEvents = activePlayer;
        if (activePlayer.Game is { } game) game.TurnNumber = turnNumber;
        _currentPhase = step;
        _stepInProgress = true;
        Majik.Core.Rules.CastingRestrictions.SetActivePlayer(activePlayer);
        // The layers' "during your turn" reads whose turn it is.
        if (_continuousEffects is not null) _continuousEffects.ActivePlayer = activePlayer;
    }

    /// <summary>The step in progress ends and <paramref name="step"/> begins,
    /// as the turn does it (CR 500.4, 500.6); no turn-based action.</summary>
    internal void BeginStep(StepStateType step) => SetPhase(step);

    /// <summary>A priority round in the current step (CR 117).</summary>
    internal Task PriorityRoundAsync(CancellationToken ct) =>
        PriorityRound(_activePlayerForStepEvents!, ct);

    /// <summary>The context a priority round gives <paramref name="self"/> in the current step.</summary>
    internal GameContext ContextFor(Player self) =>
        CreatePriorityLoop(CancellationToken.None).MakeContext(self, _activePlayerForStepEvents!);

    /// <summary>One action by <paramref name="actor"/> with priority in the
    /// current step, through the dispatchers every priority round uses.</summary>
    internal Task<bool> ActAsync(Player actor, PriorityAction action, CancellationToken ct) =>
        CreatePriorityLoop(ct).ActAsync(_activePlayerForStepEvents!, actor, action, ct);

    /// <summary>The priority loop of this turn: its dispatchers and the turn's trackers.</summary>
    private PriorityLoop CreatePriorityLoop(CancellationToken ct)
    {
        // Use the canonical bus if injected so SpellCastEvent reaches the
        // same subscribers as zone/stack/SBA events. Fallback: local bus
        // (events not externally visible — preserves prior behaviour).
        var castBus = _eventBus ?? new Majik.Core.Events.EventBus();
        var castFlow = new SpellCastFlow(_stack, _zoneService, castBus);
        // Pass the layer service so CR 305.6 retyping (Blood Moon, etc.)
        // reshapes mana sources at payment time. Null when the driver
        // was constructed without a continuous-effects service — the
        // resolver falls back to printed mana abilities.
        // CR 605 — the resolver publishes each tapped source's mana event on
        // the game bus, like a manual activation.
        var manaResolver = new Majik.Core.Costs.ManaPaymentResolver(_continuousEffects, _eventBus);

        // CR 702.62a — "Rather than cast this card from your hand, you may pay
        // [cost] and exile it with N time counters on it." The suspend cost is
        // paid like a spell's mana (the floating pool, else the chosen sources).
        async Task<bool> SuspendFromHandAsync(
            Player actor, ICard card, Majik.Core.Costs.SuspendAlternativeCost suspend, GameContext ctx)
        {
            if (card is not Majik.Core.Cards.Card concrete || !suspend.CanCastFor(card, actor)) return false;
            var cost = suspend.AlternativeManaCost;
            if (cost.TotalValue > 0)
            {
                // CR 116.2f / 106.4 — the suspend cost is paid as a special
                // action, not for a spell: one spend context (none) for the
                // offer (PriorityLegalActions), auto-pay, the refusal of a
                // named answer and the payment, so restricted mana (Cavern of
                // Souls) is never counted.
                var spend = Majik.Core.Mana.ManaSpendContext.None;
                var payment = Majik.Core.Players.Agents.ManaPayment.Empty;
                if (!actor.SpendablePool(spend).CanPay(cost))
                {
                    var auto = manaResolver.TryAutoSelectSources(actor, cost, out _, exclude: null, spend);
                    var subject = new Majik.Core.Players.Agents.ManaPaymentSubject(
                        card, castFlow.PeekNextCastId(card), auto)
                    {
                        Spend = spend,
                        Refusal = answer => Majik.Core.Costs.ActivationMana.RefusalFor(
                            actor, cost, answer, exclude: null, spend, manaResolver,
                            Majik.Core.Costs.ActivationMana.EmptyAnswerGoesToPayment(actor, cost, spend, manaResolver, auto), card.Name),
                        Options = Majik.Core.Costs.ActivationMana.OptionsFor(actor, cost, exclude: null, spend, manaResolver, auto),
                    };
                    payment = await _agents[actor].ChooseManaSourcesForAsync(ctx, cost, subject, ct);
                    if (payment.IsCancelled) throw new Majik.Core.Players.Agents.CastCancelledException();
                    if (payment.Sources.Count == 0
                        && manaResolver.TryAutoSelectSources(actor, cost, payment, out var autoPayment, exclude: null, spend))
                    {
                        payment = autoPayment;
                    }
                }
                await Majik.Core.Costs.ActivationMana.ChooseSacrificesAsync(
                    actor, cost, payment, spend, manaResolver, _agents[actor], ctx, ct);
                // spentOn: null pays with the spend context None (not a spell).
                if (!manaResolver.Pay(actor, cost, payment, spentOn: null, spendAsAnyColor: false, out _, out _))
                {
                    _agents[actor].NotifyActionReversed($"{card.Name} was not suspended: its suspend cost {cost} could not be paid.");
                    return false;
                }
            }
            _zoneService.MoveCard(card, Majik.Core.Zones.ZoneType.Hand, Majik.Core.Zones.ZoneType.Exile);
            concrete.SetSuspendTimeCounters(suspend.TimeCounters);
            return true;
        }

        // CR 601.2 / 732.1 — every way out of a cast that did not happen
        // (cancelled at any of the questions below, refused, unpayable) leaves
        // the card as it was: the same object, front face, in the same place.
        async Task<bool> DispatchCast(Player actor, PriorityAction.CastSpell cast, GameContext ctx)
        {
            var checkpoint = CastCheckpoint.Of(cast.Card);
            var committed = false;
            try
            {
                return committed = await ProposeCast(actor, cast, ctx, checkpoint);
            }
            finally
            {
                if (!committed) checkpoint.Reverse();
            }
        }

        async Task<bool> ProposeCast(
            Player actor, PriorityAction.CastSpell cast, GameContext ctx, CastCheckpoint checkpoint)
        {
            // CR 712.3 / 712.4 — Modal Double-Faced Card: real cast-either-face
            // (deferral #3). When the card in hand carries a castable back-face
            // descriptor, prompt the controller to choose which face to cast.
            //   * Front face → fall through and cast the front card normally.
            //   * Back LAND face (Soporific Springs) → play it as a land with
            //     no stack and return (no spell cast / mana payment).
            //   * Back SPELL face → swap the cast card + definition + cost to
            //     the back face and cast it onto the stack.
            // No transform machinery — only the chosen face exists.
            ICard castCard = cast.Card;
            var def = (Majik.Core.Game.SpellDefinition?)null;
            Majik.Core.Cards.SpellFace? castFace = null;
            if (cast.AlternativeCost == null && castCard is Majik.Core.Cards.Card mdfcCard
                && mdfcCard.MdfcState is { CanCastEitherFace: true })
            {
                // The face named by the chosen cast option, else asked.
                var chosenFace = cast.MdfcBackFace switch
                {
                    true => mdfcCard.MdfcState.CastableBackFace,
                    false => null,
                    null => await MdfcCastFlow.ResolveFaceAsync(castCard, actor, _agents[actor], ctx, ct),
                };
                if (chosenFace != null)
                {
                    // #4156 — the back face a modal double-faced card is cast
                    // or played as is judged as its own face (CR 712.3).
                    if (ctx.RefusesUnimplementedCards
                        && !Majik.Core.CardData.CardImplementation.IsFacePlayable(castCard, backFace: true, out var backNotPlayable))
                    {
                        throw new InvalidOperationException(backNotPlayable);
                    }
                    if (chosenFace.IsLand)
                    {
                        // CR 305 / 712.3 — back land face: play, no stack.
                        // The async move lets a prompting entry replacement
                        // (pay 3 life or it enters tapped) ask the caster.
                        return await MdfcCastFlow.PlayBackLandFaceAsync(
                            frontCard: castCard,
                            backFace: chosenFace,
                            caster: actor,
                            zones: _zoneService,
                            replacements: _replacements,
                            landDropTracker: _landDropTracker,
                            activePlayer: ctx.ActivePlayer,
                            phase: _currentPhase,
                            stackEmpty: _stack.IsEmpty,
                            resolution: ResolutionContext.For(actor, _agents[actor], ctx, chosenTargets: null, ct),
                            effects: _continuousEffects);
                    }

                    // CR 601.3e — a face an effect says can't be cast is
                    // refused before the card in hand is swapped for it.
                    if (Majik.Core.Rules.ActionValidator.WhyCantBeginToCast(castCard, actor, chosenFace.SpellFace(actor)) is { } whyBack)
                    {
                        _agents[actor].NotifyActionReversed(whyBack);
                        return false;
                    }

                    // CR 712.3 — back spell face: cast an object built for
                    // that face, with its own cost / def.
                    var backCard = chosenFace.BuildCard(actor, _replacements);
                    backCard.SetOwner(actor);
                    if (backCard is Majik.Core.Cards.Card backConcrete)
                    {
                        backConcrete.SetController(actor);
                    }
                    // CR 712.3 — a PERMANENT back (artifact / creature /
                    // enchantment / planeswalker) resolves onto the battlefield
                    // AS that face; wire ActiveEffects onto ANY Permanent back
                    // (not just a Creature) so its body / Layer pipeline
                    // computes once it enters. A non-permanent spell back
                    // (instant / sorcery) needs no continuous-effects link.
                    if (backCard is Majik.Core.Cards.Permanent backPermanent
                        && _continuousEffects != null)
                    {
                        backPermanent.ActiveEffects = _continuousEffects;
                    }
                    // It takes the card's place in hand, where the Hand → Stack
                    // move in SpellCastFlow finds it (CR 712.8a: elsewhere it
                    // is the double-faced card again).
                    checkpoint.StandIn((Majik.Core.Cards.Card)backCard);
                    castCard = backCard;
                    def = chosenFace.BuildDefinition(actor, raw => raw, _stack, _zoneService);
                    // CR 712.8 — the cost is computed for the back face cast,
                    // the same face the cast option was priced as.
                    castFace = chosenFace.SpellFace(actor);
                }
            }

            // Resolve a proper SpellDefinition via the injected resolver
            // (oracle-text → effects binder). Fall back to vanilla — fine
            // for permanents (StackResolver puts them on the battlefield);
            // for instants/sorceries with no binder match, casting would
            // waste the card, so we skip and rotate.
            var resolved = def ?? _spellDefResolver?.Invoke(castCard, actor, _stack);
            var isPermanent = CurrentTypes.HasType(castCard, Majik.Core.Cards.Types.CardType.Creature)
                || CurrentTypes.HasType(castCard, Majik.Core.Cards.Types.CardType.Artifact)
                || CurrentTypes.HasType(castCard, Majik.Core.Cards.Types.CardType.Enchantment)
                || CurrentTypes.HasType(castCard, Majik.Core.Cards.Types.CardType.Planeswalker);
            if (resolved == null && !isPermanent)
            {
                // CR 608.2 — with no definition the spell would do nothing.
                // Offers and remote casts already exclude such a card
                // (SpellSupport); reaching here means a path bypassed that
                // check, so it is reported (once per card name per game)
                // rather than silently dropped.
                if (_spellDefResolver != null) ReportUnsupportedSpellOnce(castCard);
                return false; // not committed: no definition, card stays in hand
            }
            def = resolved
                ?? Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>());

            // CR 601.3 — a cast an effect forbids is refused before any choice
            // or mana prompt; suspend needs a castable card too (CR 702.62a).
            // One an X still to be announced could allow goes on (CR 601.3a).
            if (Majik.Core.Rules.ActionValidator.WhyCantBeginToCast(
                    castCard, actor, Majik.Core.Costs.CastFaces.For(castCard, cast.AlternativeCost), cast.AlternativeCost) is { } why)
            {
                _agents[actor].NotifyActionReversed(why);
                return false;
            }

            // CR 702.62a / 116.2f — suspending a card is a special action, not
            // a cast: pay the suspend cost and exile it with its time counters.
            // Nothing goes on the stack and the player keeps priority.
            if (cast.AlternativeCost is Majik.Core.Costs.SuspendAlternativeCost suspend)
            {
                return await SuspendFromHandAsync(actor, castCard, suspend, ctx);
            }

            // Pay mana up front. SpellCastFlow doesn't enforce payment;
            // it just collects ManaPayment for downstream metadata.
            // When the agent elected an alternative cost (CR 118.9 —
            // flashback / spectacle / evoke / pitch), it REPLACES the
            // printed cost and bypasses cost-reduction; otherwise apply
            // CR 117.7 Affinity / cost-reducers on the printed cost.
            // CR 117.7 / 601.2f — pass the live player roster so the
            // three-arg overload folds in SpellCostIncreaseAbility riders
            // from every player's battlefield (Sphere of Resistance,
            // Trinisphere, Thalia, Damping Sphere).
            // CR 601.2f — a kicker's mana is part of the total cost before
            // increases and reductions apply (KickerAdditionalCost.TotalCost).
            // CR 601.2f — one calculation for every way of casting: the
            // alternative cost (or the back face's cost) is the base like the
            // mana cost, so increases, reductions and minimums apply to it
            // too (issue 3779). The offer (CastOptions) uses the same call.
            // CR 601.2f — a printed "or pay {N}" cost paid with mana is in the total (#4014).
            // CR 601.2b — an "or" cost ("sacrifice a creature or discard a
            // card", "discard a card or pay {5}") is announced now: which option
            // is paid, before the total cost (a chosen mana option joins it).
            // Nothing is moved or paid yet, so Cancel is a no-op like the X
            // announcement below.
            // A mana option is offered only when the total cost with it can be
            // paid now (the same check that decides whether a spell can be cast).
            var optionResolver = new Majik.Core.Costs.ManaPaymentResolver(_continuousEffects, _eventBus);
            await Majik.Core.Game.SacrificeCostPrompt.ChooseCostOptionsAsync(
                (cast.AdditionalCosts ?? Array.Empty<Majik.Core.Costs.IAdditionalCost>())
                    .Concat(def.AdditionalCosts ?? Array.Empty<Majik.Core.Costs.IAdditionalCost>()),
                actor, castCard, _agents[actor], ctx, reask: true,
                () => optionResolver.CanPayWithAnySource(actor,
                    Majik.Core.Costs.CostReduction.TotalCost(castCard, actor, _players, cast.AlternativeCost,
                        Majik.Core.Costs.PrintedCostMana.With(cast.AdditionalCosts, def.AdditionalCosts), castFace),
                    Majik.Core.Mana.ManaSpendContext.ForProspectiveCast(castCard, actor)),
                ct);
            var costsForTotal = Majik.Core.Costs.PrintedCostMana.With(cast.AdditionalCosts, def.AdditionalCosts);
            var cost = Majik.Core.Costs.CostReduction.TotalCost(
                castCard, actor, _players, cast.AlternativeCost, costsForTotal, castFace);

            // CR 601.2b / 601.2e / 601.2f — announce X NOW, BEFORE the
            // mana-source prompt and payment below, so the mana prompt and the
            // payManaCost callback see (and pay) the X-inclusive cost. One rule
            // for every spell (SpellX): X is asked when the cost being paid has
            // {X} (an instant, a sorcery or a permanent such as Walking
            // Ballista: issue 3961) or when the definition's X sizes a non-mana
            // cost; a cost being paid with no {X} (a free cast) has X = 0
            // (CR 107.3b). The chosen X is forwarded to CastAsync so the flow
            // reuses it (no double prompt) and threads it into the resolving
            // effect (ChosenSpellParams.X) and the entering permanent
            // (PendingCastX, CR 107.3m).
            // CR 601.2b / 601.2h — a printed "You may [cost] rather than pay
            // this spell's mana cost": the player chooses what it takes (the
            // cards exiled or discarded, the permanents returned or
            // sacrificed) now, before X (CR 107.3b: a Shoal's exiled card
            // defines X) and before the mana prompt. Nothing is moved or paid
            // yet, so Cancel is a no-op like the X announcement below.
            if (cast.AlternativeCost is Majik.Core.Costs.PrintedAlternativeCost printedAlternative)
            {
                if (!printedAlternative.IsLegalOnTurnOf(ctx.ActivePlayer, actor)
                    || !printedAlternative.CanCastFor(castCard, actor))
                {
                    _agents[actor].NotifyActionReversed(
                        $"Cannot cast {castCard.Name}: {printedAlternative.Description} can't be paid now (CR 118.9).");
                    return false;
                }
                await Majik.Core.Game.AlternativeCostChoice.ChooseAsync(
                    printedAlternative, actor, castCard, _agents[actor], ctx, reask: true, ct);
            }

            int? chosenX = Majik.Core.Game.SpellX.Unannounced(def, castCard, cast.AlternativeCost);
            if (Majik.Core.Game.SpellX.IsAnnounced(def, cost))
            {
                // CR 601.2 — a cancel at the X announcement (nothing moved or
                // paid yet) propagates to PriorityLoop, which treats it as a
                // no-op and asks the same player again.
                chosenX = await _agents[actor].ChooseXAsync(ctx, castCard, ct);
            }

            // CR 601.2e — the X just announced can make the spell one an effect
            // forbids: refused before the mana prompt.
            if (Majik.Core.Rules.ActionValidator.WhyCantCast(
                    castCard, actor, Majik.Core.Costs.CastFaces.For(castCard, cast.AlternativeCost), chosenX ?? 0) is { } whyWithX)
            {
                _agents[actor].NotifyActionReversed(whyWithX);
                return false;
            }

            // CR 107.3 / 601.2f — each {X} symbol of the cost is paid with X
            // ({X}{X} with X = 2 is four mana), mirroring
            // SpellCastFlow.ComputeAndApplyTotalCost. An X = 0 spell adds nothing.
            // The total is computed again with X: reductions and a minimum
            // apply to the total including X (issue 3803). X paid as life
            // (Toxic Deluge, SpellDefinition.XInManaCost false) is not mana.
            if (chosenX is { } && def.XInManaCost)
            {
                cost = Majik.Core.Costs.CostReduction.TotalCost(
                    castCard, actor, _players, cast.AlternativeCost, costsForTotal, castFace,
                    xValue: chosenX);
            }

            // CR 601.2f-h — delve, improvise and convoke (#4860, #3858): the
            // total is locked in above; the player now chooses what pays part
            // of it (cards exiled from the graveyard, permanents tapped), and
            // the mana prompt below asks for the rest. Nothing is exiled or
            // tapped yet: the chosen payments are paid with the spell's other
            // costs inside the cast flow, so a cancel here or at the mana
            // prompt reverses nothing (CR 732.1). A permanent tapped for the
            // cost makes no mana for it (castSpend withholds it).
            var announcedCosts = (cast.AdditionalCosts ?? Array.Empty<Majik.Core.Costs.IAdditionalCost>())
                .Concat(def.AdditionalCosts ?? Array.Empty<Majik.Core.Costs.IAdditionalCost>()).ToList();
            var baseSpend = Majik.Core.Game.CastSpend.For(castCard, actor, cast.AlternativeCost);
            var partPayments = await Majik.Core.Costs.TotalCostPayments.ChooseAsync(
                castCard, actor, _agents[actor], ctx, cost, announcedCosts, cast.AlternativeCost,
                (rest, tapped) => manaResolver.CanPayWithAnySource(actor, rest, baseSpend.Withholding(tapped)), ct);
            var castAdditionalCosts = partPayments.Count == 0
                ? cast.AdditionalCosts
                : (cast.AdditionalCosts ?? Array.Empty<Majik.Core.Costs.IAdditionalCost>()).Concat(partPayments).ToList();
            cost = Majik.Core.Costs.TotalCostPayments.Remaining(cost, partPayments);
            var castSpend = Majik.Core.Game.CastSpend.For(castCard, actor, cast.AlternativeCost, partPayments);

            // CR 609.4b — "you may spend mana as though it were mana of any
            // color to cast that spell" (Robber of the Rich). When the cast is
            // happening under a runtime exile-cast grant that carries the
            // any-color permission, AND this is that exile-cast (the alt cost is
            // the ExileCastAlternativeCost reading the same grant), relax the
            // colored pips so any mana qualifies (deferral:
            // spend-mana-as-any-color-permission).
            var spendAsAnyColor =
                cast.AlternativeCost is Majik.Core.Costs.ExileCastAlternativeCost
                && castCard is Majik.Core.Cards.Card grantCard
                && grantCard.RuntimeExileCastSpendAsAnyColor
                && ReferenceEquals(grantCard.RuntimeExileCastAllowedCaster, actor);
            // The cost every check before payment uses: exactly what Pay pays
            // (Pay folds the coloured pips the same way), so the offer, auto-pay
            // and the refusal of a named answer accept what Pay accepts.
            var payableCost = spendAsAnyColor ? cost.WithColoredFoldedToGeneric() : cost;

            // CR 601.2g + CR 106.4 — pay from the player's already-floating
            // mana pool first. When the pool fully covers the cost we don't
            // need to prompt the agent for sources at all (drag-to-cast UX
            // in the portal: float mana via ActivateManaAbilityCommand,
            // then cast and have the cost paid silently). The pool pays a
            // hybrid pip with a matching half (CR 107.4e); Phyrexian pips need
            // the player's choice of mana or life (CR 107.4f, #3885), so a
            // cost with one is not paid silently. ManaPaymentResolver.Pay
            // with an empty source list still consumes from the actual pool —
            // same code path the prompt route hits when the agent picks no sources.
            var canAutoPayFromPool = cost.PhyrexianPips.Count == 0
                && actor.SpendablePool(castSpend).CanPay(payableCost);

            ManaPayment payment;
            if (canAutoPayFromPool)
            {
                payment = Majik.Core.Players.Agents.ManaPayment.Empty;
            }
            else
            {
                // CR 601.2g-h — name the spell, its stack entry and whether
                // auto-pay works on the prompt (display only).
                var auto = manaResolver.CanAfford(actor, payableCost, castSpend);
                var subject = new Majik.Core.Players.Agents.ManaPaymentSubject(
                    castCard, castFlow.PeekNextCastId(castCard), auto)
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
                        castCard.Name),
                };
                payment = await _agents[actor].ChooseManaSourcesForAsync(ctx, cost, subject, ct);
                // CR 601.2 / CR 727 — remote player aborted the cast at
                // the cost-payment prompt. Nothing has been paid yet
                // (the resolver hasn't run), so the spell simply stays
                // in hand. No SpellCastEvent, no priority change.
                if (payment.IsCancelled)
                {
                    // CR 601.2 / CR 727 — player explicitly cancelled the cast at
                    // the cost-payment prompt. Nothing has been paid; spell stays
                    // in hand. PriorityLoop treats the cancel as a no-op and asks
                    // the same player again.
                    throw new Majik.Core.Players.Agents.CastCancelledException();
                }

                // Portal "Auto-pay": the mana-cost prompt's Auto-pay button
                // returns an empty (non-cancelled) source list meaning
                // "tap my untapped lands for me". When the floating pool
                // doesn't already cover the cost, ask the resolver to
                // greedily auto-select untapped sources. If it can't (hybrid/
                // Phyrexian pips, or not enough mana), fall through to the
                // existing Pay call — which fails gracefully and rotates the
                // hand, same as before.
                if (payment.Sources.Count == 0
                    && !actor.SpendablePool(castSpend).CanPay(payableCost)
                    && manaResolver.TryAutoSelectSources(actor, payableCost, payment, out var autoPayment, exclude: null,
                        spend: castSpend))
                {
                    payment = autoPayment;
                }
            }
            // CR 601.2h / 602.2b — a named source whose mana ability sacrifices a
            // permanent (Phyrexian Tower): the caster chooses which first.
            await Majik.Core.Costs.ActivationMana.ChooseSacrificesAsync(
                actor, payableCost, payment, castSpend,
                manaResolver, _agents[actor], ctx, ct);
            // CR 601.2c / 601.2h / CR 732.1 — the mana payment is executed
            // INSIDE the cast flow, at the 601.2h step, i.e. AFTER target
            // collection (601.2c). If the cast becomes illegal before then
            // (insufficient targets, sorcery-speed gate, unpayable additional
            // costs), CastAsync throws BEFORE this callback runs — nothing is
            // tapped, nothing leaves the pool, so there is nothing to rewind.
            // Pre-fix the payment was made up front and the failure path only
            // rotated the hand: the live bot repeatedly tapped its lands for
            // casts that then failed at targeting, wasting the mana.
            //
            // The callback pays the PRE-PROMPTED cost (the agent chose
            // `payment`'s sources for exactly this cost at the selection
            // prompt above), keeping the prompt/payment pairing intact.
            // The flow-computed total cost (CR 601.2f) is deliberately unused
            // here: the agent was prompted against `cost`, so `cost` is paid.
            // `cost` already has the announced X folded in (AddGenericCost
            // above), so the X is paid by this same callback — the flow's
            // totalCost (which folds X identically) matches by construction.
            bool PayCastMana(Majik.Core.ValueObjects.ManaCost totalCostFromFlow)
            {
                // CR 106.4 — pass the cast card as the "spent on" context so
                // slot-level mana provenance (Arena of Glory's exert haste
                // rider, deferral #1) can react to "if THAT mana is spent on
                // THIS spell".
                if (!manaResolver.Pay(
                        actor, cost, payment,
                        spentOn: castCard, spendAsAnyColor,
                        out _, out var colorCounts))
                {
                    return false; // CastAsync turns this into an illegal cast.
                }

                // CR 702.44b — stamp the per-color spent ledger on this cast
                // so ETB effects can read it off the resolving permanent
                // (parallels PendingCastX). SetPendingCastColorCounts also
                // derives the distinct-color set (PendingCastColors) for
                // Sunburst, while the count ledger preserves multiplicity so
                // "{R}{R} was spent" intervening-ifs (Vibrance / Wistfulness)
                // can distinguish {R}{R} from {R}{G}. The resolver computed
                // the per-color counts by diffing the pool across the spend
                // (colored pips + colored mana used to satisfy generic).
                // Empty ledger = no colored mana spent → Sunburst yields zero
                // counters. Consumed + cleared by the ETB effect.
                if (castCard is Majik.Core.Cards.Card concreteForColors)
                {
                    concreteForColors.SetPendingCastColorCounts(colorCounts);

                    // CR 702.35c — stamp the madness-paid flag when this cast is
                    // paying a MADNESS exile-cast cost (the discard funnel opened
                    // the window with a RuntimeExileCastIsMadness grant). The
                    // resolution-flag seam a "if its madness cost was paid" rider
                    // reads (Grave Scrabbler's ETB, Welcome to the Fold's
                    // resolution). A non-madness cast clears any stale flag so a
                    // normal cast / blink never reuses it. The chosen madness {X}
                    // (Welcome to the Fold's {X}{U}{U}) rides along.
                    var isMadnessCast =
                        cast.AlternativeCost is Majik.Core.Costs.ExileCastAlternativeCost
                        && concreteForColors.RuntimeExileCastIsMadness
                        && ReferenceEquals(concreteForColors.RuntimeExileCastAllowedCaster, actor);
                    if (isMadnessCast)
                    {
                        concreteForColors.MarkCastForMadness(chosenX);
                    }
                    else
                    {
                        concreteForColors.ClearCastForMadness();
                    }
                }
                return true;
            }

            try
            {
                // Forward the already-prompted mana payment so SpellCastFlow
                // doesn't re-prompt (CR 601.2g — one mana selection per cast).
                await castFlow.CastAsync(
                    actor, castCard, def, _agents[actor], ctx, ct,
                    additionalCosts: castAdditionalCosts,
                    alternativeCost: cast.AlternativeCost,
                    preChosenMana: payment,
                    payManaCost: PayCastMana,
                    preChosenX: chosenX);
            }
            catch (Majik.Core.Players.Agents.CastCancelledException)
            {
                // CR 732.1 — the player backed out at a casting prompt; the
                // cast flow has rewound the card. PriorityLoop treats the
                // cancel as a no-op and asks the same player again.
                throw;
            }
            catch (InvalidOperationException ex)
            {
                // CR 732.1 — the engine reversed the cast; tell the player why.
                _agents[actor].NotifyActionReversed(ex.Message);
                return false; // not committed: CastAsync threw
            }
            return true; // committed: spell put on the stack
        }

        // CR 702.85a — cast a card while an effect resolves, without paying
        // its mana cost (cascade). The same cast flow as a cast from priority
        // (CR 601.2), from exile: the player chooses modes and targets, {X} is
        // 0 (CR 107.3b), and only a cost increase on top of the free cost is
        // paid. False = not cast; the card stays in exile.
        async Task<bool> CastWithoutPayingManaCost(
            Player actor, ICard card, GameContext ctx, CancellationToken ct)
        {
            // #4156 — the effect skips a card the engine does not implement:
            // it is not cast, and stays where the effect left it.
            if (ctx.RefusesUnimplementedCards
                && !Majik.Core.CardData.CardImplementation.IsFacePlayable(card, backFace: false, out _))
            {
                return false;
            }
            var resolved = _spellDefResolver?.Invoke(card, actor, _stack);
            var isPermanent = CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Creature)
                || CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Artifact)
                || CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Enchantment)
                || CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Planeswalker);
            if (resolved == null && !isPermanent)
            {
                // CR 608.2 — no definition: the spell would do nothing.
                if (_spellDefResolver != null) ReportUnsupportedSpellOnce(card);
                return false;
            }
            var definition = resolved
                ?? Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>());

            // CR 601.2f-h — a cost increase on the free cast: auto-paid, or
            // paid from sources the player names when only a source auto-pay
            // does not use can pay it (a Treasure, #3683).
            Task<bool> PayCostIncreaseAsync(Majik.Core.ValueObjects.ManaCost total, CancellationToken token) =>
                Majik.Core.Costs.ActivationMana.PayNowAsync(actor, total, card, _agents[actor], ctx, manaResolver,
                    payment => manaResolver.Pay(actor, total, payment, spentOn: card, false, out _, out _), token);

            try
            {
                await castFlow.CastAsync(
                    actor, card, definition, _agents[actor], ctx, ct,
                    alternativeCost: new Majik.Core.Costs.CastFromExileAlternativeCost(
                        "Cast without paying its mana cost",
                        Majik.Core.ValueObjects.ManaCost.Parse(string.Empty)),
                    preChosenMana: Majik.Core.Players.Agents.ManaPayment.Empty,
                    payManaCostAsync: PayCostIncreaseAsync,
                    preChosenX: definition.HasVariableX ? 0 : null);
                return true;
            }
            catch (Majik.Core.Players.Agents.CastCancelledException)
            {
                return false; // CR 732.1 — the player backed out; nothing moved.
            }
            catch (InvalidOperationException ex)
            {
                _agents[actor].NotifyActionReversed(ex.Message);
                return false;
            }
        }

        async Task DispatchActivate(Player actor, PriorityAction.ActivateAbility activate, GameContext ctx)
        {
            // CR 602.5c / 305.7 — an ability an effect says can't be activated
            // (Pithing Needle, Stony Silence, a land under Blood Moon) is not
            // offered; one sent anyway is refused before anything is paid.
            if (Majik.Core.Rules.ActivatedAbilityRestrictions.IsActivatedAbilityRestricted(activate.Ability))
            {
                _agents[actor].NotifyActionReversed(
                    $"Cannot activate {(activate.Ability.Source as Majik.Core.Cards.ICard)?.Name ?? "that ability"}: an effect says it can't be activated (CR 602.5c).");
                return;
            }
            // CR 601.2h-analogue for abilities (CR 602.2b) — re-validate
            // affordability AT DISPATCH, before prompting for targets or
            // mutating anything. The bot enumerates activations against
            // POTENTIAL mana (floating pool + untapped sources, colour-blind
            // — LegalActionEnumerator.CanAffordAbility), but payment here
            // draws from the FLOATING POOL only (ManaCostCost.CanPay →
            // ManaPool.CanPay). A proposal whose mana never got floated (or
            // whose pool emptied between proposal and execution) is a STALE
            // proposal: swallow it like the PlayLand / loyalty paths do
            // instead of letting CostPayment.PayCosts throw
            // InvalidPlayerActionException("Cannot pay cost: R") through the
            // priority pump — that crashed live matches. The bot's per-turn
            // failed-proposal memo prevents a re-propose spin.
            // CR 106.4 — re-validate under the ability-cost spend context so
            // spend-restricted floating mana (Sunken Citadel / Eldrazi Temple)
            // the ability's source doesn't satisfy is treated as unavailable
            // here exactly as it will be at payment (AbilityActivator passes the
            // same context). Matches the spell-cast gate's posture.
            var activateSpendContext = Majik.Core.Mana.ManaSpendContext.ForAbilityCost(
                activate.Ability.Source as Majik.Core.Cards.ICard);
            // #3692 — the mana part may also come from untapped sources (paid
            // below, before the costs, exactly as a spell's mana is), so a
            // proposal is stale only when the pool and those sources cannot
            // cover it or a non-mana cost cannot be paid.
            if (!new Majik.Core.Costs.CostPayment().CanPayCosts(
                    actor, activate.Ability.Costs, activateSpendContext)
                && !(Majik.Core.Costs.ActivationMana.ManaPart(activate.Ability.Costs, actor, activate.Ability.Source as Majik.Core.Cards.ICard) is { } activateMana
                    && new Majik.Core.Costs.CostPayment().CanPayCosts(
                        actor, Majik.Core.Costs.ActivationMana.NonMana(activate.Ability.Costs), activateSpendContext)
                    // #3683 — a source auto-pay does not use (its cost
                    // sacrifices) still counts: the player names it.
                    && manaResolver.TrySelectSourcesAllowing(actor, activateMana, _ => true, out _,
                        Majik.Core.Costs.ActivationMana.SourceSpentByCost(
                            activate.Ability.Costs, activate.Ability.Source as Majik.Core.Cards.ICard))))
            {
                // #3718 — say why: a stale proposal or a cost the player's
                // mana cannot pay (a hybrid pip needs one of its halves,
                // CR 107.4e) is refused before anything is paid (CR 602.2b).
                var costText = Majik.Core.Costs.ActivationMana.ManaPart(activate.Ability.Costs, actor, activate.Ability.Source as Majik.Core.Cards.ICard)?.ToBraceString();
                _agents[actor].NotifyActionReversed(
                    $"Cannot activate {(activate.Ability.Source as Majik.Core.Cards.ICard)?.Name ?? "that ability"}: " +
                    (costText is null
                        ? "its cost cannot be paid now (CR 602.2b)."
                        : $"its cost {costText} cannot be paid with the mana available (CR 602.2b, 107.4e)."));
                return;
            }

            // CR 602.2 — activate an ability via AbilityActivator. For each
            // TargetRequest on the ability, ask the agent to choose targets
            // (the bot's ChooseTargetsAsync ranks intelligently); wrap each
            // chosen object as an ITarget so AbilityActivator can consume
            // it. v1 picks the first chosen per request — multi-target
            // requests beyond MinTargets=1 are supported but currently
            // collapsed to one wrapper per chosen object.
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
                // onto the stack object, but bespoke factory closures captured
                // the SOURCE ability — without this stamp the chosen targets
                // were dropped (e.g. Agatha's Soul Cauldron never placed its
                // +1/+1 counter, which cascaded into the imprint grant never
                // firing). Mirrors GameFacade.DispatchActivate / DispatchLoyalty.
                //
                // ChosenTargets is grouped PER REQUEST and index-aligned with
                // TargetRequests: ChosenTargets[i] holds the raw objects chosen
                // for TargetRequests[i]. An optional request (MinTargets 0) the
                // agent declines still contributes an EMPTY inner list so later
                // requests keep their index (Agatha reads chosen[1][0] for the
                // recipient — request index 1 must stay the recipient group).
                // CR 601.2c / 602.2b — the shared pipeline: the legal pool for every
                // seat kind, each chosen target checked against it, and an activation
                // without its required targets reversed before anything is paid
                // (CR 732.1); the player is told why.
                List<IReadOnlyList<object>> chosenTargets;
                try
                {
                    chosenTargets = await Majik.Core.Targeting.TargetCollection.CollectAsync(
                        aa.TargetRequests, card: null, ctx, _agents[actor], throwOnInsufficient: true,
                        ct: default, labelSource: aa.Source, verb: "activate", chooser: actor);
                }
                catch (InvalidOperationException ex) when (ex is not Majik.Core.Players.Agents.CastCancelledException)
                {
                    _agents[actor].NotifyActionReversed(ex.Message);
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

                // CR 601.2d / CR 119.4 — for a "deals N damage divided as you
                // choose among …" ACTIVATED ability, prompt the activating
                // player's agent for the per-target split RIGHT AFTER targets are
                // chosen (the same announcement ordering the spell + trigger paths
                // use). The normalised split is recorded on the source ability and
                // mirrored onto the stack copy by AbilityActivator, then threaded
                // into ResolutionContext.DamageDivision at resolve time. A null spec
                // / empty target slot records nothing, so the effect body falls
                // back to an even split — behaviour-preserving for non-divided
                // abilities and the no-agent dispatcher path.
                if (aa.DamageDivision is { } divSpec
                    && aa.Source is Majik.Core.Cards.ICard divSource)
                {
                    var slot = divSpec.TargetSlotIndex;
                    var divTargets = slot >= 0 && slot < chosenTargets.Count
                        ? chosenTargets[slot]
                        : (IReadOnlyList<object>)Array.Empty<object>();
                    var division = await Majik.Core.Players.Agents.DamageDivisionDefaults
                        .PromptAsync(_agents[actor], ctx, divSource, divSpec.TotalDamage, divTargets, ct: default)
                        .ConfigureAwait(false);
                    aa.SetChosenDamageDivision(division);
                }
            }

            // CR 700.6 / 701.17 — prompt the controller to choose WHICH creature
            // a "Sacrifice another creature" / "Sacrifice a creature" COST
            // sacrifices (reuses the ChooseAsync prompt the portal renders) and
            // stamp it onto the cost before payment. Without this the cost
            // silently auto-picks the first creature (live-play bug).
            await Majik.Core.Game.SacrificeCostPrompt.ChooseSacrificesAsync(
                actor, activate.Ability, _agents[actor], ctx);

            // GAP 2 — variable-X cost (CR 601.2e analogue). When the ability's
            // mana cost contains {X} (the SAME ManaCost.HasX predicate the spell
            // path reads via SpellDefinition.HasVariableX), prompt the activating
            // player's agent for X, record it on the source ability so the
            // resolution effect reads the real value (ResolutionContext.ChosenX —
            // mirrored onto the stack copy by AbilityActivator), and expand {X} →
            // X generic in the costs via the spell path's ManaCost.AddGenericCost
            // machinery (VariableXCostExpansion). A non-X ability skips this and
            // pays its printed costs unchanged.
            var costsToPay = activate.Ability.Costs;
            if (activate.Ability is Majik.Core.Abilities.ActivatedAbility aaForX
                && Majik.Core.Costs.VariableXCostExpansion.HasVariableX(activate.Ability.Costs)
                && activate.Ability.Source is Majik.Core.Cards.ICard xSource)
            {
                // A cancel propagates to PriorityLoop as a no-op: nothing is
                // paid before ActivateAbility.
                var x = await _agents[actor].ChooseXAsync(ctx, xSource, ct: default);
                aaForX.SetChosenX(x);
                costsToPay = Majik.Core.Costs.VariableXCostExpansion.Expand(
                    activate.Ability.Costs, x);
            }

            // CR 601.2g / 602.2b — pay the mana from the pool and untapped
            // sources, as for a spell (#3692). Mirrors GameFacade.DispatchActivate.
            announcing.Dispose();
            var produced = await Majik.Core.Costs.ActivationMana.EnsureInPoolAsync(
                    actor, activate.Ability, costsToPay, _agents[actor], ctx, manaResolver)
                ?? throw new Majik.Core.Players.Agents.CastCancelledException();
            // CR 732.1 — an activation that turns out illegal is reversed with
            // the mana abilities its mana step activated: nothing stays tapped.
            var activated = false;

            var activator = new Majik.Core.Services.AbilityActivator(_stack, _eventBus);
            try
            {
                activator.ActivateAbility(activate.Ability, actor, targets, costsToPay, ctx);
                activated = true;
            }
            catch (InvalidOperationException)
            {
                // Cost-payment or zone-gate failed — swallow and let the
                // priority pump move on. Bot's per-turn memo prevents
                // re-proposing this same ability.
            }
            catch (Majik.Core.Domain.Exceptions.InvalidPlayerActionException)
            {
                // AbilityActivator's own validation throws (CanActivate
                // false, CostPayment "Cannot pay cost: …") are
                // InvalidPlayerActionException — NOT InvalidOperationException
                // — so the catch above never saw them and a stale proposal
                // tore down the whole game. Same swallow posture as
                // DispatchManaAbility: CostPayment validates every cost
                // BEFORE paying any (atomic), so nothing was mutated when
                // this throw fires.
            }
            finally
            {
                if (!activated)
                {
                    produced.Reverse();
                    _agents[actor].NotifyActionReversed(
                        $"Cannot activate {(activate.Ability.Source as Majik.Core.Cards.ICard)?.Name ?? "that ability"}: the activation was illegal" +
                        (produced.IsEmpty ? " (CR 732.1)." : "; the mana abilities activated for it were reversed (CR 732.1)."));
                }
            }
        }

        async Task DispatchLoyalty(Player actor, PriorityAction.ActivateLoyaltyAbility activate, GameContext ctx)
        {
            // CR 606.3 — activate a planeswalker loyalty ability. Loyalty
            // abilities are sorcery-speed (active player + main phase + empty
            // stack) and once-per-turn; re-verify here so a stale / out-of-
            // window proposal is swallowed rather than mutating state.
            var loyalty = activate.Ability;
            if (!loyalty.CanActivate()) return;
            var inSorceryWindow = ReferenceEquals(ctx.ActivePlayer, actor)
                && ctx.CurrentPhase is { } phase && phase.IsMain()
                && ctx.Stack.Count == 0
                && ReferenceEquals(loyalty.Source.Controller, actor);
            if (!inSorceryWindow) return;

            // CR 602.2b — collect targets from the loyalty ability's
            // TargetRequests via the activating player's agent (same loop the
            // ActivatedAbility dispatcher uses). The chosen objects are stored
            // on the stack object so its effects read them at resolution.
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
                    loyalty.TargetRequests, card: null, ctx, _agents[actor], throwOnInsufficient: true,
                    ct: default, labelSource: loyalty.Source, verb: "activate", chooser: actor);
            }
            catch (InvalidOperationException ex) when (ex is not Majik.Core.Players.Agents.CastCancelledException)
            {
                _agents[actor].NotifyActionReversed(ex.Message);
                return;
            }
            foreach (var obj in chosenTargets.SelectMany(slot => slot))
            {
                if (Majik.Core.Targeting.Target.Wrap(obj) is { } wrapper) targetWrappers.Add(wrapper);
            }
            announcing.Dispose();
            // CR 606.3/606.5 — pay the loyalty cost as the ability is put on
            // the stack (add/remove loyalty + mark once-per-turn).
            try
            {
                loyalty.PayLoyaltyCost();
            }
            catch (InvalidOperationException)
            {
                return; // raced out of the activation window — no state change.
            }

            // Build the ActivatedAbility stack object from the loyalty
            // template: source = the planeswalker, controller = the actor,
            // costs empty (loyalty cost pre-paid), effects = the loyalty
            // effects, targetRequests for provenance. It resolves later off
            // the stack so the effect is targetable + responding is allowed.
            var stackObject = new Majik.Core.Abilities.ActivatedAbility(
                source: loyalty.Source,
                controller: actor,
                targets: targetWrappers.Count > 0 ? targetWrappers : null,
                costs: null,
                effects: loyalty.Effects,
                targetRequests: loyalty.TargetRequests.Count > 0 ? loyalty.TargetRequests : null,
                sorcerySpeed: true,
                damageDivision: loyalty.DamageDivision)
            {
                RaisedLoyaltyAsCost = loyalty.LoyaltyChange > 0,
            };
            if (chosenTargets.Count > 0)
            {
                stackObject.SetChosenTargets(chosenTargets);
            }

            // CR 601.2d / CR 119.4 — divide-damage announcement for a loyalty
            // ability that deals N damage divided among its chosen targets. Prompt
            // the activating player's agent for the per-target split right after
            // targets are chosen, then record it on the stack object so resolution
            // reads ResolutionContext.DamageDivision (even-split fallback when no
            // spec / empty target slot). Mirrors DispatchActivate.
            if (loyalty.DamageDivision is { } loyaltyDivSpec
                && loyalty.Source is Majik.Core.Cards.ICard loyaltyDivSource)
            {
                var slot = loyaltyDivSpec.TargetSlotIndex;
                var divTargets = slot >= 0 && slot < chosenTargets.Count
                    ? chosenTargets[slot]
                    : (IReadOnlyList<object>)Array.Empty<object>();
                var division = await Majik.Core.Players.Agents.DamageDivisionDefaults
                    .PromptAsync(_agents[actor], ctx, loyaltyDivSource, loyaltyDivSpec.TotalDamage, divTargets, ct: default)
                    .ConfigureAwait(false);
                stackObject.SetChosenDamageDivision(division);
            }

            _stack.Push(stackObject);
            _eventBus?.Publish(new Majik.Core.Domain.DomainEvents.AbilityActivatedEvent(stackObject));
        }

        var manaActivator = new Majik.Core.Services.ManaAbilityActivator(_eventBus);
        void DispatchManaAbility(Player actor, PriorityAction.ActivateManaAbility ma)
        {
            try
            {
                manaActivator.ActivateManaAbility(ma.Ability, actor);
            }
            catch (InvalidOperationException)
            {
                // Mirror DispatchActivate's posture: swallow validation
                // failures (wrong controller / CanActivate false) so the
                // pump keeps moving instead of tearing down the round.
            }
            catch (Majik.Core.Domain.Exceptions.InvalidPlayerActionException)
            {
                // ManaAbilityActivator's own validation throw — same
                // posture as above.
            }
        }

        var loop = new PriorityLoop(
            players: _players,
            priority: _priorityManager,
            stack: _stack,
            stackResolver: _stackResolver,
            zoneService: _zoneService,
            agents: _agents,
            turnNumberAccessor: () => _currentTurnNumber,
            phaseAccessor: () => _currentPhase,
            // CR 305.2 — every priority round in this turn must consult the
            // same LandDropTracker the driver reset at turn-start; otherwise
            // the per-turn one-land cap is unenforced and a bot proposing
            // PlayLand twice in one main phase succeeds twice. The tracker
            // is optional (null in test harnesses that construct TurnDriver
            // without one), in which case PriorityLoop falls back to its
            // old no-op behaviour.
            landDropTracker: _landDropTracker,
            castDispatcher: DispatchCast,
            activateDispatcher: DispatchActivate,
            loyaltyDispatcher: DispatchLoyalty,
            manaAbilityDispatcher: DispatchManaAbility,
            // Slice 5a — forward server-side auto-pass plumbing into
            // every priority round. All four are null in the legacy
            // bot-vs-bot harnesses (TurnDriver constructed without these
            // params) — PriorityLoop's auto-pass gate is then disabled.
            autoPassPrefsProvider: _autoPassPrefsProvider,
            isPassOnlyDeadWindow: _isPassOnlyDeadWindow,
            // CR 603.3 — agent-aware trigger drain. The driver owns the
            // TriggerManager + the seat agents, so it supplies the async
            // drain the PriorityLoop calls each time a player is about to
            // receive priority. Routing through PutPendingTriggersOnStackAsync
            // (not the sync PutPendingTriggersOnStack PriorityManager used)
            // means any pending TARGETED triggered ability prompts its
            // controller's agent for targets (CR 603.3) before it goes on the
            // stack — emblems, Leyline-of-Lightning-style "deal 1 to any
            // target", Restless-land attack triggers, Valakut, utility-land
            // ETB triggers — instead of silently auto-picking first-eligible.
            // Non-targeted triggers behave exactly as before; APNAP order
            // (CR 603.3b) is preserved by the async drain's controller
            // grouping. Supplying this delegate also flips
            // PriorityManager.SuppressInternalTriggerDrain so the drain
            // happens once, here, not target-lessly inside PriorityManager.
            asyncTriggerDrain: (activePlayerForDrain, drainCtx, drainCt) =>
                _triggerManager.PutPendingTriggersOnStackAsync(
                    activePlayerForDrain, _agents, drainCtx, drainCt),
            // Thread the driver-owned live TurnState into every GameContext the
            // loop builds, so rc.Game.TurnState is non-null at resolution in real
            // games — dynamic-X connive reads per-turn counts off it, and
            // context-aware activation gates see live state.
            turnStateAccessor: () => TurnState,
            // CR 704.1 / 704.3 / 704.4 — check state-based actions in the live
            // priority flow (before a player receives priority AND after each
            // stack object resolves), looping until none apply. The driver owns
            // the StateBasedActions service + the player list, so it supplies
            // the check the loop invokes. Without this, a 0/0 creature (Walking
            // Ballista cast with X=0) or a creature reduced to 0 toughness by a
            // noncombat effect lingered on the battlefield until the next turn
            // boundary instead of dying immediately.
            checkStateBasedActions: () => _sba.CheckStateBasedActionsAsync(
                _players,
                _players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList()),
            spellDefinitions: _spellDefResolver == null ? null : SpellDefinitionFor,
            // LoopSafetyNet trips are published here; GameFacade reports them.
            eventBus: _eventBus,
            castWithoutPayingManaCost: CastWithoutPayingManaCost);

        return loop;
    }

    // CR 601.2c — the definition the cast dispatcher would resolve for a card,
    // memoized per card object and caster: a priority context reads it to see
    // whether a spell's required targets exist, once per prompt per card, and
    // the oracle binder is too slow to rerun that often. Only target requests
    // are read from it; the cast itself resolves its own definition.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ICard, Tuple<Player, Majik.Core.Game.SpellDefinition?>> _definitionMemo = new();

    private readonly HashSet<string> _reportedUnsupportedSpells = new(StringComparer.Ordinal);

    private void ReportUnsupportedSpellOnce(ICard card)
    {
        lock (_reportedUnsupportedSpells)
        {
            if (!_reportedUnsupportedSpells.Add(card.Name)) return;
        }
        EngineDiagnostics.Report(
            new NotSupportedException(SpellSupport.NotSupportedMessage(card)),
            $"cast of {card.Name} reached the dispatcher with no spell definition; the card stays in hand");
    }

    private Majik.Core.Game.SpellDefinition? SpellDefinitionFor(ICard card, Player caster)
    {
        if (_definitionMemo.TryGetValue(card, out var hit) && ReferenceEquals(hit.Item1, caster)) return hit.Item2;
        Majik.Core.Game.SpellDefinition? def;
        try { def = _spellDefResolver!(card, caster, _stack); }
        catch (InvalidOperationException) { def = null; }
        _definitionMemo.AddOrUpdate(card, Tuple.Create(caster, def));
        return def;
    }

    private async Task RunCombat(Player attacker, Player defender, CancellationToken ct)
    {
        var eligibleAttackers = attacker.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            // CR 508.1a / 613.1c — only (effectively) creatures attack. A real
            // Creature qualifies; an animated NON-creature C# instance (a manland
            // — a Land effectively a creature via a Layer-4 grant) does too
            // (deferral animated-noncreature-as-combatant, 4B). A plain land /
            // non-creature permanent is filtered out here.
            .Where(c => c.IsEffectivelyCreature())
            // CR 508.1c / 302.6 — eligible iff untapped AND (no summoning
            // sickness OR has haste). Without the haste check, freshly
            // hasted creatures (Lightning Greaves, Hexdrinker, etc.) would
            // never be offered as attackers.
            .Where(c => !c.IsTapped
                && (!c.HasSummoningSickness || Majik.Core.Combat.CombatAbilities.HasHaste(c)))
            // CR 702.3b — a defender creature can't be declared as an attacker
            // unless an effect lets it attack this turn "as though it didn't
            // have defender" (CR 508.1a relaxation — Nivix Cyclops). Without
            // this filter a Wall would be offered as an attacker.
            .Where(c => !Majik.Core.Combat.CombatAbilities.HasDefender(c)
                || c.CanAttackAsThoughItDidntHaveDefenderThisTurn)
            // CR 508.1c — nor one under a "can't attack" effect (Pacifism,
            // Orim's Chant).
            .Where(c => !Majik.Core.Combat.CombatDeclarationRules.ForbiddenToAttack(c, _continuousEffects))
            .ToList();
        // UX fast-path: if the active player has zero eligible attackers,
        // skip the DeclareAttackers prompt and the per-attacker plumbing
        // entirely. Full Control opts back into prompting (the human asked
        // for every window). Mirrors the "skip combat" affordance shipped
        // by MTG Arena / MTGO. Rules: no attackers declared → no combat
        // damage step would fire anyway (CR 508.2 — empty Attackers list
        // is legal). We do still publish StepStartedEvent for the phase
        // (SetPhase already fired at the caller) so "until end of combat"
        // and step-aware triggers continue to land.
        // CR 800.4j — a turn with no active player has no attacking player.
        var fullControl = !attacker.HasLost && (_autoPassPrefsProvider?.Invoke(attacker)?.FullControl ?? false);
        if (eligibleAttackers.Count == 0 && !fullControl)
        {
            // Still run a priority round on the empty combat step so the
            // defender can react to triggers / play instants (rare but
            // legal — e.g. opponent's Stoneforge Mystic triggers on combat).
            // The auto-pass gate will burn through this on default prefs.
            await PriorityRound(attacker, ct);
            return;
        }

        var ctx = new GameContext(
            attacker, _players, attacker, _currentTurnNumber, _currentPhase, _stack) { RefusesUnimplementedCards = true };

        await _combatFlow.RunCombatAsync(
            attacker, defender,
            _agents[attacker], _agents[defender],
            eligibleAttackers, ctx, ct,
            // CR 508.4 / 509.4 — grant priority WITHIN the declare-attackers and
            // declare-blockers steps. CombatFlow invokes this after attackers
            // (then blockers) are declared and their "attacks"/"blocks" triggers
            // have fired, so the SAME priority-round machinery used everywhere
            // else (PriorityLoop with the agent-aware trigger drain + SBA check)
            // drains those pending triggers onto the stack, resolves them, and
            // lets both players respond — BEFORE combat moves on. Without this,
            // attack/block triggers (Goblin Guide and every "whenever ~ attacks/
            // blocks/becomes blocked" ability) only resolved after combat damage.
            grantStepPriority: (_, roundCt) => PriorityRound(attacker, roundCt),
            // CR 509.1 / 510.1 — the declare-blockers and combat damage steps
            // begin before their turn-based actions.
            enterStep: EnterStep);

        // Priority round after combat damage (CR 510.4 — players get priority).
        await PriorityRound(attacker, ct);
    }

    /// <summary>
    /// CR 514 — the cleanup step. Its turn-based actions (CR 514.1 discard to
    /// maximum hand size, CR 514.2 damage removal and "until end of turn"
    /// expiry) happen first; normally no player then receives priority
    /// (CR 514.3). CR 514.3a — if state-based actions are performed or
    /// triggered abilities are waiting (a discard trigger from the cleanup
    /// discard, for example), they are performed / put on the stack, the
    /// active player gets priority, and once the round ends another cleanup
    /// step follows. The bound guards against an endless loop of cleanup
    /// triggers; real games never get close to it.
    /// </summary>
    private async Task RunCleanupStepsAsync(Player activePlayer, CancellationToken ct)
    {
        const int maxCleanupSteps = 32;
        for (var step = 0; step < maxCleanupSteps; step++)
        {
            SetPhase(StepStateType.Cleanup);
            await DiscardToMaximumHandSizeAsync(activePlayer, ct);
            Cleanup(activePlayer);
            if (GameIsOver()) return;

            var performed = await _sba.CheckStateBasedActionsAsync(
                _players,
                _players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList()).ConfigureAwait(false);
            if (GameIsOver()) return;
            if (!performed && _triggerManager.PendingCount == 0) return;

            // CR 514.3a — players receive priority in this cleanup step (the
            // round puts the waiting triggers on the stack first, CR 603.3).
            await PriorityRound(activePlayer, ct);
            if (GameIsOver()) return;
        }
    }

    /// <summary>
    /// CR 514.1 — the first cleanup action: if the active player's hand holds
    /// more cards than their maximum hand size (CR 402.2: seven, unless an
    /// effect says otherwise), they choose and discard the excess. The choice
    /// is the player's: one prompt for exactly the excess. Each card goes
    /// through <see cref="Majik.Core.Primitives.Fx.DiscardCard"/>, so discard events fire and
    /// madness applies.
    /// </summary>
    private async Task DiscardToMaximumHandSizeAsync(Player active, CancellationToken ct)
    {
        if (Majik.Core.Rules.MaximumHandSize.For(active, _players) is not int max) return;
        var hand = active.Zones.Hand.GetCards().ToList();
        var excess = hand.Count - max;
        if (excess <= 0) return;

        var chosen = new List<ICard>();
        if (_agents.TryGetValue(active, out var agent))
        {
            var ctx = new GameContext(active, _players, active, _currentTurnNumber, _currentPhase, _stack) { RefusesUnimplementedCards = true };
            var request = new ChoiceRequest(
                ChoiceKind.PickN,
                $"Discard {excess} card{(excess == 1 ? "" : "s")} (maximum hand size {max})",
                Min: excess,
                Max: excess,
                Candidates: hand.Cast<object>().ToList(),
                Intent: BotIntent.Discard);
            var picked = await agent.ChooseAsync(ctx, request, ct).ConfigureAwait(false);
            chosen.AddRange(picked.OfType<ICard>().Where(c => hand.Contains(c)).Distinct().Take(excess));
        }
        // An agent that answers short (or none at all): the rest come from the
        // start of the hand, so the hand always ends at the maximum.
        chosen.AddRange(hand.Where(c => !chosen.Contains(c)).Take(excess - chosen.Count));

        foreach (var card in chosen)
        {
            if (card.Zone != ZoneType.Hand) continue;
            Majik.Core.Primitives.Fx.DiscardCard(active, card, wasCost: false, _eventBus);
        }
    }

    private void Cleanup(Player active)
    {
        // 1. Discarding to the maximum hand size (CR 514.1) is done first, by
        // DiscardToMaximumHandSizeAsync, because the active player chooses.

        // 2. Remove damage from creatures.
        //    Also drop any remaining regeneration shields (CR 701.15a /
        //    CR 514.2 — shields are "until end of turn"). Done in the
        //    same battlefield sweep so the EOT pass touches each permanent
        //    once.
        foreach (var permanent in _players.SelectMany(p => p.Zones.Battlefield.GetCards().OfType<Permanent>()))
        {
            // CR 514.2 — damage is removed from every permanent, a creature
            // by class or only while crewed or animated.
            permanent.ClearMarkedDamage();
            // CR 514.2 — "attack as though it didn't have defender this
            // turn" grants (Nivix Cyclops) expire at cleanup.
            permanent.CanAttackAsThoughItDidntHaveDefenderThisTurn = false;
            // CR 514.2 — the per-turn "was dealt damage this turn" flag
            // (Needle Drop etc., CR 120.3) clears alongside marked damage.
            permanent.ClearWasDealtDamageThisTurn();
            permanent.ClearRegenerationShields();
        }

        // 3. Mana pools empty as the step ends (CR 500.4, EndStep).

        // 4. "Until end of turn" continuous effects expire (CR 514.2).
        _continuousEffects?.ExpireEndOfTurn();
        // #4415 — and "this turn" casting restrictions (Orim's Chant).
        Majik.Core.Rules.CastingRestrictions.EndTurn();

        // 5. Per-turn replacement shields (Fog, "prevent next N damage")
        // expire alongside the continuous-effect layer.
        _replacements?.ExpireEndOfTurn();

        // 6. CR 603.7e / CR 514.2 — turn-scoped REPEATING delayed triggers
        // ("until end of turn, whenever X happens, do Y"; e.g. the Beck half
        // of Beck // Call) stop existing once the turn that created them ends.
        _triggerManager.ExpireTurnScopedDelayedTriggers();

        // 7. CR 702.94c — close any miracle window left open this turn (the
        // "you may cast it" permission lasts only until the player would next
        // receive priority; at the granularity this engine models the window
        // is bounded by the turn, so any unused window lapses at cleanup).
        foreach (var card in _players.SelectMany(p => p.Zones.Hand.GetCards()).OfType<Card>())
        {
            if (card.RuntimeMiracleCost != null)
            {
                card.ClearRuntimeMiracle();
            }
        }
    }
}
