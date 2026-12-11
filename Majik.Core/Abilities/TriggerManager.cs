using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// Service for managing triggered abilities (Rule 603).
///
/// Responsibilities:
///   - Track which triggered abilities are currently "active" (their source is in
///     one of the ability's ActiveZones).
///   - Listen to every game event and queue any ability whose condition matches.
///   - Drain the pending queue onto the stack in APNAP order the next time a
///     player would receive priority (Rule 603.3).
///
/// Two registration paths:
///   - <see cref="RegisterTriggeredAbility"/> / <see cref="UnregisterTriggeredAbility"/>:
///     explicit, for callers that manage lifecycle themselves (e.g. delayed triggers).
///   - <see cref="BindCard"/>: zone-driven; the manager subscribes to
///     <see cref="CardMovedEvent"/> and registers/unregisters the card's triggered
///     abilities as it moves into/out of their ActiveZones (Rule 603.6a).
/// </summary>
public class TriggerManager
{
    private readonly HashSet<ITriggeredAbility> _abilities = new();

    /// <summary>Registered triggered abilities (the card-build double-registration
    /// guard compares counts, #3654 stage 1).</summary>
    public int RegisteredCount => _abilities.Count;
    // Rule 603.10a. A move can hold this immutable membership while the live registrations change.
    internal ITriggeredAbility[] GrantedTriggers { get; private set; } = [];

    internal void RegisterGrantedTrigger(ITriggeredAbility ability)
    {
        RegisterTriggeredAbility(ability);
        if (!GrantedTriggers.Contains(ability)) GrantedTriggers = [.. GrantedTriggers, ability];
    }

    private readonly List<ITriggeredAbility> _pending = new();
    private readonly HashSet<ICard> _boundCards = new();

    // Cached snapshot of _abilities for the evaluation loops. Rebuilt lazily
    // when _abilitiesDirty is set by any mutator of _abilities. The loops
    // capture this array BEFORE iterating, so a registration/unregistration
    // performed mid-loop marks the snapshot dirty for the NEXT event but does
    // not affect the in-flight loop — exactly reproducing the old
    // `_abilities.ToList()` snapshot-per-call semantics with zero allocation
    // on the steady-state hot path (snapshot reused while membership is
    // stable).
    private TappedForManaAbility[] _tappedMana = [];
    private ManaAddedAbility[] _addedMana = [];

    internal Func<ManaFiring, ValueObjects.ManaCost>? ChooseManaForSynchronousEffect { get; set; }
    private ITriggeredAbility[] _abilitiesSnapshot = Array.Empty<ITriggeredAbility>();
    private bool _abilitiesDirty = true;
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly IEventBus? _eventBus;
    private readonly Action<GameEvent>? _globalHandler;

    /// <summary>
    /// Number of active Torpor Orb-like effects suppressing creature ETB triggers.
    /// CR 603.3 — when &gt; 0, triggered abilities whose trigger event is a
    /// creature entering the battlefield are not added to the pending queue.
    /// Increment when such a permanent enters the battlefield;
    /// decrement when it leaves. See <see cref="Effects.TorporOrbStaticEffect"/>.
    /// </summary>
    public int CreatureEtbTriggerSuppressionCount { get; set; }
    private readonly List<(object Token, Func<ITriggeredAbility, bool> Suppressed)> _sourceSuppressions = new();

