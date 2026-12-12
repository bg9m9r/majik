using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Game;

// CR 104.5, 800.4 — leaving the game. One procedure, the only way a player
// stops being in the game: a state-based loss, an effect, a concession, a draw.
public sealed partial class Game
{
    // Written on the game's flow, and by the one concession that ends the game
    // (ConcedeEndingTheGame, any thread): read and written under its own lock.
    private readonly List<Departure> _departures = new();
    private readonly record struct Request(int Seat, LeaveReason Reason, TaskCompletionSource Applied);
    private readonly Queue<Request> _concessions = new();
    private TaskCompletionSource?[]? _requested;
    // Outermost lock for input, before any remote's seat lock. Never hold
    // across cleanup, event publication, prompt delivery or an await.
    internal object InputGate => _concessions;
    internal DeparturePoint LastDeparturePoint { get; private set; }
    internal Func<DeparturePoint, int, bool>? ReplayDeparture { get; set; }
    internal Action? WakeDeparture { get; set; }
    internal Action? BeginIdle { get; set; }
    internal Action? EndIdle { get; set; }
    internal Action<DepartureInput>? RecordDeparture { get; set; }
    private TaskCompletionSource? _entryConcession;

    /// <summary>The number of the turn in progress; 0 before the first turn.
    /// Set by the turn as it begins.</summary>
    public int TurnNumber { get; internal set; }

    /// <summary>Every player who has left the game, in the order they left.</summary>
    public IReadOnlyList<Departure> Departures
    {
        get { lock (_departures) return _departures.ToList(); }
    }

    /// <summary>
    /// CR 104.2a — the result of the game as it stands: every player, how and
    /// on which turn they left, and the winner once every other player has
    /// left. Read at any time; final once the game is over.
    /// </summary>
    public GameStanding Standing => GameStanding.Of(Players, Departures);

    /// <summary>The players still in the game, in seat order.</summary>
    public IReadOnlyList<Player> PlayersInGame => Players.Where(p => !p.HasLost).ToList();

    /// <summary>
    /// CR 800.4a, 800.4h, 800.4j — the next player in turn order after
    /// <paramref name="player"/> who is still in the game; null when nobody
    /// else is. <paramref name="player"/> may have left the game.
    /// </summary>
    public Player? NextInTurnOrder(Player player) => NextInTurnOrder(Players, player);

    /// <summary><see cref="NextInTurnOrder(Player)"/> over a seat list.</summary>
    internal static Player? NextInTurnOrder(IReadOnlyList<Player> seats, Player player)
    {
        var at = -1;
        for (var i = 0; i < seats.Count && at < 0; i++)
        {
            if (ReferenceEquals(seats[i], player)) at = i;
        }
        // A player of no seat here: from the first seat on.
        for (var step = at < 0 ? 0 : 1; step < seats.Count; step++)
        {
            var next = seats[(Math.Max(at, 0) + step) % seats.Count];
            if (!next.HasLost) return next;
        }
        return null;
    }

    /// <summary><see cref="Leave(IReadOnlyList{Player}, LeaveReason)"/> for one player.</summary>
    public void Leave(Player player, LeaveReason reason)
    {
        ArgumentNullException.ThrowIfNull(player);
        Leave(new[] { player }, reason);
    }

    /// <summary>
    /// CR 104.5, 800.4a — <paramref name="players"/> leave the game, at the
    /// same time. The only way a player stops being in the game: a state-based
    /// loss (CR 704.5a-c, 704.6c), an effect (CR 104.3e), a concession
    /// (CR 104.3a) and a draw (CR 104.4) all come here. It is not a state-based
    /// action: it happens at once.
    ///
    /// <para>If fewer than two players are left, the game is over in the same
    /// instant (CR 104.1, 104.2a) and nothing else is done: a two-player game
    /// ends exactly as it did before a game could go on.</para>
    ///
    /// <para>Otherwise the game goes on (CR 800.4) and, for each leaving
    /// player, in the order CR 800.4a gives:</para>
    /// <list type="number">
    /// <item>every object the player owns leaves the game
    /// (<see cref="Services.ZoneService.RemoveFromGame"/>);</item>
    /// <item>every effect that gives the player control of an object or of a
    /// player ends;</item>
    /// <item>every object on the stack the player controls that is not
    /// represented by a card (an ability, a copy of a spell) ceases to
    /// exist;</item>
    /// <item>every object the player still controls is exiled;</item>
    /// <item>if the player had priority, it passes to the next player in turn
    /// order who is still in the game.</item>
    /// </list>
    /// <para>The effects the player's resolved spells and abilities made stay:
    /// CR 800.4a ends only those that give the player control, and CR 800.4m
    /// makes their "until your next turn" effects last until that turn would
    /// have begun.</para>
    ///
    /// <para>A <see cref="PlayerLostEvent"/> for each player is published
    /// afterwards (CR 603.9).</para>
    /// </summary>
    public void Leave(IReadOnlyList<Player> players, LeaveReason reason)
    {
        ArgumentNullException.ThrowIfNull(players);
        FinishLeave(Record(players, reason), reason);
    }

