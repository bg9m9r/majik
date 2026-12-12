using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

// Inputs a mutation can identify precisely. An unclassified mutation invalidates every grant.
[Flags]
internal enum GrantMutation
{
    None = 0,
    Counters = 1,
    Keywords = 2,
    Tapped = 4,
    SpellsCast = 8,
    All = -1,
}

/// <summary>
/// CR 613 layer-system executor. Cards/combat consult this to get a
/// creature's CURRENT power/toughness/keywords after every continuous
/// effect has been applied in layer order.
///
/// Within each layer/sublayer effects are ordered per CR 613.8: if
/// effect A depends on effect B (applying B first would change A's
/// existence, what it does, or the set of objects it applies to), B
/// applies before A regardless of timestamp. Independent effects use
/// timestamp order; dependency cycles fall back to timestamp order.
/// </summary>
public sealed partial class ContinuousEffectsService
{
    private readonly List<ContinuousEffect> _effects = new();
    private readonly List<ContinuousEffect> _grantEffects = new();
    private GrantMutation _grantInputs = GrantMutation.All;
    private HashSet<Permanent>? _desiredBearers;

    /// <summary>Registered continuous effects (the card-build double-registration
    /// guard compares counts, #3654 stage 1).</summary>
    public int EffectCount => _effects.Count;

    // -----------------------------------------------------------------------
    // CR 613 layer-pipeline memoization.
    //
    // INVARIANT: the cache key is (generation, Permanent) ONLY — it is NEVER
    // keyed or invalidated by effect type. Any mutation that can change ANY
    // permanent's computed characteristics bumps the single global
    // _generation counter, which invalidates the whole cache at once. This is
    // what makes new effect classes auto-covered: an author adding a brand-new
    // ContinuousEffect subclass need only route its registration through
    // Register/Unregister (or whatever mutator already bumps generation) and
    // the cache stays correct with zero per-type plumbing.
    //
    // The cached value is the LAYERED result only. The cheap Layer-7c counter
    // arithmetic (CR 122.1g) is deliberately EXCLUDED from the cache and
    // re-applied on every Compute after the cache lookup, so counter changes
    // (CounterCollection mutation) never need to bump generation.
    // -----------------------------------------------------------------------
    private long _generation;
    private Dictionary<Permanent, (long gen, PermanentCharacteristics chars)> _cache
        = new(ReferenceEqualityComparer.Instance);

    // -----------------------------------------------------------------------
    // Scalar (Power, Toughness) hot-path cache.
    //
    // Creature.GetPower() and GetToughness() are SEPARATE Compute calls, and
    // both StateSnapshotter and the SBA fixed-point loop read each per creature
    // many times per pass. Serving those through the full Compute() — even on a
    // cache HIT — allocated a fresh CloneLayered() (a PermanentCharacteristics
    // plus four HashSets) just to read two ints back off it.
    //
    // This parallel cache stores the FINAL scalar P/T (the layered result with
    // the Layer-7c counter postlude already folded in), keyed by the SAME
    // generation as the layered cache. A hit returns two ints with ZERO heap
    // allocation and never touches a HashSet. Invalidation is identical to the
    // layered cache: any mutation that can change computed P/T bumps
    // _generation, and counter mutations also bump it
    // (CounterCollection.InvalidateCharacteristics → BumpGeneration), so a generation match is
    // sufficient to serve the cached scalars — counter delta included — without
    // recomputing. Entries are dropped alongside the layered cache in Clear /
    // Prune / ExpireEndOfTurn so the two never diverge.
    // -----------------------------------------------------------------------
    private Dictionary<Permanent, (long gen, int power, int toughness)> _ptCache
        = new(ReferenceEqualityComparer.Instance);

    private readonly IEventBus? _eventBus;
    private readonly Action<GameEvent>? _busHandler;

    public ContinuousEffectsService()
    {
    }

    /// <summary>
    /// Wire the service to the engine <see cref="IEventBus"/> so the
    /// memoization cache stays fresh against external characteristic-defining
    /// inputs. CDAs like Tarmogoyf (graveyard card-type count), Death's
    /// Shadow (controller's life total), and Master of Etherium (artifact
    /// count) read game state that changes WITHOUT touching <c>_effects</c>;
    /// those changes surface as <see cref="CardMovedEvent"/> /
    /// <see cref="LifeChangedEvent"/> / <see cref="CounterAddedEvent"/>
    /// (control changes also ride <see cref="CardMovedEvent"/>). We bump the
    /// global generation on every event — conservative but always correct, and
    /// the P/T-read multipliers (combat damage, the SBA fixed-point loop,
    /// StateSnapshotter) still issue many cached Compute calls between events.
    /// </summary>
    public ContinuousEffectsService(IEventBus eventBus)
    {
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _busHandler = OnBusEvent;
        _eventBus.SubscribeAll(_busHandler);
    }

    /// <summary>
    /// The engine <see cref="IEventBus"/> this service was wired to, or null
    /// when constructed without one. Exposed so a factory routed through the
    /// production effects-aware overload (<c>Create(Player,
    /// ContinuousEffectsService)</c>) can reach the live bus to drive a
    /// bus-lifecycle static (e.g. <see
    /// cref="LibraryTopPlayStaticEffect"/>'s battlefield enter/leave grant)
    /// without a separately-threaded bus parameter the source-generated
    /// dispatch doesn't supply.
    /// </summary>
    public IEventBus? EventBus => _eventBus;

    /// <summary>
    /// CR 500.1 / 502.1 — the game's current active player (the player whose
    /// turn it is). Auto-tracked off <see cref="TurnStartedEvent"/> when the
    /// service is wired to a bus, so a factory routed through the effects-aware
    /// overload (<c>Create(Player, ContinuousEffectsService)</c>) can build a
    /// "during your turn" conditional static
    /// (<see cref="Majik.Core.Effects.PtEffects.DuringYourTurn"/>, Skophos Reaver) WITHOUT a
    /// separately-threaded turn-state parameter the source-generated dispatch
    /// doesn't supply. The predicate compares this to the source's controller
    /// on every <see cref="Compute(Permanent)"/>.
    ///
    /// <para>Null until the first turn begins (or when the service is built
    /// outside a full game graph — pure card-shape / unit tests, where the
    /// conditional static is simply never registered). Also publicly settable
    /// so a test can drive the "whose turn is it" gate directly.</para>
    /// </summary>
    public Player? ActivePlayer
    {
        get => _activePlayer;
        set
        {
            if (ReferenceEquals(_activePlayer, value)) return;
            _activePlayer = value;
            // Changing whose turn it is can flip a "during your turn"
            // conditional P/T static — invalidate the memoization cache so the
            // next Compute re-evaluates the gate (CR 611.2c).
            BumpGeneration();
        }
    }

    private Player? _activePlayer;

    /// <summary>
    /// CR 500.1 — the live (1-based) turn number, auto-tracked off
    /// <see cref="TurnStartedEvent"/> when wired to a bus. Stamped onto each
    /// effect's <see cref="ContinuousEffect.CreatedOnTurn"/> at
    /// <see cref="Register"/> time so
    /// <see cref="ExpireAtControllersNextUntap"/> can distinguish a same-turn
    /// registration from a prior-turn one. Zero before the first turn begins.
    /// Also publicly settable so a test can drive the gate directly.
    /// </summary>
    public int CurrentTurnNumber
    {
        get => _currentTurnNumber;
        set => _currentTurnNumber = value;
    }

    private int _currentTurnNumber;

    /// <summary>
    /// CR 110.2 / 700.6 / 611.2c — the game's live player roster, supplied by
    /// the production game graph (<c>GameFacade</c> / <c>Game</c>) so a factory
    /// routed through the effects-aware overload (<c>Create(Player,
    /// ContinuousEffectsService)</c>) can build a WHOLE-BATTLEFIELD candidate
    /// gatherer for a controller-scoped group ability-grant
    /// (<see cref="AbilityEffects.PermanentsHave"/>) WITHOUT a separately
    /// threaded players parameter the source-generated dispatch doesn't supply.
    ///
    /// <para>This is what makes the controlled-but-not-owned cross-battlefield
    /// case correct in a real match: a permanent the source's controller
    /// controls but an opponent OWNS (stolen via Threaten / Mindslaver /
    /// Persuasion) lives in the OWNER's battlefield zone collection, so a
    /// gatherer that walks only the controller's own battlefield zone misses
    /// it. With this roster available, the group static enumerates EVERY
    /// player's battlefield and filters by effective <see cref="Permanent.Controller"/>
    /// (<see cref="BattlefieldGroupGatherer.WholeBattlefield"/>), picking up the
    /// stolen permanent and excluding one the controller owns but no longer
    /// controls.</para>
    ///
    /// <para>Null when the service was built outside a full game graph (pure
    /// card-shape / unit tests) — factories then fall back to the controller's
    /// own battlefield zone, the legacy #2322 behaviour.</para>
    /// </summary>
    public Func<IEnumerable<Player>?>? PlayersProvider { get; set; }

    private void OnBusEvent(GameEvent e)
    {
        // Any game event can shift an external CDA input (graveyard contents,
        // life totals, control, counts of artifacts/etc.). Bump unconditionally
        // — a spurious bump only costs a recompute, never correctness.

        // CR 500.1 / 502.1 — track the active player so a "during your turn"
        // conditional static (WhileControllersTurnPumpEffect, Skophos Reaver)
        // can read it live without a separately-threaded turn-state parameter.
        if (e is TurnStartedEvent ts)
        {
            _activePlayer = ts.Player;
            // CR 514.2 — track the live turn number so the controller-keyed
            // "until your next turn" expiry sweep can tell a same-turn
            // registration (must survive this turn's already-elapsed untap)
            // apart from a prior-turn one (drops at this untap).
            _currentTurnNumber = ts.TurnNumber;
        }
        if (e is CounterAddedEvent added) CountersChanged(added.CounterType);
        else if (e is CountersRemovedEvent removed) CountersChanged(removed.CounterType);
        else if (e is Domain.DomainEvents.PermanentTappedEvent or Domain.DomainEvents.PermanentUntappedEvent)
            BumpGeneration(GrantMutation.Tapped);
        else BumpGeneration();

        // ZoneService has already settled conditional durations between
        // departure and arrival matching. Prune other expired registrations
        // once per departure event, including a simultaneous batch (CR 400.7).
        var leftTheBattlefield = e switch
        {
            CardMovedEvent { Simultaneous: not null } => false,
            CardMovedEvent { FromZone: ZoneType.Battlefield } => true,
            CardsMovedTogetherEvent together => LeftTheBattlefield(together.Moves),
            _ => false,
        };
        if (leftTheBattlefield && !_pruning)
        {
            // Re-entrancy guard: OnExpired teardown inside Prune can ripple
            // further events; a single pass per departure is sufficient.
            _pruning = true;
            try { Prune(); }
            finally { _pruning = false; }
        }

        // Other events (for example life changes) can affect layered power.
        if (_powerDurations != 0 && e is not (CardMovedEvent or CardsMovedTogetherEvent)) EndFailedDurations();
    }

    private bool _pruning;

    private static bool LeftTheBattlefield(SimultaneousMoves moves)
    {
        foreach (var moved in moves.Moves)
            if (moved.FromZone == ZoneType.Battlefield) return true;
        return false;
    }

