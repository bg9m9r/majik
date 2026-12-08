using Majik.Core.Abilities;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Domain.ValueObjects;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>
/// Manages priority passing between players.
/// Implements Magic: The Gathering priority rules (Rule 117).
/// </summary>
public class PriorityManager
{
    private readonly Func<IReadOnlyList<Player>> _roster;
    private List<Player>? _seats;
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly IEventBus? _eventBus;
    private readonly TriggerManager? _triggerManager;
    private Player? _activePlayer;

    /// <summary>Null until priority is first given, and after <see cref="Reset"/>.</summary>
    private PriorityState? _state;

    /// <summary>
    /// When <see langword="true"/>, this manager's own SYNCHRONOUS
    /// trigger-drain (<see cref="DrainPendingTriggers"/>) is suppressed
    /// because an async, agent-aware driver (<see cref="PriorityLoop"/>) is
    /// draining the pending triggers via
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/> instead.
    /// <para>
    /// The sync drain (<see cref="TriggerManager.PutPendingTriggersOnStack"/>)
    /// does NOT collect targets, so on the live game path it auto-picks
    /// first-eligible for every targeted trigger (CR 603.3 says targets are
    /// chosen as the ability is put on the stack). <see cref="PriorityLoop"/>
    /// flips this flag so the drain happens exactly once — on the async path,
    /// where the controller's agent is prompted for targets — at the same
    /// logical moment the sync drain fired (a player is about to receive
    /// priority; APNAP order CR 603.3b is preserved by the async drain's own
    /// controller grouping).
    /// </para>
    /// <para>
    /// Defaults to <see langword="false"/> so unit harnesses that drive
    /// <see cref="PriorityManager"/> directly (no PriorityLoop) keep the
    /// built-in drain — behaviour-preserving for those callers.
    /// </para>
    /// </summary>
    public bool SuppressInternalTriggerDrain { get; set; }

    /// <summary>
    /// The player who currently has priority.
    /// </summary>
    public Player? CurrentPlayer => _state?.CurrentPlayer;

    /// <summary>
    /// Whether all players have passed in succession.
    /// </summary>
    public bool AllPlayersPassed => _state?.AllPlayersPassed ?? false;

    /// <summary>
    /// CR 117.1 / 117.5 — the player the engine is waiting on for a priority
    /// decision RIGHT NOW, or null while the engine is doing anything else
    /// (checking SBAs and putting triggers on the stack before priority is
    /// granted, applying the chosen action, resolving, between steps).
    /// Narrower than <see cref="CurrentPlayer"/>, which names the next holder
    /// as soon as priority moves (before CR 117.5's SBA / trigger work).
    /// </summary>
    public Player? DecidingPlayer { get; private set; }

    /// <summary>Raised when <see cref="DecidingPlayer"/> changes. A plain
    /// callback (not a bus event), raised on the engine flow.</summary>
    public event Action<Player?>? DecidingPlayerChanged;