    private void FinishLeave(IReadOnlyList<Player> leaving, LeaveReason reason)
    {
        if (leaving.Count == 0) return;

        // CR 104.2a — the last player in the game wins at once, and with
        // nobody left it is a draw (CR 104.4a): the game has ended (CR 104.1).
        if (Players.Count(p => !p.HasLost) >= 2)
        {
            using var scope = EnterRegistryScope();
            foreach (var player in leaving) PerformLeave(player);
        }

        foreach (var player in leaving)
        {
            Services.EventBus.Publish(new PlayerLostEvent(player, reason, TurnNumber));
        }
    }

    /// <summary>
    /// <see cref="Leave(IReadOnlyList{Player}, LeaveReason)"/> for players who
    /// may be of no game (services assembled by hand): those are flagged and
    /// their loss is published on <paramref name="busWithoutAGame"/>.
    /// </summary>
    internal static void LeaveTheirGame(
        IReadOnlyList<Player> players, LeaveReason reason, IEventBus? busWithoutAGame)
    {
        foreach (var seated in players.Where(p => p.Game is not null).GroupBy(p => p.Game!))
        {
            seated.Key.Leave(seated.ToList(), reason);
        }
        foreach (var player in players.Where(p => p.Game is null && !p.HasLost).ToList())
        {
            player.HasLost = true;
            busWithoutAGame?.Publish(new PlayerLostEvent(player, reason));
        }
    }

    /// <summary>Those of <paramref name="players"/> still in the game have
    /// left it, at the same time; returns them.</summary>
    private IReadOnlyList<Player> Record(IReadOnlyList<Player> players, LeaveReason reason)
    {
        foreach (var player in players) RequireSeated(player);
        lock (_departures)
        {
            var leaving = players.Where(p => !p.HasLost).Distinct().ToList();
            var order = _departures.Count == 0 ? 1 : _departures[^1].Order + 1;
            foreach (var player in leaving)
            {
                player.HasLost = true;
                _departures.Add(new Departure(player, reason, TurnNumber, order));
            }
            return leaving;
        }
    }

    /// <summary>CR 732.1, 800.4a — the game is as it was before a payment during which
    /// <paramref name="player"/> left it: their objects leave this game. Their departure is
    /// recorded and announced already, and priority has passed from them. Of the
    /// <paramref name="spells"/> on the stack then, the ones they cast have left it.</summary>
    internal void LeaveAsItWas(Player player, IReadOnlyList<Spell> spells)
    {
        using var scope = EnterRegistryScope();
        LeaveWithEverything(player);
        using var together = Services.Zones.Simultaneously();
        foreach (var spell in spells)
            if (!spell.IsCopy && ReferenceEquals(spell.Controller, player) && spell.Card.Zone == ZoneType.Stack)
                Services.Zones.MoveCard(spell.Card, ZoneType.Stack, ZoneType.Exile);
    }

    private void PerformLeave(Player player)
    {
        LeaveWithEverything(player);

        // 5. Priority: the next player in turn order who is still in the game.
        Services.Priority.PlayerLeft(player);
    }