    /// <summary>
    /// Invalidate the whole memoization cache by advancing the global
    /// generation. Called by every mutator that can change a computed
    /// characteristic (see the INVARIANT note on the cache fields).
    /// </summary>
    private long _boardRevision;
    private bool _hadPoolReader;

    internal void BumpGeneration(GrantMutation changed = GrantMutation.All)
    {
        _generation++;
        _boardRevision++;
        if (changed == GrantMutation.All || (_grantInputs & changed) != 0)
            SyncAbilityGrants(changed);
    }

    internal void CountersChanged(Counters.CounterType? kind)
    {
        var changed = GrantMutation.Counters;
        if (_grantEffects.Count != 0 && (_grantInputs & GrantMutation.Keywords) != 0
            && (kind is null || Layers.CounterRules.Keyword(kind) is not null))
            changed |= GrantMutation.Keywords;
        BumpGeneration(changed);
    }

    // CR 208.3: a noncreature permanent has no power. Observing the layer
    // answers here cannot materialize abilities while a duration is evaluated.
    internal bool PowerAtMost(Permanent left, Permanent right) => Observe(() =>
        left.IsEffectivelyCreature() && right.IsEffectivelyCreature()
        && left.GetEffectivePower() <= right.GetEffectivePower());

    private void EndFailedPowerDurations()
    {
        if (_powerDurations != 0) EndFailedDurations();
    }

    internal void PoolChanged()
    {
        if (!_hadPoolReader) return;
        _generation++;
        SyncAbilityGrants();
    }

    internal long? ManaReaderRevision => _hadPoolReader && _effects.Any(e =>
        e is IDefinedEffect { Def.ManaRead.ReadsPool: true } && e.IsActive()) ? _boardRevision : null;

    /// <summary>The cache generation: it moves with every invalidation, so a
    /// watcher knows whether any answer can have changed since it last asked.</summary>
    internal long Generation => _generation;

    /// <summary>Set inside <see cref="Observe"/>.</summary>
    private bool _observing;

    /// <summary>
    /// Runs <paramref name="read"/> so that it leaves no trace on the game, for
    /// a watcher that must not change what it watches (the shadow of structural
    /// step 6.5, #4587). The reads inside get fresh answers from caches of their
    /// own, which are thrown away: the game's caches are neither read nor
    /// written. Ability grants are not reconciled (their abilities are on the
    /// bearers as the game last left them) and a re-entered pass is not
    /// reported, so the game's own report of it is not used up.
    /// </summary>
    internal T Observe<T>(Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (_observing) return read();
        var (cache, ptCache, typesCache) = (_cache, _ptCache, _typesCache);
        var generation = _generation;
        _cache = new(ReferenceEqualityComparer.Instance);
        _ptCache = new(ReferenceEqualityComparer.Instance);
        _typesCache = new(ReferenceEqualityComparer.Instance);
        _observing = true;
        try { return read(); }
        finally
        {
            _observing = false;
            (_cache, _ptCache, _typesCache) = (cache, ptCache, typesCache);
            _generation = generation;
        }
    }

    /// <summary>
    /// CR 613 — full invalidate (mirror of <c>TriggerManager.Clear</c>).
    /// Drops every cache entry and advances the generation. Safe to call at
    /// any reset boundary.
    /// </summary>
    public void Clear()
    {
        _cache.Clear();
        _ptCache.Clear();
        _typesCache.Clear();
        BumpGeneration();
    }

    /// <summary>
    /// Sim-only: the list of currently-registered effects.  Exposed so the
    /// <see cref="Majik.Core.Simulation.GameStateCloner"/> can walk the live effects
    /// and re-register sim-cloneable ones on a fresh service for the sandbox.
    /// </summary>
    internal IReadOnlyList<ContinuousEffect> RegisteredEffects => _effects;

    // Most games never register a copy effect. They can answer layer-one type
    // queries without searching every continuous effect for each permanent.
    internal bool HasRegisteredCopyEffect { get; private set; }

    // A battlefield callback may create its static effect on entry, change of control or restoration.
    // Rule 613.7a: each registration inherits the original granting effect's timestamp.
    private CopyGifts? _registeringCopy;

    internal Action RegisterFromCopy(CopyGifts copy, Func<Action> register)
    {
        var previous = _registeringCopy;
        _registeringCopy = copy;
        try { return register(); }
        finally { _registeringCopy = previous; }
    }

    private int _conditionalEffects;
    private int _powerDurations;
    private int _simultaneousDepth;

    /// <summary>Rule 611.2b. The member writes of one rules event share a duration checkpoint.
    /// A nested write joins its enclosing change. Each successive instruction opens its own.</summary>
    internal SimultaneousChange ChangeTogether()
    {
        _simultaneousDepth++;
        return new(this);
    }

    internal readonly struct SimultaneousChange(ContinuousEffectsService service) : IDisposable
    {
        public void Dispose()
        {
            if (--service._simultaneousDepth != 0) return;
            if (service._startingTogether != null) service.StartGroup();
            if (service._conditionalEffects != 0 || service._matchAfterDurations != null) service.EndFailedDurations();
        }
    }

    // A simulation installs the registrations of an already-existing board.
    // Power conditions cannot be judged until the whole board is installed.
    internal bool RestoringSimulationEffects { private get; set; }
    private bool _endingConditionalEffects;
    private Action? _matchAfterDurations;

    // CR 603.10. Only recognition waits. Replacements, registrations and the
    // event bus continue to run while the instruction writes its members.
    internal bool WaitForDurations(TriggerManager triggers)
    {
        if (RestoringSimulationEffects || (_simultaneousDepth == 0 && !_endingConditionalEffects)) return false;
        if (_conditionalEffects == 0 && _matchAfterDurations is null && !_endingConditionalEffects) return false;
        _matchAfterDurations ??= triggers.MatchAfterDurations;
        return true;
    }

    internal bool PreventsUntapDuringStep(Permanent target) =>
        _conditionalEffects != 0 && _effects.Any(e =>
            DefinedEffects.RuleOf(e) is RuleChange.CantUntapDuringStep && e.IsLive() && e.AppliesTo(target));

    /// <summary>CR 611.2b: settle after a real change, before priority or SBAs.
    /// A control teardown can make more durations fail.</summary>
    internal void EndFailedDurations()
    {
        if (_simultaneousDepth != 0 || _endingConditionalEffects || RestoringSimulationEffects) return;
        if (_conditionalEffects == 0 && _matchAfterDurations == null) return;
        _endingConditionalEffects = true;
        try
        {
            while (_conditionalEffects != 0)
            {
                // Read the complete board before changing even one effect's applicability.
                // Each nonempty pass removes every failure permanently before the next read.
                List<BoundDuration>? failed = null;
                foreach (var effect in _effects)
                    if (effect is DefinedEffect { Condition: { } duration }
                        && (effect.TrackedObjectGone() || !duration.Holds(this)))
                        (failed ??= []).Add(duration);

                if (failed is null) break;
                foreach (var duration in failed) duration.End();
                Drop(static effect => effect is DefinedEffect { Condition.Ended: true });
            }
        }
        finally { _endingConditionalEffects = false; }
        if (_matchAfterDurations is { } match)
        {
            _matchAfterDurations = null;
            match();
        }
    }

    private List<(DefinedEffect Effect, ResolutionContext? Resolution)>? _startingTogether;

    // CR 611.2b. The new effects of a group all test whether they can begin on the
    // same board. Applying the first pump cannot decide whether its peers start.
    private void StartGroup()
    {
        _simultaneousDepth++;
        try
        {
            while (_startingTogether is { } pending)
            {
                _startingTogether = null;
                pending.RemoveAll(entry => entry.Effect.TrackedObjectGone() || !entry.Effect.Condition!.CanStart(this, entry.Resolution));
                foreach (var entry in pending) Install(entry.Effect);
            }
        }
        finally { _simultaneousDepth--; }
    }

    private void CountDuration(BoundDuration duration, int change)
    {
        _conditionalEffects += change;
        if (duration.ReadsPower) _powerDurations += change;
    }

    public void Register(ContinuousEffect effect) => Register(effect, null);

    internal void Register(ContinuousEffect effect, ResolutionContext? resolution)
    {
        if (effect == null) throw new ArgumentNullException(nameof(effect));
        if (!RestoringSimulationEffects && effect is DefinedEffect { Condition: { } duration } defined)
        {
            if (_simultaneousDepth != 0)
            {
                effect.StampTrackedObjects();
                (_startingTogether ??= []).Add((defined, resolution));
                return;
            }
            // CR 611.2b: a duration that failed before applying does nothing.
            if (!duration.CanStart(this, resolution)) return;
        }
        Install(effect);
    }

    private void Install(ContinuousEffect effect)
    {
        if (effect is DefinedEffect { Condition: { } duration }) CountDuration(duration, 1);
        if (effect is IDefinedEffect defined && defined.Def.ManaRead.ReadsPool) _hadPoolReader = true;
        _registeringCopy?.StampStaticAbility(effect);
        // CR 514.2 — stamp the registration turn so a controller-keyed "until
        // your next turn" effect can survive its own creation turn's untap and
        // expire only at its controller's NEXT untap step (see
        // ExpireAtControllersNextUntap). Harmless for all other effects.
        effect.CreatedOnTurn = _currentTurnNumber;
        // CR 609.7 — the object whose spell or ability is resolving made it; the
        // origin of the abilities it adds (AbilityOrigin).
        effect.CreatedBy ??= DamageSourceScope.SourceOf(DamageSourceScope.Current) as Majik.Core.Cards.ICard;
        // CR 400.7 / 611.3a — a static ability's effect remembers whether its
        // source was on the battlefield as it was registered (see
        // StaticAbilityEffect.HasEnded).
        if (effect is StaticAbilityEffect staticEffect) staticEffect.NoteRegistered();
        // CR 400.7 / 611.2c — a created effect applies to the objects it
        // tracks as they are now; a zone change makes them new objects.
        effect.StampTrackedObjects();
        // CR 608.2h — and it may ask about its source as it is now.
        effect.NoteSourceObject();
        _effects.Add(effect);
        NoteAbilityTaker(effect);
        if (DefinedEffects.GrantOf(effect) is not null) _grantEffects.Add(effect);
        TrackSelfAbilityGrant(effect);
        if (effect.Layer == Layer.Copy) HasRegisteredCopyEffect = true;
        if (effect.Layer == Layer.Text || effect.Layer == Layer.Copy && effect is not DefinedEffect { Copy: not null })
            _hasNameLayerEffect = true;
        effect.OnRegistered(this);
        // CR 613 — an effect's existence/applicability frequently gates on its
        // SOURCE permanent's state (IsActive() ⇒ source on battlefield; "you
        // control" ⇒ source's controller; etc.). Wire the source to this
        // service so its zone/control/tap/counter/ability mutations bump the
        // generation and invalidate the cache. In production every battlefield
        // permanent already carries ActiveEffects; this also covers sources
        // that callers forgot to wire. Never overwrites an existing link.
        if (effect.Source is { ActiveEffects: null } src)
        {
            src.ActiveEffects = this;
        }
        BumpGeneration();
        // CR 613 — log-only surface for the portal action log. Public info
        // (battlefield), no per-viewer masking. Null bus (sim / unit
        // construction) → silently skipped.
        if (_eventBus is { } bus) bus.Publish(new ContinuousEffectAddedEvent(effect));
        else EndFailedPowerDurations();
    }