    /// <summary>
    /// CR 305.7 / 113.10 — suppress the triggered abilities of every source
    /// <paramref name="suppressed"/> matches (a land that has lost the
    /// abilities from its rules text under Blood Moon). Checked when an
    /// ability would trigger. Remove with <see cref="RemoveSourceSuppression"/>.
    /// </summary>
    public void AddSourceSuppression(object token, Func<object?, bool> suppressed)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(suppressed);
        AddAbilitySuppression(token, a => suppressed(a.Source));
    }

    internal void AddAbilitySuppression(object token, Func<ITriggeredAbility, bool> suppressed) =>
        _sourceSuppressions.Add((token, suppressed));

    public void RemoveSourceSuppression(object token) =>
        _sourceSuppressions.RemoveAll(e => ReferenceEquals(e.Token, token));

    /// <summary>Source suppressions in force (guard tests).</summary>
    internal int SourceSuppressionCount => _sourceSuppressions.Count;

    public TriggerManager(Majik.Core.Stack.Stack stack, IEventBus? eventBus = null)
    {
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _eventBus = eventBus;

        if (_eventBus != null)
        {
            _globalHandler = OnAnyEvent;
            _eventBus.SubscribeAll(_globalHandler);
        }
    }

    public int PendingCount => _pending.Count;

    /// <summary>The Siege defeat abilities of <paramref name="source"/> still waiting for the
    /// stack, for a copy of its game.</summary>
    internal void CarryWaitingDefeatsFrom(TriggerManager source, Func<TriggeredAbility, TriggeredAbility> rebind) =>
        _pending.AddRange(source._pending.Where(Services.SiegeDefeat.Is).Select(waiting => rebind((TriggeredAbility)waiting)));

    // CR 704.5v, 714.4. Pending firings count before they are placed on the stack.
    internal bool HasUnresolvedAbility(ObjectRef source, Func<TriggeredAbility, bool>? filter = null)
    {
        bool Matches(Majik.Core.Stack.IStackObject item) => item is TriggeredAbility
            { SourceObject: { } origin } ability && origin == source && (filter is null || filter(ability));
        return _pending.Any(Matches) || _stack.GetAll().Any(Matches);
    }

    /// <summary>The abilities that triggered since <see cref="PendingCount"/>
    /// was <paramref name="mark"/> and wait for the stack.</summary>
    internal IReadOnlyList<ITriggeredAbility> QueuedSince(int mark) => _pending.Skip(mark).ToList();

    /// <summary>CR 732.1 — "No abilities trigger ... as a result of an undone
    /// action": these firings are not put on the stack.</summary>
    internal void Withdraw(IReadOnlyList<ITriggeredAbility> firings)
    {
        for (var i = firings.Count - 1; i >= 0; i--)
        {
            var at = _pending.FindLastIndex(t => ReferenceEquals(t, firings[i]));
            if (at < 0) continue;
            _pending.RemoveAt(at);
            (firings[i] as TriggeredAbility)?.ForgetLatestFiring();
        }
    }

    /// <summary>
    /// CR 732.1 — the action returned undoes what has triggered, what is owed (CR 610.3) and
    /// which delayed abilities have been used up since now. The cards are back already.
    /// </summary>
    internal Action<IEnumerable<ICard>> RememberForReversal()
    {
        var waiting = _pending.ToList();
        var delayed = _abilities.OfType<DelayedTriggeredAbility>().ToList();
        return restored =>
        {
            // A player who left meanwhile took theirs out (CR 800.4d); the order of the rest stands.
            var still = 0;
            foreach (var ability in waiting)
                if (still < _pending.Count && ReferenceEquals(_pending[still], ability)) still++;
            Withdraw(QueuedSince(still));
            _returns.Clear();
            foreach (var ability in delayed) AddAbility(ability);
            foreach (var card in restored)
                if (_boundCards.Contains(card)) SyncCardRegistration(card);
        };
    }

    public bool IsRegistered(ITriggeredAbility ability) => _abilities.Contains(ability);

    /// <summary>Add to the registered set, marking the snapshot dirty if membership changed.</summary>
    private void AddAbility(ITriggeredAbility ability)
    {
        if (!_abilities.Add(ability)) return;
        _abilitiesDirty = true;
        if (ability.Condition is IAbilityTriggeredCondition) _onAnotherTriggering++;
    }

    /// <summary>Remove from the registered set, marking the snapshot dirty if membership changed.</summary>
    private bool RemoveAbility(ITriggeredAbility ability)
    {
        if (_abilities.Remove(ability))
        {
            if (GrantedTriggers.Contains(ability)) GrantedTriggers = GrantedTriggers.Where(a => a != ability).ToArray();
            _abilitiesDirty = true;
            if (ability.Condition is IAbilityTriggeredCondition) _onAnotherTriggering--;
            return true;
        }
        return false;
    }

    /// <summary>Rebuild the cached snapshot if a mutator marked it dirty since the last capture.</summary>
    private ITriggeredAbility[] AbilitiesSnapshot()
    {
        if (_abilitiesDirty)
        {
            _abilitiesSnapshot = _abilities.Count == 0
                ? Array.Empty<ITriggeredAbility>()
                : _abilities.ToArray();
            _tappedMana = _abilitiesSnapshot.OfType<TappedForManaAbility>().ToArray();
            _addedMana = _abilitiesSnapshot.OfType<ManaAddedAbility>().ToArray();
            _abilitiesDirty = false;
        }
        return _abilitiesSnapshot;
    }

    /// <summary>
    /// Explicitly register an ability so it participates in evaluation. Idempotent.
    /// </summary>
    public void RegisterTriggeredAbility(ITriggeredAbility ability)
    {
        if (ability == null)
        {
            throw new ArgumentNullException(nameof(ability));
        }

        AddAbility(ability);
    }

    /// <summary>
    /// Register a delayed triggered ability (Rule 603.7). Identical to
    /// <see cref="RegisterTriggeredAbility"/> but the manager will
    /// auto-unregister the ability after it fires — UNLESS it is a
    /// turn-scoped <see cref="RepeatingDelayedTriggeredAbility"/>
    /// (CR 603.7e), which stays registered across fires and is torn down at
    /// end-of-turn cleanup via
    /// <see cref="ExpireTurnScopedDelayedTriggers"/>.
    /// </summary>
    public void RegisterDelayed(DelayedTriggeredAbility ability)
    {
        if (ability == null)
        {
            throw new ArgumentNullException(nameof(ability));
        }

        AddAbility(ability);
    }

    /// <summary>
    /// CR 603.7e / CR 514.2 — remove every turn-scoped repeating delayed
    /// triggered ability ("until end of turn, whenever X happens, do Y").
    /// Called from <see cref="Majik.Core.Game.TurnDriver"/>'s cleanup step so
    /// these abilities stop firing once the turn that created them ends. Any
    /// instance the repeating trigger already queued this turn that has not yet
    /// been put on the stack is also dropped from the pending queue.
    /// </summary>
    public void ExpireTurnScopedDelayedTriggers()
    {
        foreach (var ability in _abilities.OfType<RepeatingDelayedTriggeredAbility>()
            .Where(a => a.ExpiresAtCleanup).ToList())
        {
            RemoveAbility(ability);
        }

        foreach (var ability in _abilities.OfType<TriggeredManaAbility>().Where(a => a.ExpiresAtCleanup).ToList())
            RemoveAbility(ability);

        _pending.RemoveAll(t => t is RepeatingDelayedTriggeredAbility { ExpiresAtCleanup: true });
    }

    /// <summary>
    /// Place an already-triggered ability directly onto the pending queue
    /// (CR 603.3) without matching it against a game event. Used by engine
    /// surfaces that finish a reflexive trigger. The ability is drained onto the stack on the next
    /// <see cref="PutPendingTriggersOnStack"/> / <c>...Async</c> call, exactly
    /// like an event-matched trigger, so an opponent receives a priority
    /// window before it resolves.
    /// </summary>
    public void EnqueuePending(ITriggeredAbility ability)
    {
        if (ability == null)
        {
            throw new ArgumentNullException(nameof(ability));
        }

        if (ability.Condition is CardData.Sagas.SagaChapter)
            throw new InvalidOperationException("A Saga chapter requires a matching lore counter event (CR 714.2b).");
        (ability as TriggeredAbility)?.NameSourceObject(null);
        Queue(ability);
    }

    /// <summary>
    /// Queue a triggered ability that has just triggered. CR 400.7 — its
    /// source's current object is stamped first, so the ability can tell at
    /// resolution whether that object is still the one it triggered for.
    /// </summary>
    private void Queue(ITriggeredAbility ability)
    {
        if (ability is TriggeredManaAbility)
            throw new InvalidOperationException("A triggered mana ability cannot use the stack (CR 605.4a).");
        (ability as TriggeredAbility)?.NoteSourceWhenTriggered(waitsForTheStack: true);
        _pending.Add(ability);
    }

    /// <summary>
    /// CR 800.4a / 800.4d — <paramref name="player"/> has left the game: a
    /// triggered ability they would control is not put on the stack. The ones
    /// that have triggered and are waiting are dropped, and so are their
    /// delayed triggered abilities, which could only ever trigger for them.
    /// (The abilities of their cards are unbound as the cards leave.)
    /// </summary>
    internal void PlayerLeft(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        _pending.RemoveAll(t => ReferenceEquals(t.Controller, player));
        // Not _atOnceAfterResolution: the end of an "until" duration (CR 610.3)
        // is not an ability put on the stack, and it ends whoever has left.
        foreach (var delayed in _abilities.Where(a => a is DelayedTriggeredAbility
            or TriggeredManaAbility { ExpiresAtCleanup: true }).Where(a => ReferenceEquals(a.Controller, player)).ToList())
        {
            RemoveAbility(delayed);
        }
    }

    /// <summary>The abilities that have triggered and are not on the stack yet,
    /// and the delayed ones still to trigger.</summary>
    internal IEnumerable<ITriggeredAbility> WaitingOrDelayed =>
        _pending.Concat(_abilities.Where(a => a is DelayedTriggeredAbility or TriggeredManaAbility { ExpiresAtCleanup: true }));

    private readonly Queue<IReadOnlyList<Primitives.DepartureHold>> _returns = new();
    internal Func<Player, GameContext>? ReturnView { get; set; }

    // Rule 610.3d. All returns caused by the same departure event are simultaneous,
    // even when different sources held the cards or a copy ability was overwritten.
    private void QueueReturns(IReadOnlyList<CardMovedEvent> moves)
    {
        List<Primitives.DepartureHold>? returns = null;
        foreach (var move in moves)
        {
            if (move.LastKnown is not { ReturnsOnDeparture: { } release } departed) continue;
            departed.ReturnsOnDeparture = null;
            (returns ??= []).AddRange(release);
        }
        if (returns is null) return;
        _returns.Enqueue(returns);
        if (ActionBeforeReturn is not null) _owedBy = new System.Diagnostics.StackTrace();
    }

    private int _returning;
    private System.Diagnostics.StackTrace? _owedBy;

    /// <summary>
    /// CR 610.3 - a game action started while the immediate return of an earlier departure
    /// was still owed: what began, and where the departure was made. The awaited move makes
    /// its returns itself, so this can only come from a synchronous departure with a later
    /// instruction. The test harness fails a game on it.
    /// </summary>
    internal event Action<string, System.Diagnostics.StackTrace?>? ActionBeforeReturn;

    internal void NoteActionBeforeReturn(string action)
    {
        if (_returns.Count != 0 && _returning == 0) ActionBeforeReturn?.Invoke(action, _owedBy);
    }

    /// <summary>A checkpoint of the game (a pass of state-based actions, triggers going onto
    /// the stack) begins: whatever is still owed comes first.</summary>
    internal ValueTask SettleReturnsAsync(string checkpoint, CancellationToken ct)
    {
        NoteActionBeforeReturn(checkpoint);
        return DrainReturnsAsync(ct: ct);
    }

    /// <summary>CR 610.3d. The producer awaits the consequences after publishing the complete event.</summary>
    internal async ValueTask DrainReturnsAsync(ResolutionContext? ctx = null, CancellationToken ct = default)
    {
        while (_returns.TryDequeue(out var holds))
        {
            var pending = holds.Where(hold => hold.CanReturn).ToArray();
            if (pending.Length == 0) continue;
            var owner = pending[0].Owner;
            var zones = ZoneServiceRegistry.Get(owner) ?? Game.GameBuilder.BuildDetached().Services.Zones;
            var context = ctx is { Controller: not null } ? ctx
                : ResolutionContext.For(owner, null, ReturnView?.Invoke(owner), chosenTargets: null, ctx?.Ct ?? ct);
            context.Ct.ThrowIfCancellationRequested();
            _returning++;
            try
            {
                await zones.CommitReturnsAsync(pending.Select(hold => hold.Move).ToArray(), context).ConfigureAwait(false);
            }
            finally { _returning--; }
        }
    }

    /// <summary>
    /// CR 113.7a, 603.10a — <paramref name="ability"/> is no longer an ability of
    /// its source (a layer 6 grant has ended), so it triggers no more. Unlike
    /// <see cref="UnregisterTriggeredAbility"/> it keeps what has triggered
    /// already: that is on its way to the stack and does not depend on its source.
    /// A leaves-the-battlefield ability still looks back at the move that took its
    /// bearer away, through the bearer's last known information
    /// (<see cref="WithLookBack"/>).
    /// </summary>
    internal void RetireTriggeredAbility(ITriggeredAbility ability) => RemoveAbility(ability);

    public void UnregisterTriggeredAbility(ITriggeredAbility ability)
    {
        if (ability == null)
        {
            return;
        }

        RemoveAbility(ability);
        _pending.RemoveAll(t => ReferenceEquals(t, ability));
        (ability as TriggeredAbility)?.ForgetQueuedFirings();
    }

    /// <summary>
    /// Track a card so its triggered abilities are auto-registered when it sits
    /// in any of their ActiveZones and unregistered when it leaves all of them.
    /// </summary>
    public void BindCard(ICard card)
    {
        if (card == null)
        {
            throw new ArgumentNullException(nameof(card));
        }

        _boundCards.Add(card);
        SyncCardRegistration(card);
    }

    public void UnbindCard(ICard card)
    {
        if (card == null)
        {
            return;
        }

        _boundCards.Remove(card);
        foreach (var ability in OfEveryFace(card))
        {
            UnregisterTriggeredAbility(ability);
        }
    }

    /// <summary>
    /// Evaluate triggers for a game event. Matching abilities are added to the
    /// pending queue; nothing is pushed onto the stack here (Rule 603.3).
    /// </summary>
    public void EvaluateTriggers(GameEvent gameEvent) => EvaluateTriggers(gameEvent, batch: null);

    private void EvaluateTriggers(GameEvent gameEvent, MovedTogether? batch)
    {
        if (gameEvent == null)
        {
            return;
        }

        // Capture the snapshot BEFORE the loop. A mid-loop register/unregister
        // marks the snapshot dirty for the next event but does not affect this
        // iteration (matches the old `_abilities.ToList()` per-call copy).
        var snapshot = AbilitiesSnapshot();
        var theMove = gameEvent switch
        {
            CardMovedEvent moved => moved,
            PermanentSacrificedEvent sacrifice => sacrifice.Move,
            _ => null,
        };
        if (theMove is { FromZone: ZoneType.Battlefield } left && left.ToZone != ZoneType.Battlefield)
            snapshot = WithLookBack(snapshot, left);
        if (batch is not null && theMove is not null)
            snapshot = batch.Seeing(snapshot, theMove, gameEvent is PermanentSacrificedEvent);
        // CR 310.11b — a Siege's intrinsic ability comes with its subtype, not with a registration.
        if (gameEvent is CountersRemovedEvent removal && Services.SiegeDefeat.For(removal) is { } defeat)
            snapshot = [.. snapshot, defeat];
        var anotherTriggering = gameEvent as TriggeredAbilityTriggeredEvent;
        if (anotherTriggering is not null && ++_triggeringDepth > MaxTriggeringDepth)
        {
            _triggeringDepth = 0;
            throw new InvalidOperationException(
                $"Abilities that trigger on another ability triggering have triggered on each other {MaxTriggeringDepth} "
                + "times over for one event: a loop no player can end (CR 732.4).");
        }
        try
        {
            EvaluateTriggers(gameEvent, snapshot, anotherTriggering);
        }
        finally
        {
            if (anotherTriggering is not null && _triggeringDepth > 0) _triggeringDepth--;
        }
    }

    /// <summary>
    /// CR 603.10a, 603.6c — a leaves-the-battlefield ability looks back in time:
    /// the abilities its permanent had as it left are asked about this move,
    /// though a grant that ended with its stay (Undying Malice's "until end of
    /// turn", an Aura or Equipment that fell off) is no longer registered. They
    /// are the ones its last known information holds
    /// (<see cref="Cards.PermanentState.GrantedTriggers"/>), and only the ones this
    /// manager had registered for the permanent. What is still registered is
    /// asked once, as usual.
    /// </summary>
    private ITriggeredAbility[] WithLookBack(ITriggeredAbility[] registered, CardMovedEvent left)
    {
        if (left.GrantsBefore is { } before)
        {
            if (ReferenceEquals(before, GrantedTriggers)) return registered;
            return [.. registered.Where(a => !GrantedTriggers.Contains(a) || before.Contains(a)),
                    .. before.Where(a => !_abilities.Contains(a))];
        }
        if (left.LastKnown is not { GrantedTriggers.Count: > 0 } gone) return registered;
        List<ITriggeredAbility>? lookedBackAt = null;
        foreach (var granted in gone.GrantedTriggers)
        {
            if (!ReferenceEquals(granted.Manager, this)
                || !ReferenceEquals(granted.Ability.Source, left.Card)
                || _abilities.Contains(granted.Ability)) continue;
            (lookedBackAt ??= []).Add(granted.Ability);
        }
        return lookedBackAt is null ? registered : [.. registered, .. lookedBackAt];
    }

    // CR 603.3b — registered abilities whose trigger condition is another
    // ability triggering: while there are none, an ability triggering is
    // evaluated against nothing.
    internal bool HasManaAdded { get { AbilitiesSnapshot(); return _addedMana.Length != 0; } }

    // When a reader can change a permanent's characteristics during the deposit,
    // consider even currently suppressed listeners and all prospective controllers.
    internal bool CouldStartManaChain(ValueObjects.ManaCounts output, bool tapped)
    {
        AbilitiesSnapshot();
        return _addedMana.Length != 0 && ((tapped && _tappedMana.Length != 0) ||
            _addedMana.Any(a => a.Chosen is { } color && output[color] != 0));
    }

    internal IReadOnlyList<ManaFiring> ManaFirings(ManaProduction tap)
    {
        AbilitiesSnapshot();
        return _tappedMana.Length == 0 ? [] : _tappedMana.Where(ActiveMana).Select(a => a.Match(tap)).OfType<ManaFiring>().ToArray();
    }

    internal IReadOnlyList<ManaFiring> ManaFirings(ManaAddedEvent added)
    {
        AbilitiesSnapshot();
        return _addedMana.Length == 0 ? [] : _addedMana.Where(ActiveMana).Select(a => a.Match(added)).OfType<ManaFiring>().ToArray();
    }

    private bool ActiveMana(TriggeredManaAbility a) => a.Active && !a.Controller.HasLost
        && !_sourceSuppressions.Any(s => s.Suppressed(a));

    private int _onAnotherTriggering;
    private int _triggeringDepth;
    private const int MaxTriggeringDepth = 64;

    private void EvaluateTriggers(
        GameEvent gameEvent, ITriggeredAbility[] snapshot, TriggeredAbilityTriggeredEvent? anotherTriggering)
    {
        foreach (var ability in snapshot)
        {
            if (anotherTriggering is not null)
            {
                // CR 603.3b — "another ability triggering": only an ability
                // with such a condition, and never for its own triggering.
                if (ability.Condition is not IAbilityTriggeredCondition) continue;
                if (ReferenceEquals(anotherTriggering.Ability, ability)
                    || (anotherTriggering.Ability is TriggeredAbility fired && ability is TriggeredAbility watcher
                        && fired.IsFiringOf(watcher)))
                {
                    continue;
                }
            }

            // #4130 — an ability that triggers again while an earlier firing
            // is still pending or on the stack goes on the stack as its own
            // object (CR 603.3, 113.7a), so the earlier firing keeps its
            // targets and triggering player.
            var busy = ability is TriggeredAbility registered && IsUnresolved(registered)
                ? (TriggeredAbility)ability : null;
            var earlierFiring = busy?.Firing ?? default;
            var earlierSource = busy?.SourceObject;
            // The earlier firing's "that player" / "it" / source object, put back
            // when this event does not become a firing of the registered object.
            void RestoreEarlier()
            {
                busy?.RestoreFiring(earlierFiring);
                busy?.RestoreSourceObject(earlierSource);
            }
            if (!ability.IsTriggered(gameEvent))
            {
                RestoreEarlier();
                continue;
            }

            // CR 614 / Torpor Orb — while CreatureEtbTriggerSuppressionCount > 0,
            // triggered abilities whose trigger event is a creature entering the
            // battlefield are suppressed (Rule 603.3).
            if (CreatureEtbTriggerSuppressionCount > 0
                && gameEvent is CardMovedEvent moved
                && moved.ToZone == ZoneType.Battlefield
                && CurrentTypes.HasType(moved.Card, CardType.Creature))
            {
                RestoreEarlier();
                continue;
            }

            if (_sourceSuppressions.Count > 0 && _sourceSuppressions.Any(s => s.Suppressed(ability)))
            {
                RestoreEarlier();
                continue;
            }
            (ability as TriggeredAbility)?.NameSourceObject(gameEvent);
            if (!ability.CanBePutOnStack())
            {
                RestoreEarlier();
                continue;
            }

            // CR 603.2c — "whenever one or more ...": a firing already waiting
            // for priority covers every further object of the same event.
            if (ability is TriggeredAbility batched
                && batched.Condition is IBatchedTriggerCondition
                && _pending.Any(p => p is TriggeredAbility pf && pf.IsFiringOf(batched)))
            {
                RestoreEarlier();
                continue;
            }

            ITriggeredAbility firing = ability;
            if (busy is not null)
            {
                var copy = busy.NewFiring();
                RestoreEarlier();
                firing = copy;
            }
            Queue(firing);

            // CR 603.7 — a one-shot delayed trigger fires exactly once, so it
            // auto-unregisters here. A turn-scoped REPEATING delayed trigger
            // (CR 603.7e) STAYS registered and fires again every time its event
            // recurs; it is torn down only at end-of-turn cleanup via
            // ExpireTurnScopedDelayedTriggers.
            if (ability is DelayedTriggeredAbility
                and not RepeatingDelayedTriggeredAbility)
            {
                RemoveAbility(ability);
            }

            _eventBus?.Publish(new TriggeredAbilityTriggeredEvent(firing, gameEvent));
        }
    }

    /// <summary>#4130 — the ability (or a firing of it) is pending or on the stack.</summary>
    private bool IsUnresolved(TriggeredAbility ability) =>
        _pending.Any(p => ReferenceEquals(p, ability))
        || _stack.GetAll().Any(o => ReferenceEquals(o, ability));

    /// <summary>
    /// CR 101.4 — the game's players in turn order: what the abilities waiting
    /// here are put on the stack by (<see cref="ApnapOrdering.Triggers"/>).
    /// The game that owns this manager sets it as it seats its players. Null
    /// (a manager built by hand, with no game): the active player first, then
    /// the other controllers in the order their abilities triggered.
    /// </summary>
    public IReadOnlyList<Player>? TurnOrder { get; set; }

    /// <summary>
    /// CR 603.3b — the abilities waiting here, grouped as they go on the stack:
    /// each player's in APNAP order, and after all of those each player's
    /// abilities that triggered on another ability triggering, again in APNAP
    /// order. The one order both drains use.
    /// </summary>
    private IReadOnlyList<TriggerGroup> PendingInStackOrder(Player activePlayer, IReadOnlyList<Player>? turnOrder)
    {
        // CR 800.4d — an ability a player who has left the game would control
        // is not put on the stack.
        _pending.RemoveAll(t => t.Controller is { HasLost: true });
        var order = TurnOrder ?? turnOrder;
        if (order is null)
        {
            var controllers = new List<Player> { activePlayer };
            foreach (var ability in _pending)
            {
                if (ability.Controller is { } controller && !controllers.Contains(controller)) controllers.Add(controller);
            }
            order = controllers;
        }
        return ApnapOrdering.Triggers(_pending, order, activePlayer);
    }

    /// <summary>
    /// Drain pending triggers onto the stack in APNAP order (Rule 603.3b):
    /// each player's in turn order from the active player, then the abilities
    /// that triggered on another ability triggering in the same order. Push
    /// order ensures the last pushed ends up on top, so within a player the
    /// earliest-fired trigger resolves last.
    /// </summary>
    public void PutPendingTriggersOnStack(Player activePlayer)
    {
        if (activePlayer == null)
        {
            throw new ArgumentNullException(nameof(activePlayer));
        }

        if (_pending.Count == 0)
        {
            return;
        }

        var groups = PendingInStackOrder(activePlayer, turnOrder: null);
        _pending.Clear();

        foreach (var group in groups)
        {
            foreach (var ability in group.InTimestampOrder())
            {
                Majik.Core.Stack.OntoTheStack.Put(_stack, ability, _eventBus);
            }
        }
    }

    /// <summary>
    /// CR 603.8. A state trigger can fire again once its previous firing has left the stack.
    /// Called by <see cref="Majik.Core.Rules.StateBasedActions"/> after each SBA pass.
    /// </summary>
    public void EvaluateStateChangeTriggers()
    {
        var snapshot = AbilitiesSnapshot();
        foreach (var ability in snapshot)
        {
            if (ability is not TriggeredAbility state || state.Condition is not StateChangeTriggerCondition sc)
            {
                continue;
            }

            if (!state.IsActiveFace() || IsUnresolved(state) || !sc.Holds())
            {
                continue;
            }

            if (_sourceSuppressions.Count > 0 && _sourceSuppressions.Any(s => s.Suppressed(ability)))
            {
                continue;
            }
            (ability as TriggeredAbility)?.NameSourceObject(null);
            if (!ability.CanBePutOnStack())
            {
                continue;
            }

            Queue(ability);
        }
    }

    private static IReadOnlyList<Player>? SeatsOf(GameContext? ctx) => ctx?.AllPlayers;

    /// <summary>
    /// Async variant of <see cref="PutPendingTriggersOnStack"/>. Within each
    /// controller's group, the player's agent decides order (Rule 603.3b);
    /// the groups go on in APNAP order, in the rule's two parts
    /// (<see cref="ApnapOrdering.Triggers"/>). For triggers that declare
    /// <see cref="TriggeredAbility.TargetRequests"/>, the controller's agent is
    /// prompted for targets before the ability is pushed (Rule 603.3).
    /// Returns whether any ability was waiting: putting them on the stack may
    /// have made others trigger (their targets became targeted), so the caller
    /// checks state-based actions and drains again until this is false
    /// (CR 603.3b, 117.5, 704.3).
    /// </summary>
    public async Task<bool> PutPendingTriggersOnStackAsync(
        Player activePlayer,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        GameContext ctx,
        CancellationToken ct = default)
    {
        if (activePlayer == null) throw new ArgumentNullException(nameof(activePlayer));
        if (agents == null) throw new ArgumentNullException(nameof(agents));

        NoteActionBeforeReturn("triggered abilities go onto the stack");

        if (_pending.Count == 0)
        {
            return false;
        }

        // CR 603.3b — each player in APNAP order, then the abilities that
        // triggered on another ability triggering, each player in APNAP order
        // again. The seats are the context's when no game gave them.
        var groups = PendingInStackOrder(activePlayer, SeatsOf(ctx));
        _pending.Clear();

        foreach (var group in groups)
        {
            // In the order they triggered, unless their controller orders
            // them; with nobody to answer for the controller, by timestamp.
            agents.TryGetValue(group.Controller, out var agent);
            var mine = (agent is null ? group.InTimestampOrder() : group.Abilities).ToList();
            if (agent != null && mine.Count > 1)
            {
                // CR 603.3b — a player orders triggers ONLY when two or more of
                // their triggered abilities are put on the stack at the same
                // time. A SINGLE trigger has no ordering decision, so we must
                // not prompt: a remote (human) agent would otherwise fire an
                // OrderTriggersCommand prompt for one trigger that the portal
                // can't meaningfully answer, wedging the player (the engine
                // then rejects their PassPriority because it's still awaiting
                // the order command). Live-play bug: a played surveil land
                // ("Underground Mortuary") never reached its surveil prompt.
                var ordered = await Majik.Core.Decisions.AgentDecisions.Of(agent).Ask(
                    new Majik.Core.Decisions.ChooseOrder<ITriggeredAbility>(
                        group.Controller,
                        new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.TriggerOrder) { View = ctx },
                        mine),
                    ct);
                mine = ordered.ToList();
            }

            foreach (var ability in mine)
            {
                // CR 700.2d / CR 603.3 — prompt for the MODE(s) of a modal
                // trigger ("choose one —" / "choose two —") at stack entry, the
                // analogue of the target prompt below. The chosen mode index(es)
                // are recorded on the ability via SetChosenModes and threaded
                // into ResolutionContext.ChosenModes at resolve time — the
                // engine-driven mode-choice seam the v1 modal-ETB factories
                // (Knight of Autumn, Charming Prince) deferred. A null agent
                // (none registered for this controller) records nothing, so the
                // effect body falls back to its factory default — behaviour-
                // preserving for the no-agent dispatcher path.
                HashSet<int>? chosenModeSet = null;
                if (ability is TriggeredAbility modal
                    && modal.ModeRequest is { } modeReq
                    && agent != null)
                {
                    // CR 700.2 / 603.3c — a mode whose targets can't be chosen
                    // can't be chosen. Requests tied to a mode by ModeIndex
                    // give the same per-mode reasons a modal spell ships.
                    var modeTagged = ModeTagged(modal);
                    var reasons = modeTagged
                        ? Game.SpellCastFlow.ModeUnavailableReasons(
                            modeReq.Modes.Count, modal.TargetRequests, ctx.AsSeenBy(modal.Controller),
                            new Targeting.TargetChooser(modal.Controller, modal.Source as Cards.ICard, X: modal.Firing.CastX ?? 0)
                            { SourceObject = modal.SourceObject, ThatPlayer = modal.TriggeringPlayer })
                        : new string?[modeReq.Modes.Count];
                    if (reasons.Count(r => r == null) < Math.Max(1, modeReq.MinModes))
                    {
                        // CR 603.3c — no legal choice of modes: the ability is
                        // removed from the stack.
                        continue;
                    }
                    var chosenModes = await ChooseModesForTriggerAsync(
                        agent, group.Controller, modeReq, reasons, ctx, ct);
                    modal.SetChosenModes(chosenModes);
                    if (modeTagged) chosenModeSet = new HashSet<int>(chosenModes);
                }

                // Prompt for targets if the concrete ability has declared any
                // TargetRequests (Rule 603.3). Abilities without requests skip
                // straight to the push.
                if (ability is TriggeredAbility ta && ta.TargetRequests.Count > 0)
                {
                    // PLAN 01 (Slice E) — shared targeting pipeline (CR 603.3).
                    // Triggers that compute candidates at resolution time (e.g.
                    // opponent's creatures, your graveyard) get a fresh pool
                    // every fire via each request's target filter. A null
                    // agent (no agent registered for this controller) resolves
                    // every request to an empty pick — behaviour-preserving.
                    List<IReadOnlyList<object>> collected;
                    // Each request's legal-candidate count (-1: unknown, or a
                    // mode not chosen), for CR 603.3d below.
                    var legalCounts = new List<int>(ta.TargetRequests.Count);
                    if (chosenModeSet != null)
                    {
                        // CR 700.2 — only a chosen mode's targets are chosen;
                        // the slots keep their request positions (factories
                        // read ChosenTargets[requestIndex]).
                        collected = new List<IReadOnlyList<object>>(ta.TargetRequests.Count);
                        foreach (var req in ta.TargetRequests)
                        {
                            if (!chosenModeSet.Contains(req.ModeIndex!.Value))
                            {
                                collected.Add(Array.Empty<object>());
                                legalCounts.Add(-1);
                                continue;
                            }
                            var oneCount = new List<int>(1);
                            var one = await Targeting.TargetCollection.CollectAsync(
                                new[] { req.AsChosenMode() }, card: ta.Source as Cards.ICard,
                                ctx, agent, throwOnInsufficient: false, ct, chooser: ta.Controller,
                                legalCounts: oneCount, thatPlayer: ta.TriggeringPlayer, announcedX: ta.Firing.CastX ?? 0,
                                sourceObject: ta.SourceObject);
                            collected.Add(one.Count > 0 ? one[0] : Array.Empty<object>());
                            legalCounts.Add(oneCount.Count > 0 ? oneCount[0] : -1);
                        }
                    }
                    else
                    {
                        collected = await Targeting.TargetCollection.CollectAsync(
                            ta.TargetRequests,
                            card: ta.Source as Cards.ICard,
                            ctx,
                            agent,
                            throwOnInsufficient: false,
                            ct,
                            chooser: ta.Controller,
                            legalCounts: legalCounts,
                            thatPlayer: ta.TriggeringPlayer, announcedX: ta.Firing.CastX ?? 0, sourceObject: ta.SourceObject);
                    }
                    ta.SetChosenTargets(collected);

                    // CR 603.3d — a triggered ability that needs a target and
                    // has no legal choice is removed from the stack, whoever its
                    // controller is (a seat with no agent included): the count is
                    // of the legal candidates, not of the picks.
                    if (NoLegalChoice(ta.TargetRequests, legalCounts))
                    {
                        continue;
                    }

                    // CR 603.3d — a reflexive trigger (CR 603.12) that needs a
                    // target and has no legal one chosen is removed from the stack.
                    if (ta.IsReflexive && Enumerable.Range(0, ta.TargetRequests.Count)
                            .Any(i => ta.TargetRequests[i].MinTargets > 0
                                && (i >= collected.Count || collected[i].Count < ta.TargetRequests[i].MinTargets)))
                    {
                        continue;
                    }

                    // CR 601.2d / CR 119.4 — for a "deals N damage divided as
                    // you choose among …" TRIGGERED ability (Inferno Titan's
                    // enters-or-attacks trigger, Fury's ETB), prompt the
                    // controller's agent for the per-target split RIGHT AFTER
                    // targets are chosen (Rule 603.3) — the same announcement
                    // ordering the spell path uses (SpellCastFlow.DivideDamage
                    // runs after CR 601.2c target collection). The normalised
                    // split is recorded on the ability and threaded into
                    // ResolutionContext.DamageDivision at resolve time. A null
                    // agent (none registered) records nothing, so the effect
                    // body falls back to an even split — behaviour-preserving
                    // for the no-agent dispatcher path.
                    if (ta.DamageDivision is { } divSpec
                        && agent != null
                        && ta.Source is Cards.ICard divSource)
                    {
                        var slot = divSpec.TargetSlotIndex;
                        var divTargets = slot >= 0 && slot < collected.Count
                            ? collected[slot]
                            : (IReadOnlyList<object>)Array.Empty<object>();
                        var division = await Players.Agents.DamageDivisionDefaults
                            .PromptAsync(agent, ctx, divSource, divSpec.TotalDamage, divTargets, ct)
                            .ConfigureAwait(false);
                        ta.SetChosenDamageDivision(division);
                    }
                }

                // CR 603.3d, 601.2c — on the stack, and its targets become
                // targeted now (ward, "becomes the target of"). What that
                // triggers waits for the next pass (CR 603.3b, 117.5).
                if (ability is TriggeredAbility announced)
                    announced.ModalPlay = ModalResolutionTrace.Capture(announced.Source as ICard,
                        announced.Controller, announced.ModeRequest?.Modes.Count ?? 0, announced.ChosenModes);
                Majik.Core.Stack.OntoTheStack.Put(_stack, ability, _eventBus);
            }
        }
        return true;
    }

    /// <summary>CR 603.3d — some required request has fewer legal candidates
    /// than it needs (a count of -1 is unknown and never removes).</summary>
    internal static bool NoLegalChoice(IReadOnlyList<TargetRequest> requests, IReadOnlyList<int> legalCounts) =>
        Enumerable.Range(0, Math.Min(requests.Count, legalCounts.Count))
            .Any(i => requests[i].MinTargets > 0 && legalCounts[i] >= 0 && legalCounts[i] < requests[i].MinTargets);

    private static bool ModeTagged(TriggeredAbility modal) =>
        modal.TargetRequests.Count > 0 && modal.TargetRequests.All(r => r.ModeIndex.HasValue);

    /// <summary>
    /// CR 700.2d / CR 603.3c — ask <paramref name="chooser"/> for the mode(s)
    /// of a modal trigger as it is put on the stack. The channel judges the
    /// choice (how many, which can be chosen). An agent that throws takes the
    /// first <see cref="ModeRequest.MinModes"/> modes that can be chosen.
    /// </summary>
    private static async Task<IReadOnlyList<int>> ChooseModesForTriggerAsync(
        IPlayerAgent agent, Player chooser, ModeRequest req, IReadOnlyList<string?> unavailable,
        GameContext ctx, CancellationToken ct)
    {
        try
        {
            return await Majik.Core.Decisions.AgentDecisions.Of(agent).Ask(
                new Majik.Core.Decisions.ChooseOption(
                    chooser,
                    new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.Modes) { View = ctx },
                    req.Modes,
                    req.MinModes,
                    req.MaxModes)
                {
                    Unavailable = unavailable,
                    Intents = req.ModeIntents,
                },
                ct).ConfigureAwait(false);
        }
        catch
        {
            // Agent hard-requires a non-null context or otherwise threw — fall
            // through to the deterministic first-N default below (same posture
            // as the factory-time PickModeAsync fallback).
        }

        // CR 700.2e — deterministic fallback: the first MinModes modes that
        // can be chosen (the caller has checked enough of them can).
        var n = Math.Clamp(req.MinModes, 1, Math.Max(1, req.Modes.Count));
        var choosable = Enumerable.Range(0, req.Modes.Count)
            .Where(i => i >= unavailable.Count || unavailable[i] == null).ToList();
        return (choosable.Count >= n ? choosable : Enumerable.Range(0, req.Modes.Count).ToList()).Take(n).ToList();
    }

    public void Clear()
    {
        if (_abilities.Count > 0) _abilitiesDirty = true;
        _abilities.Clear();
        GrantedTriggers = [];
        _onAnotherTriggering = 0;
        foreach (var dropped in _pending.OfType<TriggeredAbility>()) dropped.ForgetQueuedFirings();
        _pending.Clear();
        _returns.Clear();
        _boundCards.Clear();
    }

    private void OnAnyEvent(GameEvent e)
    {
        // CR 603.3b — an ability triggering is an event only for the abilities
        // whose trigger condition is another ability triggering.
        if (e is TriggeredAbilityTriggeredEvent)
        {
            if (_onAnotherTriggering > 0) EvaluateTriggers(e);
            return;
        }

        if (_returns.Count != 0 && e is CardMovedEvent or CardDrawnEvent or LifeChangedEvent
                or Majik.Core.Domain.DomainEvents.DamageDealtEvent)
            NoteActionBeforeReturn(e is CardMovedEvent m ? $"{m.Card.Name} moves {m.FromZone} -> {m.ToZone}" : e.GetType().Name);

        // CR 610.3: a resolved exile ends when its source object leaves, independently
        // of the abilities it had when the move was announced.
        if (e is CardMovedEvent { Simultaneous: null, LastKnown.ReturnsOnDeparture: not null } single)
            QueueReturns([single]);
        else if (e is CardsMovedTogetherEvent batch)
            QueueReturns(batch.Moves.Moves);

        // #5293 — the moves of one simultaneous event (CR 603.10a).
        if (e is CardsMovedTogetherEvent together)
        {
            CloseBatch(together.Moves);
            EvaluateTriggers(e);
            return;
        }

        if (e is CardMovedEvent { Simultaneous: { } simultaneous } movedTogether)
        {
            EvaluateTriggers(e, OpenBatch(simultaneous));
            return;
        }

        // #5344 — a sacrifice is announced inside the event of its move, after
        // each move of it: still before the abilities of what left are dropped.
        if (e is PermanentSacrificedEvent { Simultaneous: { } sacrificedTogether })
        {
            EvaluateTriggers(e, OpenBatch(sacrificedTogether));
            return;
        }

        if (e is CardMovedEvent moved)
        {
            // Auto-bind any card with triggered abilities the first time we
            // see it cross a zone boundary. Without this, cards built by
            // ScryfallCardFactory never get their oracle-bound triggers
            // (Ragavan combat-damage Treasure, ETB life gain, etc.) wired
            // up because nobody calls BindCard explicitly.
            if (!_boundCards.Contains(moved.Card)
                && OfEveryFace(moved.Card).Any())
            {
                _boundCards.Add(moved.Card);
            }
            if (_boundCards.Contains(moved.Card))
            {
                // CR 603.10a — a card leaving the battlefield keeps its
                // battlefield abilities registered for this one event, so its
                // own leaves-the-battlefield and dies abilities look back
                // (TriggeredAbility.IsTriggered); they go right after.
                var lookBack = moved.FromZone == ZoneType.Battlefield && moved.ToZone != ZoneType.Battlefield;
                var leaving = SyncCardRegistration(moved.Card, deferRemoval: lookBack);
                EvaluateTriggers(e);
                // A handler may have put it back already (undying, a flicker):
                // keep what is active in the zone it is in now.
                foreach (var ability in leaving)
                    if (!ability.ActiveZones.Contains(moved.Card.Zone)) RemoveAbility(ability);
                return;
            }
        }

        EvaluateTriggers(e);
    }

    // #5293 — the simultaneous moves being announced (one, unless an
    // announcement's handler makes another).
    private List<MovedTogether>? _batches;

    /// <summary>
    /// CR 603.6, 603.10a — at the first announcement of a simultaneous move,
    /// every card of it is registered for the zone it is in now, and what a
    /// card that left had registered stays registered until the whole event
    /// has been looked at (<see cref="CloseBatch"/>): a Blood Artist dying in a
    /// sweeper sees every other creature that dies with it, in whichever order
    /// the deaths are announced.
    /// </summary>
    private MovedTogether OpenBatch(SimultaneousMoves moves)
    {
        if (_batches is not null)
        {
            foreach (var open in _batches)
                if (ReferenceEquals(open.Moves, moves)) return open;
        }

        var batch = new MovedTogether(moves);
        foreach (var move in moves.Moves)
        {
            var card = move.Card;
            if (!_boundCards.Contains(card) && OfEveryFace(card).Any()) _boundCards.Add(card);
            batch.From.TryAdd(card, move.FromZone);
            if (!_boundCards.Contains(card)) continue;
            foreach (var ability in SyncCardRegistration(card, deferRemoval: true))
                batch.Leaving.Add((card, ability));
        }
        (_batches ??= new()).Add(batch);
        return batch;
    }

    /// <summary>The event has been looked at: what left stops triggering,
    /// unless it is active where it is now (or a handler put it back).</summary>
    private void CloseBatch(SimultaneousMoves moves)
    {
        if (_batches is null) return;
        var at = _batches.FindIndex(b => ReferenceEquals(b.Moves, moves));
        if (at < 0) return;
        var batch = _batches[at];
        _batches.RemoveAt(at);
        foreach (var (card, ability) in batch.Leaving)
            if (!ability.ActiveZones.Contains(card.Zone)) RemoveAbility(ability);
    }

    /// <summary>One simultaneous move as the trigger manager sees it.</summary>
    private sealed class MovedTogether(SimultaneousMoves moves)
    {
        public SimultaneousMoves Moves { get; } = moves;

        /// <summary>Where each card of the event was before it.</summary>
        public Dictionary<ICard, ZoneType> From { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Abilities kept registered until the event is looked at.</summary>
        public List<(ICard Card, ITriggeredAbility Ability)> Leaving { get; } = new();

        /// <summary>
        /// CR 603.10a — a permanent leaving the battlefield, and a sacrifice, are
        /// judged against the game as it was immediately before the event: an
        /// ability of a card of the event triggers when the card was then in one
        /// of the ability's zones (a creature dying with it looks back; one
        /// entering with it was not there). Any other move is judged after the
        /// event (CR 603.6a): when the card is now in one of them (creatures
        /// entering together see each other; one that left sees none of them,
        /// and a card that left a graveyard in it does not see a card entering
        /// from a graveyard in it: the other moves that look back in time are
        /// #5364's).
        /// </summary>
        public ITriggeredAbility[] Seeing(ITriggeredAbility[] registered, CardMovedEvent move, bool sacrifice)
        {
            var lookBack = sacrifice || (move.FromZone == ZoneType.Battlefield && move.ToZone != ZoneType.Battlefield);
            List<ITriggeredAbility>? kept = null;
            for (var i = 0; i < registered.Length; i++)
            {
                var ability = registered[i];
                var sees = ability is DelayedTriggeredAbility
                    || ability.Source is not ICard source || !From.TryGetValue(source, out var from)
                    || ability.ActiveZones.Contains(lookBack ? from : source.Zone);
                if (sees)
                {
                    kept?.Add(ability);
                }
                else if (kept is null)
                {
                    kept = new List<ITriggeredAbility>(registered.Length);
                    for (var j = 0; j < i; j++) kept.Add(registered[j]);
                }
            }
            return kept is null ? registered : kept.ToArray();
        }
    }

    /// <summary>A transforming card's triggered abilities of both faces are
    /// registered; the one on the face that is not up never triggers
    /// (<see cref="TriggeredAbility.IsActiveFace"/>).</summary>
    private static IEnumerable<ITriggeredAbility> OfEveryFace(ICard card) =>
        (card is Card concrete ? concrete.AbilitiesOfEveryFace : card.Abilities).OfType<ITriggeredAbility>();

    private void SyncCardRegistration(ICard card) => SyncCardRegistration(card, deferRemoval: false);

    /// <summary>Register the card's triggered abilities for the zone it is
    /// in; returns the ones to unregister when <paramref name="deferRemoval"/>
    /// (otherwise unregisters them).</summary>
    private List<ITriggeredAbility> SyncCardRegistration(ICard card, bool deferRemoval)
    {
        var deferred = new List<ITriggeredAbility>();
        foreach (var ability in OfEveryFace(card))
        {
            if (ability.ActiveZones.Contains(card.Zone))
            {
                AddAbility(ability);
            }
            else if (deferRemoval)
            {
                deferred.Add(ability);
            }
            else
            {
                RemoveAbility(ability);
            }
        }
        return deferred;
    }
}