    // CR 800.4a, steps 1 to 4 in its order.
    private void LeaveWithEverything(Player player)
    {
        var stack = Services.Stack;

        // 1. All objects the player owns leave the game: their cards and tokens
        //    in every zone (the battlefield of whoever controls them included),
        //    their spells on the stack, their emblems. A sideboard is outside
        //    the game already (CR 400.11a).
        foreach (var spell in stack.GetAll().OfType<Spell>()
                     .Where(s => !s.IsCopy && ReferenceEquals(s.Card.Owner, player)).ToList())
        {
            stack.Remove(spell);
        }
        var owned = new List<Card>();
        foreach (var seat in Players)
        {
            foreach (var zone in InGameZones)
            {
                owned.AddRange(seat.Zones.GetZone(zone).CardsView.OfType<Card>()
                    .Where(c => ReferenceEquals(c.Owner, player)));
            }
        }
        // CR 603.6c — a permanent that leaves the game leaves the battlefield:
        // abilities that see it leave trigger (the player's own are dropped in
        // step 3), and what lasted "until it leaves the battlefield" ends
        // (CR 610.3). Their cards' abilities are bound until then.
        Services.Zones.RemoveFromGame(owned);
        foreach (var card in owned) Services.Triggers.UnbindCard(card);
        using (Services.Effects.ChangeTogether())
        {
            foreach (var emblem in player.RemoveEmblems())
            {
                foreach (var ability in emblem.Abilities.OfType<ITriggeredAbility>())
                {
                    Services.Triggers.UnregisterTriggeredAbility(ability);
                }
                foreach (var effect in emblem.Effects)
                {
                    if (effect is ContinuousEffect continuous) Services.Effects.Unregister(continuous);
                    else (effect as IDisposable)?.Dispose();
                }
            }
        }

        // 2. Effects that give the player control of objects or players end.
        Services.Effects.EndControlGivenTo(player);
        Services.ControlPlayers.PlayerLeft(player);

        // 3. Objects on the stack the player controls that no card represents
        //    cease to exist: abilities and copies of spells. The abilities of
        //    theirs that have triggered but are not on the stack yet, and their
        //    delayed triggered abilities, will never be put there (CR 800.4d).
        foreach (var ceasing in stack.GetAll()
                     .Where(o => ReferenceEquals(o.Controller, player) && o is not Spell { IsCopy: false }).ToList())
        {
            stack.Remove(ceasing);
        }
        Services.Triggers.PlayerLeft(player);

        // 4. Anything the player still controls is exiled: a permanent another
        //    player owns that entered under their control, a spell of another
        //    player's card they cast.
        foreach (var spell in stack.GetAll().OfType<Spell>()
                     .Where(s => ReferenceEquals(s.Controller, player)).ToList())
        {
            stack.Remove(spell);
            if (spell.Card.Zone == ZoneType.Stack) Services.Zones.MoveCard(spell.Card, ZoneType.Stack, ZoneType.Exile);
        }
        // A player's battlefield is what they control (CR 110.2).
        foreach (var permanent in player.Zones.Battlefield.CardsView.OfType<Permanent>().ToList())
        {
            if (permanent.Zone == ZoneType.Battlefield)
                Services.Zones.MoveCard(permanent, ZoneType.Battlefield, ZoneType.Exile);
        }
    }

    private static readonly ZoneType[] InGameZones =
        Enum.GetValues<ZoneType>().Where(z => z is not (ZoneType.None or ZoneType.Sideboard)).ToArray();

    // ── Conceding (CR 104.3a) ───────────────────────────────────────────

    /// <summary>
    /// CR 104.3a — <paramref name="player"/> concedes while the game is being
    /// run on another flow. A player may concede at any time; the game takes it
    /// up the next time it checks its state (before a player would receive
    /// priority, CR 117.5, and wherever state-based actions are checked), so
    /// that the player leaves between two game actions and never in the middle
    /// of one. Safe to call from any thread. The task completes once the player
    /// has left the game.
    /// </summary>
    public Task ConcedeWhenNextChecked(Player player) => QueueDeparture(player, LeaveReason.Conceded);

    internal Task QueueDeparture(Player player, LeaveReason reason)
    {
        RequireSeated(player);
        var seat = 0;
        while (!ReferenceEquals(Players[seat], player)) seat++;
        TaskCompletionSource applied;
        lock (InputGate)
        {
            // Keep the request through PlayerLost and immediate returns. A
            // reentrant duplicate joins exactly the same completion.
            if (_requested?[seat] is { } pending) return pending.Task;
            if (player.HasLost || _fixed || Players.Count(p => !p.HasLost) < 2) return Task.CompletedTask;
            _requested ??= new TaskCompletionSource?[Players.Count];
            _requested[seat] = applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _concessions.Enqueue(new(seat, reason, applied));
            // RunContinuationsAsynchronously ensures no preparation runs here.
            _entryConcession?.TrySetResult();
            _entryConcession = null;
        }
        return applied.Task;
    }