    /// <summary>
    /// CR 800.4a — <paramref name="player"/> has left the game: every effect
    /// that gives them control of an object ends. Each one's teardown restores
    /// the control it replaced (CR 800.4c exiles the object when that
    /// controller has left too).
    /// </summary>
    internal void EndControlGivenTo(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var theirs = _effects.OfType<DefinedEffect>()
            .Where(e => e.Control is not null && ReferenceEquals(e.NamedPlayer, player))
            .ToList();
        EndedSince?.AddRange(theirs);
        using var change = ChangeTogether();
        foreach (var effect in theirs) Unregister(effect);
    }

    public void Unregister(ContinuousEffect effect)
    {
        // CR 613 — fire the teardown hook (e.g. restore a temporarily swapped
        // controller) only if the effect was actually registered here.
        if (_startingTogether != null)
        {
            for (var i = 0; i < _startingTogether.Count; i++)
                if (ReferenceEquals(_startingTogether[i].Effect, effect))
                {
                    _startingTogether.RemoveAt(i);
                    return;
                }
        }
        if (_effects.Remove(effect))
        {
            _abilityTakers.Remove(effect);
            if (effect is DefinedEffect { Condition: { } duration }) CountDuration(duration, -1);
            _grantEffects.Remove(effect);
            UntrackSelfAbilityGrant(effect);
            effect.OnExpired();
            BumpGeneration();
            // Log-only removal surface — only when an effect was actually
            // dropped (no spurious line for unregistering an unknown effect).
            _eventBus?.Publish(new ContinuousEffectRemovedEvent(effect));
        }
        if (_eventBus is null) EndFailedPowerDurations();
    }

    /// <summary>
    /// Drop every effect that has ended (<see cref="ContinuousEffect.HasEnded"/>).
    /// An effect that only does not apply right now stays: a static ability
    /// whose condition is false (Dragon's Rage Channeler without delirium,
    /// CR 611.3a) or whose source has not entered yet (Equipment in the
    /// library) must apply again once the condition holds (#3805).
    /// </summary>
    /// <summary>How many times <see cref="Prune"/> has run: a simultaneous move
    /// prunes once, not once per card (#5293).</summary>
    internal long PruneCount { get; private set; }

    public void Prune()
    {
        PruneCount++;
        // CR 613 — an effect that mutated real game state on registration must
        // restore it when it is dropped for going inactive (e.g. a temporary
        // control swap whose target left the battlefield).
        using var change = ChangeTogether();
        Drop(e => e is not DefinedEffect { Condition: not null } && (e.HasEnded() || e.TrackedObjectGone()));
        // Effects may have changed AND permanents may have left play; clear
        // opportunistically to bound cache growth, and bump so any survivor's
        // recompute reflects the dropped effects.
        _cache.Clear();
        _ptCache.Clear();
        _typesCache.Clear();
        BumpGeneration();
    }

    /// <summary>
    /// Compute the current characteristics of a creature by applying all
    /// matching effects in layer order. Starts from printed values, runs
    /// effects, returns the final working set.
    /// </summary>
    public CreatureCharacteristics Compute(Creature creature)
    {
        return (CreatureCharacteristics)Compute((Permanent)creature);
    }

    /// <summary>
    /// CR 613 — compute the current characteristics of any permanent by
    /// applying all matching effects in layer order. For creatures this
    /// returns a <see cref="CreatureCharacteristics"/> (so existing
    /// creature-side mutators keep working via the
    /// <see cref="ContinuousEffect.Apply(PermanentCharacteristics)"/>
    /// default dispatch); for non-creature permanents it returns a plain
    /// <see cref="PermanentCharacteristics"/>.
    /// </summary>
    public PermanentCharacteristics Compute(Permanent permanent)
    {
        if (permanent == null) throw new ArgumentNullException(nameof(permanent));
        // A fresh cached result needs no pass, so a nested read served from
        // the cache is not a re-entry.
        if (_cache.TryGetValue(permanent, out var cached) && cached.gen == _generation)
        {
            var clone = CloneLayered(cached.chars, permanent);
            ApplyCounterPostlude(clone, permanent);
            return clone;
        }
        if (!EnterPass(permanent, PassKind.Full))
        {
            // Re-entered for the same permanent: an effect's applicability
            // depends on the pass it is part of. Answer with the printed
            // characteristics rather than recurse until the stack overflows.
            var printed = SeedPrintedCharacteristics(permanent);
            ApplyCounterPostlude(printed, permanent);
            return printed;
        }
        try { return ComputeCore(permanent); }
        finally { ExitPass(permanent, PassKind.Full); }
    }

    // The cached layer result has the current keywords. Only P/T counters are
    // added by Compute's postlude, so keyword queries do not need its defensive clone.
    internal bool ContainsKeyword(Permanent permanent, string keyword, string? alternate)
    {
        var keywords = KeywordsForRead(permanent);
        return keywords.Contains(keyword) || alternate is not null && keywords.Contains(alternate);
    }

    internal int CountKeywordInstances(Permanent permanent, string keyword) =>
        KeywordsForRead(permanent).InstancesOf(keyword);

    private KeywordSet KeywordsForRead(Permanent permanent) =>
        _cache.TryGetValue(permanent, out var cached) && cached.gen == _generation
            ? cached.chars.Keywords : Compute(permanent).Keywords;

    private enum PassKind { Full, Keywords, Colors, Types, Names }

    /// <summary>The layer passes running on this thread, by service and
    /// permanent. A pass is synchronous, so a thread-local set sees exactly
    /// the nesting of the current computation.</summary>
    [ThreadStatic] private static HashSet<(ContinuousEffectsService, Permanent, PassKind)>? t_passes;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Permanent, object> ReportedReentry = new();

    /// <summary>CR 613 — an effect whose applicability reads the very pass it
    /// is part of would recurse without end (a stack overflow cannot be
    /// caught and would end the process). Detect the re-entry, report it once
    /// per permanent as a contained fault, and let the caller fall back.</summary>
    private bool EnterPass(Permanent permanent, PassKind kind)
    {
        t_passes ??= new HashSet<(ContinuousEffectsService, Permanent, PassKind)>();
        if (t_passes.Add((this, permanent, kind))) return true;
        if (!_observing && ReportedReentry.TryAdd(permanent, new object()))
        {
            // Nothing is thrown: the report carries where it was raised
            // (new StackTrace()), so a fault signature names the re-entry
            // (#3890), not "no engine frame".
            var reentry = Majik.Core.Game.EngineDiagnostics.WithOrigin(
                new InvalidOperationException($"Layer pass re-entered for {permanent.Name} ({kind})."),
                new System.Diagnostics.StackTrace());
            Majik.Core.Game.EngineDiagnostics.Report(reentry,
                $"{permanent.Name}: a continuous effect's applicability depends on the layer pass it is part of (CR 613); its printed characteristics were used for the inner read");
        }
        return false;
    }

    private void ExitPass(Permanent permanent, PassKind kind) => t_passes?.Remove((this, permanent, kind));

    private PermanentCharacteristics ComputeCore(Permanent permanent)
    {
        var genAtEntry = _generation;

        // ----- (b) generation-counter cache -----------------------------
        // Serve a fresh-generation cached LAYERED result if present. The
        // returned value is a defensive clone (some callers read-mutate the
        // working set), with the cheap Layer-7c counter delta re-applied on
        // top per-call (counters are excluded from the cache — see the field
        // INVARIANT note).
        if (_cache.TryGetValue(permanent, out var entry) && entry.gen == genAtEntry)
        {
            var clone = CloneLayered(entry.chars, permanent);
            ApplyCounterPostlude(clone, permanent);
            return clone;
        }

        // ----- (a) zero-effect fast path --------------------------------
        // With no continuous effects registered, the entire CR-613 layer
        // pipeline (SyncAbilityGrants / the LINQ filter /
        // GroupBy / per-layer TopoSort) collapses to "printed values + the
        // Layer-7c counter delta". This is a strict simplification under the
        // _effects.Count == 0 precondition — behaviourally identical to the
        // full path, just allocation-free. Cache the printed (layered) result
        // and re-apply the counter delta on the returned clone.
        if (_effects.Count == 0)
        {
            var printed = SettleCreatureTypes(SeedPrintedCharacteristics(permanent));
            KeywordCounters.On(permanent).ApplyRest(printed);
            ApplyCharacteristicDefiningPowerToughness(printed, permanent);
            ApplyOwnPowerToughnessModifier(printed, permanent);
            _cache[permanent] = (genAtEntry, printed);
            var result = CloneLayered(printed, permanent);
            ApplyCounterPostlude(result, permanent);
            return result;
        }

        var chars = SeedPrintedCharacteristics(permanent, SelfGrantedKeywords(permanent));

        var applicable = _effects
            .Where(e => e.ChangesCharacteristics)
            .Where(e => e.IsLive() && e.AppliesTo(permanent))
            .Where(e => !IsLost(e))
            .ToList();

        // CR 613.1c / 613.7b — creature-row upgrade for animated NON-creature
        // permanents (manlands: Creeping Tar Pit, Mutavault, Blinkmoth Nexus;
        // Earthbend on a Land; Karn-animated artifacts). A Land/Artifact built
        // as a non-Creature C# instance seeds a plain
        // PermanentCharacteristics with no P/T slot, so a Layer-7b "becomes a
        // 0/0" set-base and the Layer-7c counter postlude have nowhere to
        // land. When a Layer-4 effect in this Compute pass grants
        // CardType.Creature to the permanent, re-seed the working set as a
        // CreatureCharacteristics with base P/T 0/0 BEFORE the pipeline runs,
        // so the animated form's P/T surfaces through Compute (and therefore
        // combat math, which reads it). Printed Creature instances already
        // seed a creature row above, so this only fires for the animate case.
        if (chars is not CreatureCharacteristics && GrantsCreatureType(permanent, applicable))
        {
            chars = ReseedAsCreatureRow(chars, permanent);
        }

        // CR 613.8 — group by layer, then dependency-sort within each group.
        // An effect with parts in layer 6 and a later layer is in both.
        var byLayer = applicable
            .Where(e => e.GrantsAbilitiesBeforeItsLayer)
            .Select(e => (Layer: (int)Layer.Abilities, Effect: e))
            .Concat(applicable.Select(e => (Layer: (int)e.Layer, Effect: e)))
            .GroupBy(step => step.Layer, step => step.Effect)
            .OrderBy(g => g.Key);

        // CR 613.4a — the object's own characteristic-defining P/T applies in
        // layer 7a: after layers 1-6, before every other layer-7 effect. Its own
        // "gets +N/+N" ability applies in 7c (613.4c), after every 7b set and
        // before a 7d switch; modifications commute, so first in 7c will do.
        var typed = false;
        var defined = false;
        var modified = false;
        var counters = KeywordCounters.On(permanent);
        foreach (var group in byLayer)
        {
            if (!typed && group.Key > (int)Layer.Type)
            {
                SettleCreatureTypes(chars);
                typed = true;
            }
            if (group.Key > (int)Layer.Abilities) counters.ApplyRest(chars);
            if (!defined && group.Key >= (int)Layer.PT_Cda)
            {
                ApplyCharacteristicDefiningPowerToughness(chars, permanent);
                defined = true;
            }
            if (!modified && group.Key >= (int)Layer.PT_Modify)
            {
                ApplyOwnPowerToughnessModifier(chars, permanent);
                modified = true;
            }
            foreach (var effect in TopoSortByDependencies(group.ToList()))
            {
                if (group.Key == (int)Layer.Abilities) counters.ApplyBefore(chars, effect.Timestamp);
                // CR 707.2 — what a copy effect copies is the object's own; any other
                // effect adds, and a keyword it adds says whose effect it was.
                chars.Keywords.Applying = effect.Layer == Layer.Copy ? null : effect.Origin;
                effect.ApplyIn((Layer)group.Key, chars);
                chars.Keywords.Applying = null;
                if (group.Key == (int)Layer.PT_Switch && chars is CreatureCharacteristics creatureRow)
                    creatureRow.Switched = !creatureRow.Switched;
            }
        }
        if (!typed) SettleCreatureTypes(chars);
        counters.ApplyRest(chars);
        if (!defined) ApplyCharacteristicDefiningPowerToughness(chars, permanent);
        if (!modified) ApplyOwnPowerToughnessModifier(chars, permanent);

        // Cache the LAYERED result against the generation we SEEDED from
        // (genAtEntry), not the possibly-bumped current value — see the
        // snapshot note at the top of this method. Counter delta excluded
        // (field INVARIANT); re-apply it only to the returned value.
        _cache[permanent] = (genAtEntry, chars);
        var computed = CloneLayered(chars, permanent);
        ApplyCounterPostlude(computed, permanent);
        return computed;
    }