    /// <summary>Mark the start / end of a priority decision (PriorityLoop).</summary>
    internal void SetDecidingPlayer(Player? player)
    {
        if (ReferenceEquals(DecidingPlayer, player)) return;
        DecidingPlayer = player;
        var handlers = DecidingPlayerChanged;
        if (handlers is null) return;
        // An observer is not part of the rules: one that throws must neither
        // escape into the priority loop (where, raised from its finally, it would
        // also replace the agent's own exception) nor starve the others.
        foreach (Action<Player?> handler in handlers.GetInvocationList())
        {
            try { handler(player); }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Majik engine: DecidingPlayerChanged observer threw: {ex}");
            }
        }
    }

    public PriorityManager(
        List<Player> players,
        Majik.Core.Stack.Stack stack,
        IEventBus? eventBus = null,
        TriggerManager? triggerManager = null)
        : this(() => players, stack, eventBus, triggerManager)
    {
        if (players == null || players.Count < 2)
        {
            throw new ArgumentException("PriorityManager requires at least 2 players", nameof(players));
        }
    }

    /// <summary>
    /// Priority between the players <paramref name="roster"/> names: the
    /// roster of a game's services, which a simulated copy fills only after its
    /// services are composed (<see cref="GameBuilder"/>). It is read when
    /// priority is first used, and the seating does not change after that.
    /// </summary>
    internal PriorityManager(
        Func<IReadOnlyList<Player>> roster,
        Majik.Core.Stack.Stack stack,
        IEventBus? eventBus,
        TriggerManager? triggerManager)
    {
        _roster = roster ?? throw new ArgumentNullException(nameof(roster));
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _eventBus = eventBus;
        _triggerManager = triggerManager;
    }

    private List<Player> Seats
    {
        get
        {
            if (_seats is not null) return _seats;
            var seated = _roster().ToList();
            // Fewer than two is not a seating yet (a copy still being built, a
            // detached game): read again next time.
            if (seated.Count >= 2) _seats = seated;
            return seated;
        }
    }

    /// <summary>
    /// Initialize priority for a new phase or step.
    /// Active player receives priority first (Rule 117.3a).
    /// </summary>
    public void InitializeForPhase(Player activePlayer)
    {
        if (activePlayer == null)
        {
            throw new ArgumentNullException(nameof(activePlayer));
        }

        if (!Seats.Contains(activePlayer))
        {
            throw new InvalidGameStateException($"Player {activePlayer.Name} is not in the game");
        }

        _activePlayer = activePlayer;
        DrainPendingTriggers();
        // CR 800.4j — a turn whose player has left the game has no active
        // player: where they would receive priority, the next player in turn
        // order does. CR 117.4 — a round is the players in the game, read as
        // it starts; with fewer than two the game is over and nobody is asked.
        var first = activePlayer.HasLost ? Game.NextInTurnOrder(Seats, activePlayer) ?? activePlayer : activePlayer;
        _state = PriorityState.Initial(first, RoundSize());

        _eventBus?.Publish(new PriorityReceivedEvent(first));
    }

    /// <summary>How many players a round is passed around: those still in the
    /// game (CR 800.4). A game that is over (fewer than two) keeps its seats.</summary>
    private int RoundSize()
    {
        var seats = Seats;
        var inGame = seats.Count(p => !p.HasLost);
        return inGame >= 2 ? inGame : seats.Count;
    }

    /// <summary>
    /// CR 800.4a — <paramref name="player"/> has left the game in the middle of
    /// a round: they are not in it any more. If they had priority, it passes
    /// to the next player in turn order who is still in the game. A pass they
    /// had made no longer counts; the passes the other players made stand, so
    /// the round still ends when all of them have passed in succession
    /// (CR 117.4).
    /// </summary>
    internal void PlayerLeft(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (_state?.CurrentPlayer is not { } current) return;
        var seats = Seats;
        if (!seats.Contains(player)) return;

        // The players who have passed are the PassCount players before the
        // holder, in the round as it was (the players in the game, and the
        // one who has just left).
        var round = seats.Where(p => !p.HasLost || ReferenceEquals(p, player)).ToList();
        var holderAt = round.FindIndex(p => ReferenceEquals(p, current));
        var hadPassed = false;
        for (var back = 1; back <= _state.PassCount && back < round.Count && holderAt >= 0; back++)
        {
            var passer = round[((holderAt - back) % round.Count + round.Count) % round.Count];
            if (ReferenceEquals(passer, player)) hadPassed = true;
        }

        var size = RoundSize();
        var passes = Math.Min(hadPassed ? _state.PassCount - 1 : _state.PassCount, size);
        var holder = ReferenceEquals(current, player) ? Game.NextInTurnOrder(seats, player) : current;
        _state = PriorityState.Resume(holder, _state.ActivePlayer, passes, size);
        if (holder is not null && !ReferenceEquals(holder, current))
        {
            _eventBus?.Publish(new PriorityReceivedEvent(holder));
        }
    }

    /// <summary>
    /// Give priority to a specific player.
    /// </summary>
    public void GivePriority(Player player)
    {
        if (player == null)
        {
            throw new ArgumentNullException(nameof(player));
        }

        if (!Seats.Contains(player))
        {
            throw new InvalidGameStateException($"Player {player.Name} is not in the game");
        }

        _state = (_state ?? PriorityState.Reset(RoundSize())).WithCurrentPlayer(player);

        _eventBus?.Publish(new PriorityReceivedEvent(player));
    }

    /// <summary>
    /// Pass priority to the next player.
    /// </summary>
    public void PassPriority()
    {
        if (_state?.CurrentPlayer == null)
        {
            throw new InvalidGameStateException("Cannot pass priority: no current player");
        }

        var passingPlayer = _state.CurrentPlayer;
        _state = _state.WithPassIncremented();

        _eventBus?.Publish(new PriorityPassedEvent(passingPlayer));

        // If all players have passed, check if we can resolve stack or end phase
        if (_state.AllPlayersPassed)
        {
            _eventBus?.Publish(new AllPlayersPassedEvent(_stack.IsEmpty));
            return;
        }

        // Move to the next player in turn order (CR 117.3d) who is still in
        // the game (CR 800.4a).
        var seats = Seats;
        var nextPlayer = Game.NextInTurnOrder(seats, _state.CurrentPlayer!)
            ?? seats[(seats.IndexOf(_state.CurrentPlayer!) + 1) % seats.Count];

        DrainPendingTriggers();
        _state = _state.WithCurrentPlayerKeepPassCount(nextPlayer);
        _eventBus?.Publish(new PriorityReceivedEvent(nextPlayer));
    }

    private void DrainPendingTriggers()
    {
        // CR 603.3 — when an async, agent-aware driver (PriorityLoop) owns the
        // drain, it puts pending triggers on the stack via the async path
        // (collecting the controller's targets first). Suppress the sync drain
        // here so triggers aren't drained twice — and, more importantly, aren't
        // drained target-lessly (first-eligible auto-pick) on the live path.
        if (SuppressInternalTriggerDrain)
        {
            return;
        }

        if (_triggerManager == null || _activePlayer == null)
        {
            return;
        }

        _triggerManager.PutPendingTriggersOnStack(_activePlayer);
    }

    /// <summary>
    /// Hold priority (player keeps priority after casting/activating).
    /// Rule 117.3c: Player receives priority after casting/activating.
    /// </summary>
    public void HoldPriority()
    {
        if (_state?.CurrentPlayer == null)
        {
            throw new InvalidGameStateException("Cannot hold priority: no current player");
        }

        _state = _state.WithPassReset();
        // Player keeps priority (no change to CurrentPlayer)
    }

    /// <summary>
    /// Check if the current phase can end.
    /// Phase can end if stack is empty and all players have passed (Rule 117.4).
    /// </summary>
    public bool CanEndPhase()
    {
        return _stack.IsEmpty && AllPlayersPassed;
    }

    /// <summary>
    /// Get the next player in priority order (APNAP).
    /// </summary>
    public Player? GetNextPlayer()
    {
        if (_state?.CurrentPlayer == null)
        {
            return _state?.ActivePlayer;
        }

        var seats = Seats;
        var currentIndex = seats.IndexOf(_state.CurrentPlayer);
        var nextIndex = (currentIndex + 1) % seats.Count;
        return seats[nextIndex];
    }

    /// <summary>
    /// Reset priority state (for new phase/step).
    /// </summary>
    public void Reset()
    {
        _state = null;
    }
}