    /// <summary>
    /// CR 104.3a, 104.2a — <paramref name="player"/> concedes a game that this
    /// ends: at most one other player is in it. They have left it from this
    /// instant, and nothing else is done, because the game is over; that is why
    /// this one may be called from any thread while the game runs. Nothing is
    /// announced: the caller publishes the <see cref="PlayerLostEvent"/> once
    /// the game's flow has stopped. False, and nothing changes, when the player
    /// has left already or two or more others would stay
    /// (<see cref="ConcedeWhenNextChecked"/> is for that).
    /// </summary>
    internal bool ConcedeEndingTheGame(Player player)
    {
        RequireSeated(player);
        lock (_departures)
        {
            if (player.HasLost) return false;
            if (Players.Count(p => !p.HasLost && !ReferenceEquals(p, player)) > 1) return false;
            return Record(new[] { player }, LeaveReason.Conceded).Count == 1;
        }
    }

    /// <summary>
    /// The game's flow has stopped with concessions still waiting: a game that
    /// two or more players are in takes them up now; in a game that is over
    /// they change nothing (CR 104.3a concedes a game in progress). Called on
    /// the game's flow, or with no flow running.
    /// </summary>
    internal ValueTask<bool> SettleConcessionsAsync() =>
        TakeUpConcessionsAsync(DepartureBoundary.Settlement);

    public bool HasPendingConcession
    {
        get { lock (InputGate) return _concessions.Count > 0; }
    }

    internal Task WaitForEntryConcession()
    {
        lock (InputGate)
            return _concessions.Count != 0 ? Task.CompletedTask
                : (_entryConcession ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    // Reserve these points even before the corresponding procedure owns
    // retries. Moving an existing drain into an unprepared procedure would
    // let it use an offer made against the old board.
    // Caller holds InputGate. Count both points of an attempt under one
    // lock and check the queue in the same critical section as its ordinal.
    private DeparturePoint AdvanceCheckpoint(DepartureBoundary boundary, int attempt = 0,
        DeparturePhase phase = DeparturePhase.Drain) =>
        LastDeparturePoint = new(LastDeparturePoint.Ordinal + 1, boundary, attempt, phase);

    internal DeparturePoint Checkpoint(DepartureBoundary boundary)
    {
        lock (InputGate)
        {
            var point = AdvanceCheckpoint(boundary);
            if (boundary == DepartureBoundary.Entry) ReplayDeparture?.Invoke(point, 0);
            return point;
        }
    }

    internal void BeginDecisionAttempt(int attempt, DeparturePhase phase)
    {
        lock (InputGate)
        {
            AdvanceCheckpoint(DepartureBoundary.Decision, attempt, DeparturePhase.BeforeOffer);
            AdvanceCheckpoint(DepartureBoundary.Decision, attempt, phase);
        }
    }

    internal ValueTask<bool> TakeUpConcessionsAsync(DepartureBoundary boundary, CancellationToken ct = default)
    {
        DeparturePoint point;
        lock (InputGate)
        {
            point = AdvanceCheckpoint(boundary);
            ReplayDeparture?.Invoke(point, 0);
            if (_concessions.Count == 0) return new(false);
        }
        return DrainDeparturesAsync(point, ct);
    }

    // CR 104.1, 104.2a, 800.4a. Once a winner exists, settle the remaining
    // waiters without recording or applying another loss.
    internal async ValueTask<bool> DrainDeparturesAsync(DeparturePoint point, CancellationToken ct)
    {
        using var scope = point.Boundary is DepartureBoundary.PreStart or DepartureBoundary.Settlement
            ? EnterRegistryScope() : null;
        var order = 0;
        while (true)
        {
            Request request;
            lock (InputGate)
            {
                if (order > 0) ReplayDeparture?.Invoke(point, order);
                if (!_concessions.TryDequeue(out request)) return order != 0;
            }
            try
            {
                var player = Players[request.Seat];
                IReadOnlyList<Player> leaving = [];
                lock (InputGate)
                {
                    lock (_departures)
                    {
                        if (!player.HasLost && Players.Count(p => !p.HasLost) >= 2)
                            leaving = Record([player], request.Reason);
                    }
                    if (leaving.Count != 0)
                    {
                        RecordDeparture?.Invoke(new(request.Seat, request.Reason, point, order));
                        order++;
                    }
                }
                if (leaving.Count != 0)
                {
                    FinishLeave(leaving, request.Reason);
                    if (Players.Count(p => !p.HasLost) >= 2)
                        await Services.Triggers.DrainReturnsAsync(ct: ct).ConfigureAwait(false);
                }
                request.Applied.TrySetResult();
            }
            catch (Exception error)
            {
                request.Applied.TrySetException(error);
                throw;
            }
            finally
            {
                lock (InputGate) _requested![request.Seat] = null;
            }
        }
    }
}