    /// <summary>
    /// CR 613 / 708.2 — current (power, toughness) of a creature after the full
    /// layer pipeline + Layer-7c counter postlude, served from a dedicated
    /// SCALAR cache so the hot P/T read path allocates nothing on a cache hit.
    ///
    /// <para>This is the zero-allocation fast lane behind
    /// <see cref="Creature.GetPower"/> / <see cref="Creature.GetToughness"/>.
    /// On a hit it returns two ints without cloning the layered working set or
    /// touching any HashSet; on a miss it falls back to the full
    /// <see cref="Compute(Permanent)"/> (populating BOTH the layered and the
    /// scalar caches) and returns the freshly-computed P/T. The value is
    /// identical to reading <c>Compute(creature).Power/.Toughness</c> — the
    /// scalar cache is keyed by the same generation, so any P/T-affecting
    /// mutation (anthem register/unregister, base-P/T setter, counter add/
    /// remove, strip, EOT expiry, CDA input via the event bus) invalidates it
    /// in lock-step with the layered cache.</para>
    /// </summary>
    public (int Power, int Toughness) ComputePowerToughness(Creature creature)
    {
        if (creature == null) throw new ArgumentNullException(nameof(creature));

        var genAtEntry = _generation;

        // Zero-allocation hit: fresh-generation scalar entry → return the two
        // ints directly. No CloneLayered, no HashSet allocations.
        if (_ptCache.TryGetValue(creature, out var pt) && pt.gen == genAtEntry)
        {
            return (pt.power, pt.toughness);
        }

        // Miss → run the full pipeline once (this also (re)populates the layered
        // _cache). Compute folds in the Layer-7c counter postlude, so the P/T it
        // returns is final. Store the scalars against the generation we SEEDED
        // from — matching Compute's own cache-store discipline (mid-pass grant
        // side-effects may have bumped _generation; keying on genAtEntry keeps
        // this entry invalidated exactly when the layered entry is).
        // CR 711 — a Creature C# instance can compute as a NON-creature when
        // flipped to a non-creature DFC back (a planeswalker back), in which
        // case the result is a plain PermanentCharacteristics carrying no P/T.
        // Treat that as 0/0 (it is not currently a creature; the
        // creature-death SBA gates on effective creature-ness, so the 0
        // toughness never wrongly kills it).
        var computed = Compute((Permanent)creature);
        var (power, toughness) = computed is CreatureCharacteristics cc
            ? (cc.Power, cc.Toughness)
            : (0, 0);
        _ptCache[creature] = (genAtEntry, power, toughness);
        return (power, toughness);
    }

    /// <summary>
    /// CR 613.1 — seed a permanent's printed/static working set: printed P/T
    /// (creatures), printed card types + subtypes, printed keyword markers,
    /// and the printed/static colour set. SHARED by both the zero-effect fast
    /// path and the full layer pipeline so the two can never diverge.
    /// </summary>
    /// <param name="granted">Ability objects to leave out: the ones grants put on the
    /// permanent, for a reader that applies the grants itself (the layer engine's capture).</param>
    internal static PermanentCharacteristics SeedPrintedCharacteristics(
        Permanent permanent, HashSet<IAbility>? granted = null)
    {
        if (permanent.IsFaceDown) return SeedFaceDown(permanent, granted);

        // CR 712.8e — a transforming permanent with its back face up has the
        // back face's characteristics: every read below goes through
        // Card.UpBackFace. A back face that is not a creature (a planeswalker)
        // has no power or toughness.
        PermanentCharacteristics chars;
        var selection = Definitions.SelectedFaces.Multi(permanent);
        if (selection is { } selected && selected.TypeLine.Any(p => p.Types.Contains(CardType.Creature)))
        {
            chars = new CreatureCharacteristics
            {
                Power = selected.Power ?? permanent.PrintedPowerToughness?.Power ?? 0,
                Toughness = selected.Toughness ?? permanent.PrintedPowerToughness?.Toughness ?? 0,
                CharacteristicPowerToughness = permanent.CharacteristicPowerToughness,
                PowerToughnessModifier = permanent.PowerToughnessModifier,
            };
        }
        else if (selection is not null) chars = new PermanentCharacteristics();
        else if (permanent is Creature creature && creature.UpBackFace is not { IsCreature: false })
        {
            chars = new CreatureCharacteristics
            {
                Power = creature.BasePower,
                Toughness = creature.BaseToughness,
                CharacteristicPowerToughness = creature.CharacteristicPowerToughness,
                PowerToughnessModifier = creature.PowerToughnessModifier,
            };
        }
        else if (permanent.UpBackFace is { IsCreature: true } back)
        {
            // CR 712.8e, 111.10i — a front face that is no creature with a
            // creature back face up (an Incubator token as a Phyrexian).
            chars = new CreatureCharacteristics { Power = back.Power, Toughness = back.Toughness };
        }
        else
        {
            chars = new PermanentCharacteristics();
        }

        // CR 707.2 / 613.2 (Layer 1) — seed the printed name + mana cost;
        // CopyEffects (Layer 1) overwrites them when this
        // permanent is a copy. Read back via GetEffectiveName / GetEffectiveManaCost.
        chars.Names = CardNames.Printed(permanent, selection);
        chars.ManaCost = selection?.Cost ?? permanent.ManaCost;
        // Seed printed types; Layer 4 effects add/remove on top.
        foreach (var t in permanent.CardTypes) chars.Types.Add(t);
        // Seed printed subtypes; Layer 4 effects add/remove on top.
        foreach (var st in permanent.Subtypes) chars.Subtypes.Add(st);
        // CR 205.4 / 613.1d — seed printed supertypes; layer 4 effects
        // add and remove on top. Mirrors the colour-set seed below.
        foreach (var sup in permanent.Supertypes) chars.Supertypes.Add(sup);
        // Every keyword of the face that is up, lost or not: layer 6 takes them in its turn.
        foreach (var ability in permanent.AbilitiesOnUpFace)
        {
            if (KeywordAbility.NameOf(ability) is not { } keyword || granted?.Contains(ability) == true) continue;
            chars.Keywords.AddInstance(keyword);
            if (ability is KeywordAbility { Arg: { } value }) chars.KeywordValues.Add((keyword, value));
        }
        // A back face's keywords, also when its card has no controller yet to
        // attach their markers to.
        foreach (var kw in permanent.UpBackFace?.Keywords ?? Array.Empty<string>())
        {
            chars.Keywords.Add(kw);
        }
        // CR 105 / 613.1e — seed the printed/static colour set (mana-cost
        // pips + colour indicator + token override + Devoid). Layer 5
        // SET / ADD colour effects mutate this on top.
        foreach (var c in Majik.Core.Cards.CardColors.GetColors(permanent))
        {
            chars.Colors.Add(c);
        }

        return chars;
    }

    /// <summary>
    /// CR 708.2a, 613.2b — what the layers start from for a face-down
    /// permanent, whatever card is under it: a 2/2 creature with no name, mana
    /// cost, colour, subtype or supertype, and only the abilities face-down
    /// status gives it (cloak's ward). Layer 1b comes after the copy effects of
    /// 1a, so a copy effect on a face-down permanent changes nothing
    /// (<see cref="DefinedEffects.Apply"/>); layers 2-7 apply on top.
    /// </summary>
    private static CreatureCharacteristics SeedFaceDown(Permanent permanent, HashSet<IAbility>? granted)
    {
        var chars = new CreatureCharacteristics { Power = 2, Toughness = 2, Name = "", ManaCost = "" };
        chars.Types.Add(Majik.Core.Cards.Types.CardType.Creature);
        var own = permanent.FaceDownAbilitiesKept(removed: false);
        foreach (var kw in permanent.AbilitiesOnUpFace.OfType<KeywordAbility>())
        {
            if (own?.Contains(kw) != true || granted?.Contains(kw) == true) continue;
            chars.Keywords.AddInstance(kw.Keyword);
            if (kw.Arg is { } value) chars.KeywordValues.Add((kw.Keyword, value));
        }
        return chars;
    }

    /// <summary>CR 205.3d — layer 4 has applied, so the card types are final: an
    /// object that is no creature and not kindred has no creature types.</summary>
    private static PermanentCharacteristics SettleCreatureTypes(PermanentCharacteristics chars)
    {
        if (!chars.Types.CanHaveCreatureTypes()) chars.Subtypes.RemoveWhere(CreatureTypes.IsCreatureType);
        return chars;
    }

    /// <summary>
    /// CR 613.1c — does the Layer-4 (type-changing) pass grant
    /// <see cref="CardType.Creature"/> to a NON-creature
    /// <paramref name="permanent"/>? Drives the creature-row upgrade in
    /// <see cref="Compute(Permanent)"/> so an animated Land/Artifact gets a
    /// P/T row (manlands + Earthbend). Applies ONLY the Type-layer effects
    /// from <paramref name="applicable"/> — in the same dependency order the
    /// full pass uses — to a throwaway type set seeded from the printed
    /// types, then checks for Creature.
    /// </summary>
    private bool GrantsCreatureType(Permanent permanent, List<ContinuousEffect> applicable)
    {
        // Fast exit: no Layer-1 or Layer-4 effect at all → printed types decide, and a
        // non-Creature instance is never printed as a creature here.
        // #3981 — Layer 1 too: a non-creature permanent that becomes a copy of
        // a creature (Shifting Woodland, CR 707.2) is a creature from the copy
        // layer, and needs the creature row for the copied P/T; without it its
        // toughness read 0 and it died to CR 704.5f.
        var typeLayers = applicable
            .Where(e => e.Layer == Layer.Copy || e.Layer == Layer.Type)
            .ToList();
        if (typeLayers.Count == 0) return false;

        // Apply just the copy and Type layers (CR 613.1a, 613.1c), in order, to
        // a probe row seeded from the printed types, honouring the same
        // intra-layer dependency order.
        var probe = new PermanentCharacteristics();
        foreach (var t in SeedPrintedCharacteristics(permanent).Types) probe.Types.Add(t);
        foreach (var layer in typeLayers.GroupBy(e => (int)e.Layer).OrderBy(g => g.Key))
        {
            foreach (var effect in TopoSortByDependencies(layer.ToList()))
            {
                effect.Apply(probe);
            }
        }
        return probe.Types.Contains(Majik.Core.Cards.Types.CardType.Creature);
    }

    /// <summary>
    /// Promote a plain <see cref="PermanentCharacteristics"/> working set to a
    /// <see cref="CreatureCharacteristics"/>, preserving every characteristic
    /// already seeded (types, subtypes, supertypes, keywords, colours). Used
    /// by the creature-row upgrade once a Layer-4 Creature grant is detected.
    /// Its base power and toughness are the card's printed ones (CR 301.7a, a
    /// Vehicle), else 0/0 until a layer-7 effect sets them.
    /// </summary>
    private static CreatureCharacteristics ReseedAsCreatureRow(PermanentCharacteristics src, Permanent permanent)
    {
        var printed = permanent.PrintedPowerToughness;
        var dst = new CreatureCharacteristics
        {
            Power = printed?.Power ?? 0,
            Toughness = printed?.Toughness ?? 0,
            CharacteristicPowerToughness = permanent.CharacteristicPowerToughness,
            PowerToughnessModifier = permanent.PowerToughnessModifier,
        };
        dst.Names = src.Names;
        dst.ManaCost = src.ManaCost;
        foreach (var t in src.Types) dst.Types.Add(t);
        foreach (var st in src.Subtypes) dst.Subtypes.Add(st);
        foreach (var sup in src.Supertypes) dst.Supertypes.Add(sup);
        dst.Keywords.CopyFrom(src.Keywords);
        dst.KeywordValues.AddRange(src.KeywordValues);
        foreach (var c in src.Colors) dst.Colors.Add(c);
        return dst;
    }

    /// <summary>
    /// Deep-copy the layered working set (everything EXCEPT the Layer-7c
    /// counter delta, which is re-applied per-call). Callers may read-mutate
    /// the returned set, so cache hits must never hand back the stored
    /// instance.
    /// </summary>
    private static PermanentCharacteristics CloneLayered(PermanentCharacteristics src, Permanent permanent)
    {
        PermanentCharacteristics dst;
        if (src is CreatureCharacteristics scc)
        {
            dst = new CreatureCharacteristics { Power = scc.Power, Toughness = scc.Toughness, Switched = scc.Switched };
        }
        else
        {
            dst = new PermanentCharacteristics();
        }
        dst.Names = src.Names;
        dst.ManaCost = src.ManaCost;
        foreach (var t in src.Types) dst.Types.Add(t);
        foreach (var st in src.Subtypes) dst.Subtypes.Add(st);
        foreach (var sup in src.Supertypes) dst.Supertypes.Add(sup);
        dst.Keywords.CopyFrom(src.Keywords);
        dst.KeywordValues.AddRange(src.KeywordValues);
        foreach (var c in src.Colors) dst.Colors.Add(c);
        return dst;
    }

    /// <summary>
    /// CR 122.1b — the keywords a permanent's keyword counters give it, applied
    /// in layer 6 in timestamp order with the effects there (CR 613.1f,
    /// 613.7c): "loses all abilities" takes away the counters' keywords put on
    /// before it, not later ones. The layered cache holds them, and a change of
    /// counters ends it (<see cref="Majik.Core.Counters.CounterCollection.InvalidateCharacteristics"/>).
    /// </summary>
    private sealed class KeywordCounters(
        Permanent? holder, List<(Majik.Core.Layers.Timestamp Since, string Keyword)> pending)
    {
        private static readonly KeywordCounters None = new(null, []);
        private int _next;

        public static KeywordCounters On(Permanent permanent)
        {
            if (permanent.Zone != Majik.Core.Zones.ZoneType.Battlefield) return None;
            List<(Majik.Core.Layers.Timestamp Since, string Keyword)>? found = null;
            foreach (var (type, count) in permanent.Counters.All)
            {
                if (count > 0 && Majik.Core.Layers.CounterRules.Keyword(type) is { } keyword)
                    (found ??= []).Add((permanent.Counters.Since(type), keyword));
            }
            if (found is null) return None;
            found.Sort(static (a, b) => a.Since.CompareTo(b.Since));
            return new KeywordCounters(permanent, found);
        }

        public void ApplyBefore(PermanentCharacteristics chars, Majik.Core.Layers.Timestamp stamp)
        {
            while (_next < pending.Count && pending[_next].Since.CompareTo(stamp) < 0)
                Give(chars, pending[_next++].Keyword);
        }

        public void ApplyRest(PermanentCharacteristics chars)
        {
            while (_next < pending.Count) Give(chars, pending[_next++].Keyword);
        }

        // CR 122.1b — a keyword counter gives the permanent the keyword: added, by the
        // permanent that has the counter (nothing records who put it there).
        private void Give(PermanentCharacteristics chars, string keyword)
        {
            chars.Keywords.Applying = new AbilityOrigin(holder);
            chars.Keywords.Add(keyword);
            chars.Keywords.Applying = null;
        }
    }

    private void ApplyCharacteristicDefiningPowerToughness(PermanentCharacteristics chars, Permanent permanent)
    {
        if (chars is not CreatureCharacteristics { CharacteristicPowerToughness: { } ability } cc) return;
        if (Majik.Core.Cards.CharacteristicContext.For(permanent, this) is not { } ctx) return;
        if (ability.Power is { } power) cc.Power = power(ctx);
        if (ability.Toughness is { } toughness) cc.Toughness = toughness(ctx);
    }

    private void ApplyOwnPowerToughnessModifier(PermanentCharacteristics chars, Permanent permanent)
    {
        // CR 113.6 — a static ability that is not characteristic-defining
        // functions only on the battlefield.
        if (chars is not CreatureCharacteristics { PowerToughnessModifier: { } ability } cc) return;
        if (permanent.Zone != Majik.Core.Zones.ZoneType.Battlefield) return;
        if (Majik.Core.Cards.CharacteristicContext.For(permanent, this) is not { } ctx) return;
        cc.Power += ability.Power(ctx);
        cc.Toughness += ability.Toughness(ctx);
    }

    /// <summary>
    /// Layer 7c — +1/+1, -1/-1, and -0/-1 counter P/T adjustment
    /// (CR 122.1g). Applied after other 7c effects per CR 613.7 (counters
    /// last). Only meaningful for creatures. SHARED, and deliberately run
    /// OUTSIDE the cache (post cache-lookup) so counter mutation never has to
    /// bump the generation.
    ///   - +1/+1 and -1/-1 both shift power and toughness.
    ///   - -0/-1 (Wall of Roots cost-counter, Phyrexian Furnace's stress
    ///     cycle) shifts only toughness. The named counter type is opaque to
    ///     the +1/+1 / -1/-1 SBA cancellation (CR 704.5q names only that
    ///     pair), so it can stack to lethal-toughness on Wall of Roots
    ///     without being cancelled out.
    /// </summary>
    private static void ApplyCounterPostlude(PermanentCharacteristics chars, Permanent permanent)
    {
        if (chars is not CreatureCharacteristics cc) return;
        var plus = permanent.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne);
        var minus = permanent.Counters.Count(Majik.Core.Counters.CounterType.MinusOneMinusOne);
        var minusZeroMinusOne = permanent.Counters.Count(Majik.Core.Counters.CounterType.MinusZeroMinusOne);
        var (power, toughness) = (plus - minus, plus - minus - minusZeroMinusOne);
        // CR 613.4c-d — counters apply in 7c, before a switch in 7d: on a row
        // that was switched, what a counter does to power lands on toughness.
        if (cc.Switched) (power, toughness) = (toughness, power);
        cc.Power += power;
        cc.Toughness += toughness;
    }

    /// <summary>
    /// CR 613.8 — Kahn's topological sort within a single layer/sublayer.
    /// Edge: A depends on B (<c>A.DependsOn(B)</c>) ⇒ B must apply before A,
    /// so B has an outgoing edge to A and A's in-degree counts B. Ties broken
    /// by earliest timestamp; same-tick collisions broken by original index
    /// in the group for determinism. If a cycle remains after Kahn drains,
    /// the cycle's members are emitted in timestamp order (then index).
    /// </summary>
    private static IEnumerable<ContinuousEffect> TopoSortByDependencies(IList<ContinuousEffect> group)
    {
        var n = group.Count;
        if (n <= 1)
        {
            foreach (var e in group) yield return e;
            yield break;
        }

        // inDegree[i] = number of effects j in group such that group[i].DependsOn(group[j])
        // (i.e. number of prerequisites of i still unsatisfied).
        var inDegree = new int[n];
        // edges[j] = list of i for which group[i].DependsOn(group[j]) — j unblocks i.
        var edges = new List<int>[n];
        for (var k = 0; k < n; k++) edges[k] = new List<int>();

        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                if (i == j) continue;
                if (group[i].DependsOn(group[j]))
                {
                    edges[j].Add(i);
                    inDegree[i]++;
                }
            }
        }

        // Tie-break: earliest timestamp first; same tick → lowest original index.
        int Compare(int a, int b)
        {
            var c = group[a].Timestamp.CompareTo(group[b].Timestamp);
            return c != 0 ? c : a.CompareTo(b);
        }

        var ready = new List<int>();
        for (var i = 0; i < n; i++)
        {
            if (inDegree[i] == 0) ready.Add(i);
        }

        var emitted = new bool[n];
        var emittedCount = 0;

        while (ready.Count > 0)
        {
            ready.Sort(Compare);
            var next = ready[0];
            ready.RemoveAt(0);
            yield return group[next];
            emitted[next] = true;
            emittedCount++;
            foreach (var dependent in edges[next])
            {
                if (--inDegree[dependent] == 0) ready.Add(dependent);
            }
        }

        if (emittedCount == n) yield break;

        // Cycle fallback — remaining nodes form one or more cycles. CR 613.8
        // says fall back to timestamp order for the cycle members.
        var remaining = new List<int>();
        for (var i = 0; i < n; i++)
        {
            if (!emitted[i]) remaining.Add(i);
        }
        remaining.Sort(Compare);
        foreach (var idx in remaining) yield return group[idx];
    }

    /// <summary>CR 732.1 — while a cost is being paid, the effects whose duration ended with
    /// what was paid (<see cref="Resume"/>); null otherwise.</summary>
    internal List<ContinuousEffect>? EndedSince { get; set; }

    /// <summary>CR 732.1 — what ended <paramref name="effect"/> is undone: it goes on, about the
    /// same objects and with the timestamp it had.</summary>
    internal void Resume(ContinuousEffect effect)
    {
        if (_effects.Contains(effect)) return;
        _effects.Add(effect);
        NoteAbilityTaker(effect);
        if (effect is DefinedEffect { Condition: { } duration })
        {
            duration.Resume();
            CountDuration(duration, 1);
        }
        if (DefinedEffects.GrantOf(effect) is not null) _grantEffects.Add(effect);
        TrackSelfAbilityGrant(effect);
        if (effect is DefinedEffect { Control: { } control } defined) control.Resume(defined);
        BumpGeneration();
    }

    /// <summary>
    /// Drop every effect <paramref name="ended"/> picks: all of them end
    /// together, then each one's teardown runs. A teardown may move an object
    /// (CR 800.4c exiles one), which registers and drops effects of its own, so
    /// none runs while the list is being walked.
    /// </summary>
    private int Drop(Func<ContinuousEffect, bool> ended)
    {
        using var change = ChangeTogether();
        var dropped = new List<ContinuousEffect>();
        _effects.RemoveAll(e =>
        {
            if (!ended(e)) return false;
            dropped.Add(e);
            _abilityTakers.Remove(e);
            if (e is DefinedEffect { Condition: { } duration }) CountDuration(duration, -1);
            _grantEffects.Remove(e);
            UntrackSelfAbilityGrant(e);
            return true;
        });
        EndedSince?.AddRange(dropped);
        if (dropped.Count > 0) BumpGeneration();
        foreach (var effect in dropped)
        {
            effect.OnExpired();
            BumpGeneration();
            // Log-only removal surface; these passes do not go through Unregister.
            _eventBus?.Publish(new ContinuousEffectRemovedEvent(effect));
        }
        return dropped.Count;
    }

    /// <summary>Expire and drop all effects whose duration is "until end of turn".</summary>
    public void ExpireEndOfTurn()
    {
        // CR 514.2 — "until end of turn" effects end in the cleanup step, which
        // undoes e.g. a temporary control swap (Threaten / Act of Treason). A
        // duration of "until <player>'s next turn" replaces it (CR 611.2b).
        Drop(e => e.ExpiresAtEndOfTurn && !e.ExpiresAtControllersNextTurn);
        // Effects dropped → clear opportunistically (bounds growth) and bump.
        _cache.Clear();
        _ptCache.Clear();
        _typesCache.Clear();
        BumpGeneration();
    }

    /// <summary>
    /// CR 514.2 — drop every effect whose duration is "until
    /// <paramref name="controller"/>'s next turn" now that
    /// <paramref name="controller"/>'s turn (number
    /// <paramref name="turnNumber"/>) has begun. Called from the untap step
    /// (<see cref="Majik.Core.Game.TurnDriver"/>) when the active player IS the
    /// expiry controller.
    ///
    /// <para>An effect created during its controller's OWN turn must NOT be
    /// dropped by that same turn's untap step (which has already elapsed by the
    /// time the effect resolves) — it has to persist through the intervening
    /// opponent turn(s) and end at the controller's NEXT untap. We therefore
    /// skip any effect whose <see cref="ContinuousEffect.CreatedOnTurn"/> equals
    /// the current <paramref name="turnNumber"/>. This is exactly what
    /// distinguishes "until your next turn" from "until end of turn": the former
    /// outlives the cleanup of the turn it was created on.</para>
    ///
    /// <para>Fires each dropped effect's <see cref="ContinuousEffect.OnExpired"/>
    /// teardown and publishes a <see cref="ContinuousEffectRemovedEvent"/>,
    /// mirroring <see cref="ExpireEndOfTurn"/>.</para>
    /// </summary>
    public void ExpireAtControllersNextUntap(Player controller, int turnNumber)
    {
        if (controller == null) throw new ArgumentNullException(nameof(controller));

        // An effect made on this turn stays: its controller's untap had already
        // passed, so it lasts until the next one.
        var dropped = Drop(e => e.ExpiresAtControllersNextTurn
            && ReferenceEquals(e.ExpiryController, controller)
            && e.CreatedOnTurn != turnNumber);

        if (dropped > 0)
        {
            _cache.Clear();
            _ptCache.Clear();
            _typesCache.Clear();
            BumpGeneration();
        }
    }

    /// <summary>
    /// CR 613.1f, 611.3a — puts the ability objects of every grant on the
    /// permanents that have the ability now, and takes them off the others.
    /// Characteristic mutations call this before returning. Installing or removing an
    /// ability itself changes the board, so another grant may need a further pass.
    /// </summary>
    public void SyncAbilityGrants() => SyncAbilityGrants(GrantMutation.All);

    private void SyncAbilityGrants(GrantMutation changed)
    {
        if (_grantEffects.Count == 0 || _observing || _syncingAbilityGrants) return;
        _syncingAbilityGrants = true;
        try
        {
            long before;
            do
            {
                before = _generation;
                var otherWrites = OtherEffectsChange();
                var inputs = GrantMutation.None;
                Layers.CharacteristicsView? view = null;
                for (var i = 0; i < _grantEffects.Count; i++)
                {
                    var effect = _grantEffects[i];
                    var grant = DefinedEffects.GrantOf(effect)!;
                    var selector = (Targeting.ViewSelector)((IDefinedEffect)effect).Def.Affects;
                    var reads = CanTakeAbilities || (selector.Reads & otherWrites) != 0
                        ? GrantMutation.All : grant.Reads(selector);
                    inputs |= reads;
                    if (changed == GrantMutation.All || (reads & changed) != 0)
                        Sync(effect, grant, ref view);
                }
                _grantInputs = inputs;
                // Giving or retiring an ability can change the next grant's scope.
                changed = GrantMutation.All;
            } while (before != _generation);
        }
        finally
        {
            _desiredBearers?.Clear();
            _syncingAbilityGrants = false;
        }
    }

    // CR 613.8. A counter, tap or spell can affect a grant through a different
    // continuous effect. Only discard a mutation if those effects cannot write
    // any characteristic its selector reads. Unknown effects may write them all.
    private Layers.CharacteristicSet OtherEffectsChange()
    {
        var writes = Layers.CharacteristicSet.None;
        if (_effects.Count == _grantEffects.Count) return writes;
        foreach (var effect in _effects)
        {
            if (!effect.ChangesCharacteristics || DefinedEffects.GrantOf(effect) is not null) continue;
            if (effect is not IDefinedEffect defined) return Layers.CharacteristicSet.All;
            foreach (var part in defined.Def.Parts) writes |= part.Changes;
        }
        return writes;
    }

    internal void SyncAbilityGrant(ContinuousEffect effect)
    {
        if (_grantEffects.Contains(effect)) SyncAbilityGrants();
    }

    private void Sync(ContinuousEffect effect, AbilityGrant grant, ref Layers.CharacteristicsView? view)
    {
        // CR 613.8 — the effect of a static ability its permanent has lost does not exist.
        if (!effect.IsLive() || IsLost(effect))
        {
            grant.RevokeAll();
            return;
        }

        var desired = _desiredBearers ??= new(ReferenceEqualityComparer.Instance);
        desired.Clear();
        var data = (IDefinedEffect)effect;
        // Rule 613.8. If a selector asks which abilities the object has, reading its
        // materialized results would feed the grant back into its own selection.
        var layered = data.Def.Affects is Majik.Core.Targeting.ViewSelector selector
            && (selector.Reads & Majik.Core.Layers.CharacteristicSet.Abilities) != 0
            && data.You?.Game is { } game && ReferenceEquals(game.Services.Effects, this)
            ? view ??= Majik.Core.Layers.Legacy.LegacyBoard.Capture(game).Compute() : null;
        switch (data.Def.Affects)
        {
            case Majik.Core.Targeting.SourceSelector:
                Consider(data.Anchor);
                break;
            case Majik.Core.Targeting.AttachedToSelector:
                Consider(data.Anchor?.AttachedTo);
                break;
            default:
                if (grant.Candidates is { } candidates)
                {
                    foreach (var candidate in candidates()) Consider(candidate);
                    break;
                }
                foreach (var player in new LiveScope(data.Anchor, data.You, this).Players)
                {
                    var cards = player.Zones.Battlefield.CardsView;
                    for (var i = 0; i < cards.Count; i++)
                        if (cards[i] is Permanent candidate) Consider(candidate);
                }
                break;
        }
        grant.Reconcile(desired);

        void Consider(Permanent? permanent)
        {
            if (permanent is null) return;
            if (permanent.Zone != ZoneType.Battlefield && effect is not DefinedStaticEffect { SelfGrant: not null }) return;
            if (layered is null)
            {
                if (!effect.AppliesTo(permanent)) return;
            }
            else
            {
                if (!layered.TryGet(permanent.Ref, out var row)) return;
                var held = false;
                foreach (var ability in row.Abilities)
                    if (ReferenceEquals(ability.Def, grant.Ability.Def) && ability.Since == effect.Timestamp)
                    {
                        held = true;
                        break;
                    }
                if (!held) return;
            }
            // CR 613.7 — "loses all abilities" takes what is earlier; a later grant stays.
            if (LatestRemovalOf(permanent) is { } removed
                && (grant.IsCopiedValue || removed.CompareTo(effect.Timestamp) > 0)) return;
            desired.Add(permanent);
        }
    }

    /// <summary>
    /// CR 613.1f, 707.2 — where each keyword and ability of <paramref name="permanent"/>
    /// comes from, as the layers have it now: native (its copiable values: printed, or
    /// copied) or added by an effect, with the object that effect came from. The
    /// keywords are answered by the pass that works them out
    /// (<see cref="KeywordSet.Applying"/>); the ability objects by the grant that put
    /// each on the permanent. A grant a copy effect makes is native (CR 707.2); a
    /// keyword object a grant adds takes its keyword's origin, so a keyword printed
    /// and granted is native.
    /// </summary>
    public AbilityOrigins OriginsOf(Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        var keywords = Compute(permanent).Keywords.Added;
        Dictionary<IAbility, AbilityOrigin>? objects = null;
        foreach (var effect in _effects)
        {
            if (DefinedEffects.GrantOf(effect) is not { IsCopiedValue: false } grant) continue;
            foreach (var ability in grant.On(permanent))
            {
                var origin = ability is KeywordAbility keyword
                    ? (keywords.TryGetValue(keyword.Keyword, out var added) ? added : null)
                    : effect.Origin;
                if (origin is null) continue;
                (objects ??= new(ReferenceEqualityComparer.Instance)).TryAdd(ability, origin);
            }
        }
        return new AbilityOrigins(keywords, (IReadOnlyDictionary<IAbility, AbilityOrigin>?)objects ?? AbilityOrigins.None.Objects);
    }

    /// <summary>The ability objects on <paramref name="permanent"/> that grants put there.</summary>
    internal HashSet<IAbility>? GrantedAbilityObjects(Permanent permanent, bool includeCopied = true)
    {
        HashSet<IAbility>? granted = null;
        foreach (var effect in _effects)
        {
            if (DefinedEffects.GrantOf(effect) is not { } grant || (!includeCopied && grant.IsCopiedValue)) continue;
            if (grant.On(permanent) is not { Count: > 0 } abilities) continue;
            (granted ??= new(ReferenceEqualityComparer.Instance)).UnionWith(abilities);
        }
        return granted;
    }

    /// <summary>
    /// CR 101.1, 509.1a, 613.11 — one plus the live additional blocking permissions,
    /// or null for any number of attackers.
    /// </summary>
    public long? BlockingCapacity(Permanent blocker)
    {
        ArgumentNullException.ThrowIfNull(blocker);
        long capacity = 1;
        foreach (var effect in _effects)
        {
            if (effect.Layer != Layer.Rules
                || DefinedEffects.RuleOf(effect) is not RuleChange.BlockCapacity rule
                || effect is not IDefinedEffect data
                || !effect.IsLive() || !effect.AppliesTo(blocker)) continue;
            if (rule.Additional is not { } additional) return null;
            // CR 107.1b — a negative quantity cannot reduce the number of additional blocks.
            capacity += Math.Max(0, LiveDefinition.Evaluate(additional, new LiveScope(data.Anchor, data.You, this)));
        }
        return capacity;
    }

    internal int BlockEachAttackerRequirements(Permanent blocker)
    {
        var count = 0;
        foreach (var effect in _effects)
            if (effect.Layer == Layer.Rules && DefinedEffects.RuleOf(effect) is RuleChange.MustBlockEachAttacker
                && effect.IsLive() && effect.AppliesTo(blocker)) count++;
        return count;
    }

    /// <summary>
    /// CR 509.1b — return true iff every active
    /// <see cref="RuleEffects.BlockableOnlyBy"/> effect of
    /// <paramref name="attacker"/> accepts <paramref name="blocker"/>.
    /// Multiple such effects intersect (any single rejecting effect forbids
    /// the block). Returns true when no restriction is registered.
    /// </summary>
    public bool CanBlockUnderExceptByRestrictions(Permanent attacker, Permanent blocker)
    {
        if (attacker == null) throw new ArgumentNullException(nameof(attacker));
        if (blocker == null) throw new ArgumentNullException(nameof(blocker));
        foreach (var e in _effects)
        {
            if (e is not DefinedEffect { Rule.Blockers: { } allowed } r) continue;
            if (!r.IsLive()) continue;
            if (!ReferenceEquals(r.Anchor, attacker)) continue;
            if (!allowed(blocker)) return false;
        }
        return true;
    }

    /// <summary>
    /// True iff any registered <see cref="RuleEffects.Cant(CombatRestriction, Permanent?, bool)"/>
    /// effect matches <paramref name="restriction"/> and either targets
    /// <paramref name="creature"/> directly or has no target (a mass effect
    /// applying to every creature). Consulted by the combat validator
    /// before accepting an attack / block declaration.
    /// </summary>
    public bool HasRestriction(Creature creature, CombatRestriction restriction)
    {
        if (creature == null) throw new ArgumentNullException(nameof(creature));
        foreach (var e in _effects)
        {
            if (MatchesCombatRestriction(e, creature, restriction)) return true;
        }
        return false;
    }

    /// <summary>
    /// <see cref="Permanent"/> overload of
    /// <see cref="HasRestriction(Creature, CombatRestriction)"/>: an animated
    /// non-Creature combatant (a manland, an earthbended land) is checked for
    /// every restriction a creature is, the predicate family (Ensnaring Bridge)
    /// included, with its power read through the layers (#4352).
    /// </summary>
    public bool HasRestriction(Permanent permanent, CombatRestriction restriction)
    {
        if (permanent == null) throw new ArgumentNullException(nameof(permanent));
        foreach (var e in _effects)
        {
            if (MatchesCombatRestriction(e, permanent, restriction)) return true;
        }
        return false;
    }

    /// <summary>True iff <paramref name="effect"/> is an active effect of the
    /// queried <paramref name="restriction"/> that reaches
    /// <paramref name="creature"/> — either via its dynamic predicate
    /// (Ensnaring Bridge), a direct target match, or a mass effect
    /// (no target). #4352 — any permanent: a land animated into a creature
    /// is restricted like any other creature (CR 508.1c, 509.1b).</summary>
    private static bool MatchesCombatRestriction(
        ContinuousEffect effect, Permanent creature, CombatRestriction restriction) =>
        DefinedEffects.RuleOf(effect) is { } rule
        && rule == RuleEffects.ChangeFor(restriction)
        && effect.IsLive()
        && effect.AppliesTo(creature);

    /// <summary>
    /// CR 305.7 — true while an effect sets <paramref name="permanent"/>'s land
    /// subtypes to a basic land type (Blood Moon, Magus of the Moon, Harbinger
    /// of the Seas, Spreading Seas): the land loses every ability generated
    /// from its rules text and its old land types, and has only the intrinsic
    /// mana ability of each basic land type it now has (CR 305.6). Everything
    /// that lists a land's abilities reads this: its mana abilities
    /// (<see cref="EffectiveManaAbilities"/>), the activated abilities a
    /// player is offered and may activate, and its triggered abilities. The
    /// abilities come back when the effect ends.
    /// </summary>
    public bool LosesRulesTextAbilities(Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        foreach (var e in _abilityTakers)
        {
            if (e is not IDefinedEffect data || !SetsLandTypes(data.Def)) continue;
            if (!e.IsLive() || !e.AppliesTo(permanent)) continue;
            return true;
        }
        return false;
    }

    private static bool SetsLandTypes(Majik.Core.Layers.ContinuousEffectDef def)
    {
        foreach (var part in def.Parts)
            if (part is Majik.Core.Layers.LayerPart.Type { Change: Majik.Core.Layers.TypeChange.SetLandSubtypes }) return true;
        return false;
    }

    // Rule 613.1a, 613.1d — use the winning copy's type line before choosing the objects of a type effect.
    private static Majik.Core.Layers.ObjectCharacteristics? CopyLayerValues(Card card) =>
        card is Permanent { ActiveEffects: { } service } p
            && CopyGifts.Latest(service, p)?.Def.Parts[0] is Majik.Core.Layers.LayerPart.Copy copy
                ? copy.Spec.Values : null;

    /// <summary>The card types the layers start from (CR 613.1), for the filter of
    /// an effect of layer 4 or earlier (<see cref="LiveScope.BeforeTypeLayer"/>).</summary>
    internal static bool SeedHasType(Card card, Majik.Core.Cards.Types.CardType type) =>
        card is Permanent { IsFaceDown: true }
            ? type == Majik.Core.Cards.Types.CardType.Creature
            : CopyLayerValues(card)?.Types.Contains(type) ?? card.CardTypes.Contains(type);

    /// <summary><see cref="SeedHasType"/> for a subtype.</summary>
    internal static bool SeedHasSubtype(Card card, Majik.Core.Cards.Types.CardSubtype subtype) =>
        card is not Permanent { IsFaceDown: true }
        && (CopyLayerValues(card)?.Subtypes.Contains(subtype) ?? card.Subtypes.Contains(subtype));

    internal static bool SeedHasSupertype(Card card, Majik.Core.Cards.Types.CardSupertype supertype) =>
        card is not Permanent { IsFaceDown: true }
        && (CopyLayerValues(card)?.Supertypes.Contains(supertype) ?? card.Supertypes.Contains(supertype));
    internal bool ForbidsEnchanting(Permanent host, bool entering) =>
        _effects.Any(effect => DefinedEffects.RuleOf(effect) is Majik.Core.Layers.RuleChange.CantBeEnchanted rule
            && (entering || !rule.KeepsExisting) && effect.IsLive() && effect.AppliesTo(host));

    /// <summary>
    /// CR 602.5 / 605.1a — true iff any registered
    /// <see cref="RuleEffects.CantActivate"/> effect reaches
    /// <paramref name="permanent"/>. Consulted by the activation path
    /// before pushing an ability to the stack.
    ///
    /// When <paramref name="isManaAbility"/> is true, restrictions whose
    /// <c>ExcludesManaAbilities</c> is
    /// true do not match — mana abilities (CR 605) bypass the "can't
    /// activate non-mana abilities" lockout.
    /// </summary>
    public bool HasActivationRestriction(Permanent permanent, bool isManaAbility = false)
    {
        if (permanent == null) throw new ArgumentNullException(nameof(permanent));
        foreach (var e in _effects)
        {
            if (DefinedEffects.RuleOf(e) is not Majik.Core.Layers.RuleChange.CantActivate rule) continue;
            if (!e.IsLive()) continue;
            if (isManaAbility && rule.ExcludesManaAbilities) continue;
            if (e.AppliesTo(permanent)) return true;
        }
        return false;
    }

    /// <summary>
    /// CR 205.4 / CR 613.1d — current (effective) supertype set of a
    /// permanent after the Layer-4 type-changing pass, including a granted
    /// one (<see cref="TypeEffects.GrantSupertype(Permanent, Majik.Core.Cards.Types.CardSupertype)"/>, the
    /// Ring-bearer "is legendary" clause). Mirrors the <c>Compute(perm).Colors</c> read behind
    /// <see cref="Permanent.GetEffectiveColors"/>: it runs the full layer
    /// pipeline and returns the resulting supertype set. The legend-rule and
    /// other supertype-sensitive SBAs read through this so a granted
    /// Legendary is honoured and revoked with the granting effect.
    /// </summary>
    public IReadOnlySet<Majik.Core.Cards.Types.CardSupertype> EffectiveSupertypes(Permanent perm)
    {
        if (perm == null) throw new ArgumentNullException(nameof(perm));
        return Compute(perm).Supertypes;
    }

    /// <summary>The current name after copy and text effects (Rules 613.1a, 613.1c).</summary>
    public string EffectiveName(Permanent perm) => EffectiveNames(perm).Display;

    // Most games have only printed names and ordinary copy effects. A text effect
    // (Rule 123.6c), or a custom layer-one effect, needs the ordered name layers.
    private bool _hasNameLayerEffect;

    internal ObjectNames EffectiveNames(Permanent perm)
    {
        if (_hasNameLayerEffect)
        {
            if (_cache.TryGetValue(perm, out var full) && full.gen == _generation) return full.chars.Names;
            if (EnterPass(perm, PassKind.Names))
            {
                try { return CharacteristicsThrough(perm, Layer.Text).Names; }
                finally { ExitPass(perm, PassKind.Names); }
            }
        }
        return perm.IsFaceDown ? default
            : Definitions.SelectedFaces.CopyOn(perm)?.Values.Names ?? CardNames.Printed(perm);
    }

    /// <summary>
    /// CR 707.2 / CR 202.3 — current (effective) MANA COST string of a
    /// permanent after the copy-effect pass (mana value is derived from it).
    /// Mirrors <see cref="EffectiveName"/>; a clone reports the copied source's
    /// mana cost.
    /// </summary>
    public string EffectiveManaCost(Permanent perm)
    {
        if (perm == null) throw new ArgumentNullException(nameof(perm));
        return Compute(perm).ManaCost;
    }

    /// <summary>
    /// CR 205.3 / CR 613.1d — the subtypes of <paramref name="perm"/> after the
    /// copy (1) and type-changing (4) layers, so a granted or set subtype (a
    /// "becomes a Dragon" effect, Blood Moon's Mountain, a copy's creature
    /// types) is honoured. Subtypes are settled by layer 4 (CR 613.1d), so like
    /// <see cref="EffectiveTypes"/> the read stops there: an effect of a later
    /// layer ("other Elves you control get +1/+1", layer 7c) may ask it about
    /// the object it is deciding on without re-entering its own pass (CR 613.8).
    /// </summary>
    public IReadOnlySet<Majik.Core.Cards.Types.CardSubtype> EffectiveSubtypes(Permanent perm)
    {
        if (perm == null) throw new ArgumentNullException(nameof(perm));
        return TypeLine(perm).subtypes;
    }

    /// <summary>
    /// CR 613.1f / 613.8 — the EFFECTIVE keyword set of a creature after the
    /// Layer-6 (ability-adding/removing) pass, computed WITHOUT running the
    /// Layer-7 P/T pass. Used by keyword-gated anthems
    /// (<see cref="Majik.Core.Effects.PtEffects.Lord"/> with a <c>matchingKeyword</c>):
    /// "Other creatures you control with flying get +1/+1" reads each
    /// candidate's POST-Layer-6 keywords (so a creature GRANTED flying counts)
    /// to decide whether the Layer-7c boost applies.
    ///
    /// <para>This deliberately applies ONLY effects in layers up to and
    /// including <see cref="Layer.Abilities"/> (6). Keyword-affecting effects
    /// never live above Layer 6, so the result is identical to
    /// <c>Compute(creature).Keywords</c> for keyword purposes — but excluding
    /// the Layer-7c anthems is what makes this call RE-ENTRANCY-SAFE: a
    /// keyword-gated anthem's <see cref="ContinuousEffect.AppliesTo(Creature)"/>
    /// invokes this method, and were the full pipeline used it would recurse
    /// back through that same anthem's <c>AppliesTo</c> for the same creature.
    /// The CR 613.8 dependency (Layer-7c anthem depends on Layer-6 keyword
    /// grants) is respected because Layer 6 is fully applied here before the
    /// anthem in Layer 7c reads the result.</para>
    ///
    /// <para>Honours Layer-6 strips (Humility-class) and grant reconciliation
    /// exactly as <see cref="Compute(Permanent)"/> does: it shares
    /// <see cref="SyncAbilityGrants"/> and
    /// <see cref="IsLost"/>. NOT memoized (the layered
    /// cache stores the full-pipeline result); the cost is a single bounded
    /// pass over the active effects, called only by keyword-gated anthems.</para>
    /// </summary>
    public IReadOnlySet<string> EffectiveKeywords(Permanent creature)
    {
        if (creature == null) throw new ArgumentNullException(nameof(creature));
        // CR 613.8. A grant gated on its own keyword must not see the keyword
        // it materialized on the preceding pass as a printed ability.
        if (!EnterPass(creature, PassKind.Keywords))
            return SeedPrintedCharacteristics(creature, SelfGrantedKeywords(creature)).Keywords;
        try { return EffectiveKeywordsCore(creature); }
        finally { ExitPass(creature, PassKind.Keywords); }
    }

    private IReadOnlySet<string> EffectiveKeywordsCore(Permanent creature)
    {
        var chars = SeedPrintedCharacteristics(creature, SelfGrantedKeywords(creature));
        var counters = KeywordCounters.On(creature);

        if (_effects.Count == 0)
        {
            counters.ApplyRest(chars);
            return chars.Keywords;
        }

        var applicable = _effects
            .Where(e => e.ChangesCharacteristics
                        && ((int)e.Layer <= (int)Layer.Abilities || e.GrantsAbilitiesBeforeItsLayer))
            .Where(e => e.IsLive() && e.AppliesTo(creature))
            .Where(e => !IsLost(e))
            .ToList();

        var byLayer = applicable
            .GroupBy(e => (int)(e.GrantsAbilitiesBeforeItsLayer ? Layer.Abilities : e.Layer))
            .OrderBy(g => g.Key);

        foreach (var group in byLayer)
        {
            foreach (var effect in TopoSortByDependencies(group.ToList()))
            {
                if (group.Key == (int)Layer.Abilities) counters.ApplyBefore(chars, effect.Timestamp);
                effect.ApplyIn((Layer)group.Key, chars);
            }
        }

        counters.ApplyRest(chars);
        return chars.Keywords;
    }

    /// <summary>
    /// CR 105.3 / CR 613.1e — the EFFECTIVE colour set of a permanent after the
    /// Layer-5 (colour-changing) pass, computed WITHOUT running Layer 6 / 7.
    /// Mirrors <see cref="EffectiveKeywords"/>: colour-affecting effects never
    /// live above Layer 5, so the result is identical to
    /// <c>Compute(perm).Colors</c> for colour purposes — but stopping at Layer 5
    /// is what makes this call RE-ENTRANCY-SAFE for a Layer-6/7c effect that
    /// gates on the permanent's colour.
    ///
    /// <para>The use case is a colour-conditional Layer-6/7c boost — Steel of
    /// the Godhead ("As long as enchanted creature is white …" / "… is
    /// blue …"). Its <see cref="ContinuousEffect.AppliesTo(Creature)"/> must
    /// read the creature's POST-Layer-5 colour to decide whether the boost
    /// applies; calling <see cref="Permanent.GetEffectiveColors"/> there would
    /// re-enter the full <see cref="Compute(Permanent)"/> for the SAME permanent
    /// and recurse back through that boost's <c>AppliesTo</c>. Applying only
    /// layers ≤ <see cref="Layer.Color"/> here respects the CR 613.8 dependency
    /// (the colour-gated Layer-6/7c effect depends on the Layer-5 colour pass)
    /// without the recursion. NOT memoized; a single bounded pass over the
    /// active effects.</para>
    /// </summary>
    public IReadOnlySet<Majik.Core.ValueObjects.ManaColor> EffectiveColors(Permanent perm)
    {
        if (perm == null) throw new ArgumentNullException(nameof(perm));
        if (!EnterPass(perm, PassKind.Colors)) return SeedPrintedCharacteristics(perm).Colors;
        try { return EffectiveColorsCore(perm); }
        finally { ExitPass(perm, PassKind.Colors); }
    }

    private IReadOnlySet<Majik.Core.ValueObjects.ManaColor> EffectiveColorsCore(Permanent perm)
    {
        var chars = SeedPrintedCharacteristics(perm);

        if (_effects.Count == 0) return chars.Colors;

        // CR 613.6 — no strip filter: an effect that applies before layer 6
        // applies even if that layer then removes the ability generating it.
        var applicable = _effects
            .Where(e => e.ChangesCharacteristics && (int)e.Layer <= (int)Layer.Color)
            .Where(e => e.IsLive() && e.AppliesTo(perm))
            .ToList();

        var byLayer = applicable
            .GroupBy(e => (int)e.Layer)
            .OrderBy(g => g.Key);

        foreach (var group in byLayer)
        {
            foreach (var effect in TopoSortByDependencies(group.ToList()))
            {
                effect.Apply(chars);
            }
        }

        return chars.Colors;
    }

    /// <summary>
    /// CR 613.1a-d / 613.8 — the card types of <paramref name="perm"/> after the
    /// copy (1) and type-changing (4) layers, computed WITHOUT running layers 5-7
    /// and without reconciling ability grants (#4352).
    ///
    /// <para>This is the read for "is this object a creature?" asked by anything
    /// that is itself part of a later layer: an anthem or a pump deciding whether
    /// it applies (layer 7c), or a group ability grant ("creatures you control
    /// with +1/+1 counters on them have …", layer 6) deciding its bearers. Under
    /// CR 613.8 such an effect depends on the type-changing effects, which
    /// therefore apply first; the layer-4 result is exactly what it needs.
    /// Reading the full <see cref="Compute(Permanent)"/> instead re-entered the
    /// pass it is part of: the full pass reconciles every group grant
    /// (<see cref="SyncAbilityGrants"/>), the grant's scope asked each candidate
    /// for its full characteristics, and that nested pass reconciled the grant
    /// again. This pass applies only layers 1-4 and never reconciles grants, so
    /// it cannot recurse into a later layer.</para>
    ///
    /// <para>CR 613.6: a type-changing effect that applies in layer 4 keeps
    /// applying even if a later layer removes the ability that generated it, so
    /// no layer-6 ability-strip filter is applied here. Served from the full
    /// layered cache when it is fresh; otherwise memoized against the same
    /// generation counter.</para>
    /// </summary>
    public IReadOnlySet<Majik.Core.Cards.Types.CardType> EffectiveTypes(Permanent perm)
    {
        if (perm == null) throw new ArgumentNullException(nameof(perm));
        return TypeLine(perm).types;
    }

    /// <summary>The type line after layers 1-4, by permanent, for the
    /// generation it was computed in.</summary>
    private Dictionary<Permanent, (long gen, IReadOnlySet<Majik.Core.Cards.Types.CardType> types, IReadOnlySet<Majik.Core.Cards.Types.CardSubtype> subtypes)> _typesCache
        = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// CR 613.1a-d — the type line (card types and subtypes) after the copy (1)
    /// and type-changing (4) layers, the one read behind
    /// <see cref="EffectiveTypes"/> and <see cref="EffectiveSubtypes"/>: the full
    /// layered result when it is fresh, else the memoized layers 1-4 pass. A read
    /// made from inside that pass for the same permanent (a layer-4 effect asking
    /// about the object it is deciding on) answers with the printed type line.
    /// </summary>
    private (IReadOnlySet<Majik.Core.Cards.Types.CardType> types, IReadOnlySet<Majik.Core.Cards.Types.CardSubtype> subtypes) TypeLine(Permanent perm)
    {
        var gen = _generation;
        if (_cache.TryGetValue(perm, out var full) && full.gen == gen) return (full.chars.Types, full.chars.Subtypes);
        if (_typesCache.TryGetValue(perm, out var cached) && cached.gen == gen) return (cached.types, cached.subtypes);
        if (!EnterPass(perm, PassKind.Types))
        {
            var printed = SeedPrintedCharacteristics(perm);
            return (printed.Types, printed.Subtypes);
        }
        try
        {
            var chars = SettleCreatureTypes(CharacteristicsThrough(perm, Layer.Type));
            _typesCache[perm] = (gen, chars.Types, chars.Subtypes);
            return (chars.Types, chars.Subtypes);
        }
        finally { ExitPass(perm, PassKind.Types); }
    }

    private PermanentCharacteristics CharacteristicsThrough(Permanent perm, Layer last)
    {
        var chars = SeedPrintedCharacteristics(perm);
        if (_effects.Count == 0) return chars;

        var layers = _effects
            .Where(e => e.ChangesCharacteristics && e.Layer <= last)
            .Where(e => e.IsLive() && e.AppliesTo(perm))
            .ToList();
        foreach (var group in layers.GroupBy(e => (int)e.Layer).OrderBy(g => g.Key))
        {
            foreach (var effect in TopoSortByDependencies(group.ToList()))
            {
                effect.Apply(chars);
            }
        }
        return chars;
    }

    /// <summary>
    /// CR 613.1b — the controller of a permanent. A control-changing effect
    /// (<see cref="ControlEffects"/>) sets <see cref="Permanent.Controller"/>
    /// itself, so there is no second answer to compute here.
    /// </summary>
    public Player EffectiveController(Permanent perm)
    {
        if (perm == null) throw new ArgumentNullException(nameof(perm));
        return perm.Controller!;
    }
}
