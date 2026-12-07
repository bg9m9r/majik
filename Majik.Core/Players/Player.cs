using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Players;

/// <summary>
/// Represents a player in the game.
/// Encapsulates player state and enforces invariants.
/// </summary>
public class Player
{
    private LifeTotal _lifeTotal;
    private ValueObjects.ManaPool _manaPool;
    private readonly List<Mana.ManaProvenanceSlot> _manaProvenance = new();
    // volatile: a concession (CR 104.3a) marks the player lost from a
    // non-engine thread; the engine reads it at its game-over gates.
    private volatile bool _hasLost;

    /// <summary>
    /// Stable per-instance identifier. Used by DTO/web layer to reference
    /// players across requests without serializing object graphs (portal's
    /// <c>controllerId</c>, and the key for the per-game ambient registries).
    /// PLAN 08 — per-game deterministic id when a game scope is installed;
    /// falls back to <see cref="Guid.NewGuid"/> for scope-less construction.
    /// </summary>
    public Guid Id { get; internal set; } = Majik.Core.Game.DeterministicIdScope.NewId();

    /// <summary>
    /// The player's name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The player's current life total. Use <see cref="GainLife"/> /
    /// <see cref="LoseLife"/> for in-game changes; the setter is reserved
    /// for engine-level resets and tests.
    /// </summary>
    public int LifeTotal
    {
        get => _lifeTotal.Value;
        internal set => _lifeTotal = ValueObjects.LifeTotal.Create(value);
    }

    /// <summary>
    /// The player's mana pool.
    /// </summary>
    public ValueObjects.ManaPool ManaPool => _manaPool;

    /// <summary>
    /// The player's zone manager.
    /// </summary>
    public ZoneManager Zones { get; }

    /// <summary>
    /// Whether this player has lost the game. Set via <see cref="MarkLost"/>
    /// or by the SBA loop.
    /// </summary>
    public bool HasLost
    {
        get => _hasLost;
        internal set => _hasLost = value;
    }

    /// <summary>Mark this player as having lost the game (CR 104.2).
    /// Idempotent.</summary>
    public void MarkLost() => _hasLost = true;


    /// <summary>
    /// CR 704.5b — sticky flag: true whenever the player attempted to draw
    /// a card from an empty library. Set via
    /// <see cref="MarkTriedToDrawFromEmptyLibrary"/>; SBA picks this up.
    /// </summary>
    public bool TriedToDrawFromEmptyLibrary { get; internal set; }

    /// <summary>Record an attempted draw from an empty library (CR 704.5b).</summary>
    public void MarkTriedToDrawFromEmptyLibrary() => TriedToDrawFromEmptyLibrary = true;

    /// <summary>
    /// CR 119.3 / 702.118 — total life lost this turn from any source. Reset
    /// at turn start by <see cref="ResetTurnTrackers"/>. Consulted by
    /// alt-costs like Spectacle ("if an opponent lost life this turn") and
    /// by Revolt-style effects that key on life loss. Incremented inside
    /// <see cref="LoseLife"/> so every life-loss path (combat damage,
    /// direct-damage spells, shock lands, drain effects, etc.) is captured
    /// automatically.
    /// </summary>
    public int LifeLostThisTurn { get; private set; }

    /// <summary>
    /// #4023 — this player's auto-pay never chooses a mana ability that costs
    /// their last life (Mana Confluence, a horizon land or a painland at 1
    /// life): paying it is legal (CR 119.4) but theirs to choose, by naming
    /// the source. Set for a seat that shows the mana prompt (a person); an
    /// engine bot's auto-pay is unchanged and its own policy decides.
    /// </summary>
    public bool AutoPayKeepsLastLife { get; set; }

    /// <summary>
    /// #4115 — this player never pays its last life (or takes lethal damage)
    /// from a mana source: such a source is not counted when the casts and
    /// activations it can afford are offered, and it is never named. Set for
    /// an engine bot (its policy, CR 119.4 allows the payment); a person is
    /// offered the cast and may name the source.
    /// </summary>
    public bool NeverPaysLastLifeForMana { get; set; }

    /// <summary>Whether <paramref name="ability"/>'s life or damage cost is
    /// one this player declines (<see cref="NeverPaysLastLifeForMana"/>).</summary>
    public bool DeclinesLastLifeFor(Abilities.IManaAbility ability) =>
        NeverPaysLastLifeForMana && Abilities.ManaAbilityCosts.LifeCost(ability) is var life && life > 0 && life >= LifeTotal;

    /// <summary>
    /// CR 120.3 — true once this player has been dealt damage at least once
    /// during the current turn. Distinct from <see cref="LifeLostThisTurn"/>:
    /// damage and life loss overlap heavily (most damage is applied as life
    /// loss) but are not the same event (CR 120.3 vs CR 119.3). Set explicitly
    /// on the damage path via <see cref="RecordDamageDealt"/> so mechanics that
    /// key on "was dealt damage this turn" — Bloodthirst (CR 702.54) — observe
    /// the precise condition. Reset at turn start by
    /// <see cref="ResetTurnTrackers"/>.
    /// </summary>
    public bool WasDealtDamageThisTurn { get; private set; }

    /// <summary>
    /// CR 120.3 — record that this player was dealt <paramref name="amount"/>
    /// damage. Called from every player-damage sink (direct-damage spells,
    /// combat damage). A non-positive amount is not "damage" and is ignored
    /// (CR 120.3 — 0 damage isn't dealt). The life-loss bookkeeping itself is
    /// still performed by the caller via <see cref="LoseLife"/>.
    /// </summary>
    public void RecordDamageDealt(int amount)
    {
        if (amount > 0) WasDealtDamageThisTurn = true;
    }

    /// <summary>Reset per-turn life-loss tracker (and any future per-turn
    /// per-player counters). Called by <see cref="Game.TurnDriver"/> at
    /// turn start so the prior turn's loss doesn't bleed forward.</summary>
    public void ResetTurnTrackers()
    {
        LifeLostThisTurn = 0;
        WasDealtDamageThisTurn = false;
        SpellsCastThisTurn = 0;
    }

    /// <summary>
    /// CR 601.2i — the number of spells this player has cast this turn. Reset
    /// at turn start by <see cref="ResetTurnTrackers"/>, incremented by
    /// <see cref="Game.TurnState.RecordSpellCast"/> as each cast completes.
    /// Read where no game context is threaded: a cost rider such as Damping
    /// Sphere's "costs {1} more for each other spell that player has cast
    /// this turn" (CR 601.2f), which the total cost reads before the spell
    /// being cast is counted.
    /// </summary>
    public int SpellsCastThisTurn { get; private set; }

    /// <summary>Count one spell cast by this player this turn.</summary>
    public void RecordSpellCast() => SpellsCastThisTurn++;

    /// <summary>
    /// CR 702.11 — player-hexproof query. True iff at least one active
    /// player-hexproof grant (registered through
    /// <see cref="Majik.Core.Rules.PlayerStaticAbilities"/>) targets this
    /// player. Lights up while Leyline of Sanctity (or any future player-
    /// hexproof source) is on the battlefield. Consulted by
    /// <see cref="Majik.Core.Rules.ActionValidator"/> at cast / activation
    /// time and by <see cref="Majik.Core.Targeting.TargetLegality"/> at
    /// resolution time (CR 608.2b) to reject opponent-controlled spells
    /// and abilities that name this player as a target.
    /// </summary>
    public bool HasHexproof =>
        Majik.Core.Rules.PlayerStaticAbilities.HasHexproof(this);

    /// <summary>
    /// CR 702.18 — player-shroud query. True iff at least one active
    /// player-shroud grant (registered through
    /// <see cref="Majik.Core.Rules.PlayerStaticAbilities"/>) targets this
    /// player. Lights up while Solitary Confinement is on the battlefield.
    /// Unlike hexproof, shroud blocks ALL targeting — including this player's
    /// OWN spells and abilities (CR 702.18a). Consulted by
    /// <see cref="Majik.Core.Rules.ActionValidator"/> at cast / activation
    /// time and by <see cref="Majik.Core.Targeting.TargetLegality"/> at
    /// resolution time (CR 608.2b).
    /// </summary>
    public bool HasShroud =>
        Majik.Core.Rules.PlayerStaticAbilities.HasShroud(this);


    // ── CR 122 — counters on PLAYERS (poison / energy / experience / …) ──────
    //
    // Counters that sit on the PLAYER, not on any permanent. Poison
    // (CR 704.5c) and Energy (CR 107.16) keep their dedicated int fields
    // for back-compat with every existing caller / test (and energy's
    // spend semantics); every OTHER player-counter type (Experience —
    // CR 107.14, plus any card-specific generic player counter) lives in
    // <see cref="_otherCounters"/>. All three are unified behind
    // <see cref="GetCounters"/> / <see cref="RemoveAllCounters"/> so
    // "remove all counters from that player" (Suncleanser / Leeches /
    // Vampire Hexmage-style player wipes) and "players can't get counters"
    // (Solemnity / Suncleanser) operate type-agnostically.

    private readonly Dictionary<Counters.CounterType, int> _otherCounters = new();

    /// <summary>CR 704.5c — poison counters; 10+ → lose.</summary>
    public int PoisonCounters { get; internal set; }

    /// <summary>CR 107.16 — Energy is a player-scoped resource. Gained
    /// via "you get {E}" effects, spent via "Pay {E}{E}: …" costs.</summary>
    public int EnergyCounters { get; private set; }

    /// <summary>
    /// CR 122 — read the current count of any player-scoped counter type
    /// (Poison, Energy, Experience, or any generic player counter). Returns
    /// 0 for a type this player has none of. The single read surface used by
    /// "remove all counters" and "for each &lt;type&gt; counter you have"
    /// payoffs.
    /// </summary>
    public int GetCounters(Counters.CounterType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type == Counters.CounterType.Poison) return PoisonCounters;
        if (type == Counters.CounterType.Energy) return EnergyCounters;
        return _otherCounters.TryGetValue(type, out var n) ? n : 0;
    }

    /// <summary>
    /// CR 122 — every player-counter type this player currently has a
    /// non-zero count of, with its count. Snapshot — safe to enumerate
    /// while mutating. Drives <see cref="RemoveAllCounters"/> and counter
    /// inspection.
    /// </summary>
    public IReadOnlyDictionary<Counters.CounterType, int> AllCounters
    {
        get
        {
            var all = new Dictionary<Counters.CounterType, int>(_otherCounters);
            if (PoisonCounters > 0) all[Counters.CounterType.Poison] = PoisonCounters;
            if (EnergyCounters > 0) all[Counters.CounterType.Energy] = EnergyCounters;
            return all;
        }
    }

    /// <summary>
    /// CR 122 — place <paramref name="amount"/> counters of
    /// <paramref name="type"/> on this player, routing through the attached
    /// <see cref="ReplacementBus"/> (when present) so "players can't get
    /// counters" effects (Solemnity / Suncleanser, CR 614) can rewrite or
    /// cancel the placement before it commits. Publishes a
    /// <see cref="PlayerCounterAddedEvent"/> on the attached event bus when
    /// a non-zero placement lands (CR 603.6). Returns the amount actually
    /// committed (may be 0 when prevented). A non-positive
    /// <paramref name="amount"/> is a no-op (returns 0).
    /// </summary>
    public int AddCounters(Counters.CounterType type, int amount)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Majik.Core.Services.PlayerCountersService.Add(
            this, type, amount, Replacements, _citysBlessingBus);
    }

    /// <summary>Add poison counters (CR 122 / 704.5c). Routes through the
    /// attached <see cref="ReplacementBus"/> when present so "can't get
    /// counters" locks (Solemnity / Suncleanser) prevent the placement.</summary>
    public void AddPoisonCounters(int amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        if (amount == 0) return;
        AddCounters(Counters.CounterType.Poison, amount);
    }

    /// <summary>
    /// CR 107.16 — gain energy. Routes through the attached
    /// <see cref="ReplacementBus"/> when present so "can't get counters"
    /// locks (Solemnity / Suncleanser) prevent the gain. A non-positive
    /// amount is a no-op (preserves the prior silent-ignore contract).
    /// </summary>
    public void GainEnergy(int amount)
    {
        if (amount <= 0) return;
        AddCounters(Counters.CounterType.Energy, amount);
    }

    /// <summary>
    /// CR 122 — low-level counter commit used by
    /// <see cref="Services.PlayerCountersService"/> AFTER replacements have
    /// run. Writes the post-replacement count to the right backing store
    /// (poison / energy field, or the generic dictionary). Not routed
    /// through the bus — callers that want replacement honoured must go
    /// through <see cref="AddCounters"/> / the service. Internal so only the
    /// service commits here.
    /// </summary>
    internal void CommitCounters(Counters.CounterType type, int amount)
    {
        if (amount <= 0) return;
        if (type == Counters.CounterType.Poison) { PoisonCounters += amount; return; }
        if (type == Counters.CounterType.Energy) { EnergyCounters += amount; return; }
        _otherCounters[type] = GetCounters(type) + amount;
    }

    /// <summary>
    /// CR 122.6 — remove up to <paramref name="amount"/> counters of
    /// <paramref name="type"/> from this player (clamped at 0 — you can't
    /// remove counters that aren't there). Returns the number actually
    /// removed.
    /// </summary>
    public int RemoveCounters(Counters.CounterType type, int amount)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (amount <= 0) return 0;
        var cur = GetCounters(type);
        var removed = Math.Min(cur, amount);
        if (removed == 0) return 0;
        var next = cur - removed;
        if (type == Counters.CounterType.Poison) PoisonCounters = next;
        else if (type == Counters.CounterType.Energy) EnergyCounters = next;
        else if (next == 0) _otherCounters.Remove(type);
        else _otherCounters[type] = next;
        return removed;
    }

    /// <summary>
    /// CR 122 — "remove all counters from that player" (Suncleanser's
    /// player mode; also Leeches, Solemnity-adjacent wipes). Clears every
    /// player-scoped counter type — poison, energy, experience, and any
    /// generic — in one shot. Returns the total number of counters removed.
    /// </summary>
    public int RemoveAllCounters()
    {
        var total = PoisonCounters + EnergyCounters + _otherCounters.Values.Sum();
        PoisonCounters = 0;
        EnergyCounters = 0;
        _otherCounters.Clear();
        return total;
    }

    /// <summary>Spend N energy if available. Atomic — returns false if
    /// EnergyCounters &lt; amount and changes nothing.</summary>
    public bool PayEnergy(int amount)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        if (amount > EnergyCounters) return false;
        EnergyCounters -= amount;
        return true;
    }

    /// <summary>
    /// CR 702.139c — Companion once-per-game ledger. Set to <c>true</c>
    /// by <see cref="Majik.Core.Game.SpellCastFlow.CastCompanionAsync"/>
    /// when the player pays the {3} tax to move the nominated companion
    /// from sideboard to hand. Once latched, subsequent attempts to cast
    /// the companion from outside the game are rejected.
    /// </summary>
    public bool CompanionUsedThisGame { get; private set; }

    /// <summary>
    /// Mark that this player has used their once-per-game companion
    /// cast-from-outside-the-game slot (CR 702.139c). Idempotent — once
    /// latched the flag never returns to <c>false</c> for the remainder
    /// of the game.
    /// </summary>
    public void MarkCompanionUsed() => CompanionUsedThisGame = true;

    /// <summary>CR 402.2 — "you have no maximum hand size for the rest of
    /// the game" (Sea Gate Restoration, the Wrenn and Seven emblem). Read by
    /// <see cref="Majik.Core.Rules.MaximumHandSize.For"/> at cleanup.</summary>
    public bool HasNoMaximumHandSizeForRestOfGame { get; private set; }

    /// <summary>CR 402.2 — this player has no maximum hand size for the rest of the game.</summary>
    public void RemoveMaximumHandSizeForRestOfGame() => HasNoMaximumHandSizeForRestOfGame = true;

    /// <summary>
    /// CR 702.139 / CR 100.4 — the player's sideboard zone (holds the
    /// nominated companion plus any 15-card MTG sideboard). Convenience
    /// proxy to <see cref="ZoneManager.Sideboard"/>.
    /// </summary>
    public Majik.Core.Zones.IZone Sideboard => Zones.Sideboard;

    /// <summary>
    /// CR 408 / CR 100.4 — the player's wishboard: the queryable surface
    /// for wish-tutor effects ("a card you own from outside the game")
    /// such as Burning Wish, Cunning Wish, Glittering Wish, Living Wish,
    /// Mastermind's Acquisition mode 2, and Karn, the Great Creator's
    /// -2. Physically the same pile as <see cref="Sideboard"/> — the
    /// distinction is semantic, not structural: the deck-builder is
    /// responsible for marking which cards are in the sideboard, and
    /// every card in the sideboard is automatically reachable as part
    /// of the wishboard pool. Distinct from the Companion slot (CR
    /// 702.139c — once-per-game tax to bring a single nominated
    /// sideboard card into hand) which has its own latching ledger via
    /// <see cref="CompanionUsedThisGame"/>.
    /// </summary>
    public Majik.Core.Zones.IZone Wishboard => Zones.Sideboard;

    /// <summary>CR 903 — per-player commander tracking. Set by Commander
    /// format setup via <see cref="AssignCommander"/>; null otherwise.</summary>
    public Majik.Core.Formats.Commander.CommanderState? Commander { get; internal set; }

    /// <summary>Attach a commander tracker (CR 903). Once per player.</summary>
    public void AssignCommander(Majik.Core.Formats.Commander.CommanderState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Commander = state;
    }

    // ── Emblems (CR 114) ────────────────────────────────────────────────────

    private readonly List<Majik.Core.Cards.Emblem> _emblems = new();

    /// <summary>Emblems controlled by this player, living in the command zone
    /// for the rest of the game (CR 114).</summary>
    public IReadOnlyList<Majik.Core.Cards.Emblem> Emblems => _emblems.AsReadOnly();

    /// <summary>Add an emblem to this player's command zone (CR 114).
    /// Callers are responsible for registering any triggered abilities on the
    /// emblem with <c>TriggerManager</c> before or after this call.</summary>
    public void AddEmblem(Majik.Core.Cards.Emblem emblem)
    {
        ArgumentNullException.ThrowIfNull(emblem);
        _emblems.Add(emblem);
    }

    // ── The Ring (CR 701.54) ─────────────────────────────────────────────────

    /// <summary>
    /// CR 701.54 — this player's Ring state (the emblem named The Ring + tempt
    /// counter + Ring-bearer designation), or null until the Ring first tempts
    /// them (CR 701.54c — the emblem is created on the first tempt). Reusable
    /// across every LOTR card that tempts.
    /// </summary>
    public RingState? Ring { get; private set; }

    /// <summary>
    /// CR 701.54a/c — "the Ring tempts you." Creates the emblem named The Ring
    /// on the first tempt, increments the tempt count, and (when a creature is
    /// offered) designates it the Ring-bearer. The optional services let the
    /// emblem's staged triggered abilities drive themselves off the live event
    /// bus; supply them once and they persist for the rest of the game.
    /// Subsequent calls reuse the existing <see cref="Ring"/> and ignore later
    /// service args (the Ring is created at most once).
    /// </summary>
    public void TheRingTemptsYou(
        Majik.Core.Cards.Permanent? chosenBearer,
        IEventBus? eventBus = null,
        Majik.Core.Abilities.TriggerManager? triggers = null,
        Func<IReadOnlyList<Player>>? allPlayersResolver = null)
    {
        Ring ??= new RingState(this, eventBus, triggers, allPlayersResolver);
        Ring.Tempt(chosenBearer);
    }

    /// <summary>
    /// CR 614 — optional <see cref="ReplacementBus"/> the player routes
    /// life-change intents through. Attached via
    /// <see cref="AttachReplacementBus"/>; when null,
    /// <see cref="GainLife"/> takes the direct mutation path it has
    /// always taken (every pre-existing call site keeps its semantics).
    /// Used by static "players can't gain life" effects (Roiling Vortex /
    /// Sulfuric Vortex / Leyline of Punishment).
    /// </summary>
    public ReplacementBus? Replacements { get; private set; }

    /// <summary>Attach a replacement bus so subsequent life-change
    /// intents route through it. Idempotent — re-attaching the same bus
    /// is a no-op; swapping busses replaces the prior reference.</summary>
    public void AttachReplacementBus(ReplacementBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        Replacements = bus;
    }

    /// <summary>
    /// #4001 — the services of the game this player is seated in. A card's
    /// abilities are shared with the bot's simulated copies of the game, so an
    /// effect resolving there finds that copy's services through its players
    /// (<see cref="Majik.Core.Abilities.ResolvingGame"/>), never the services
    /// captured when the card was built. Null outside a game.
    /// Not copied by <see cref="CloneEmpty"/>: the sandbox attaches its own.
    /// </summary>
    public Majik.Core.CardData.GameServices? Game { get; private set; }

    /// <summary>Seat this player in a game: its services, and its
    /// replacement bus for life and counter intents.</summary>
    public void AttachGame(Majik.Core.CardData.GameServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Game = services;
        AttachReplacementBus(services.Replacements);
    }

    /// <summary>#4441 — a simulated copy's casting restrictions
    /// (<see cref="Simulation.GameStateCloner"/>): its run installs them and a
    /// copy of it starts from them. Null in a live game.</summary>
    internal Rules.CastingRestrictions.Store? SimCastingRestrictions { get; set; }

    // ── CR 702.131 — Ascend / city's blessing ───────────────────────────────

    private bool _hasCitysBlessing;
    private IEventBus? _citysBlessingBus;

    /// <summary>The game's event bus attached by <see cref="AttachEventBus"/>,
    /// for an effect that has no other handle on it (proliferate's
    /// <see cref="CounterAddedEvent"/>, CR 603.6).</summary>
    internal IEventBus? AttachedEventBus => _citysBlessingBus;

    /// <summary>
    /// CR 702.131c — once the player has had 10 or more permanents at the
    /// same time, they have the city's blessing "for the rest of the game".
    /// Latched: once true, never returns to false. Updated on every
    /// battlefield ETB/LTB tick when <see cref="AttachEventBus"/> has
    /// wired the listener.
    /// </summary>
    public bool HasCitysBlessing
    {
        get => _hasCitysBlessing;
        private set => _hasCitysBlessing = value;
    }

    /// <summary>
    /// Attach the game's event bus so the player can listen for
    /// <see cref="CardMovedEvent"/>s involving the battlefield and
    /// re-evaluate Ascend / city's blessing (CR 702.131). Idempotent —
    /// subsequent calls with the same bus are a no-op; calling with a
    /// different bus rewires to the new one. Also primes the latch from
    /// the player's current battlefield count so attaching post-ETB still
    /// catches up.
    /// </summary>
    public void AttachEventBus(IEventBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        if (ReferenceEquals(_citysBlessingBus, bus))
        {
            EvaluateCitysBlessing();
            return;
        }

        _citysBlessingBus = bus;
        bus.Subscribe<CardMovedEvent>(OnCardMovedForCitysBlessing);
        EvaluateCitysBlessing();
    }

    /// <summary>
    /// Manually re-evaluate the Ascend latch — called by
    /// <see cref="OnCardMovedForCitysBlessing"/> and exposed for tests /
    /// callers that mutate the battlefield directly without going through
    /// the event bus (e.g. raw <c>Zone.AddCard</c>).
    /// </summary>
    public void EvaluateCitysBlessing()
    {
        if (_hasCitysBlessing) return;
        if (Zones.Battlefield.Count < 10) return;

        _hasCitysBlessing = true;
        _citysBlessingBus?.Publish(new GainedCitysBlessingEvent(this));
    }

    private void OnCardMovedForCitysBlessing(CardMovedEvent e)
    {
        if (_hasCitysBlessing) return;
        // Only re-evaluate on moves involving the battlefield + this player.
        if (e.ToZone != ZoneType.Battlefield && e.FromZone != ZoneType.Battlefield) return;
        if (!ReferenceEquals(e.Card.Controller, this)) return;
        EvaluateCitysBlessing();
    }

    public Player(string name, int startingLife = 20, ZoneManager? zoneManager = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Player name cannot be null or empty", nameof(name));
        }

        Name = name;
        _lifeTotal = ValueObjects.LifeTotal.Create(startingLife);
        _manaPool = ValueObjects.ManaPool.Empty;
        _hasLost = false;
        Zones = zoneManager ?? new ZoneManager(this);
    }

    /// <summary>
    /// Gain life.
    /// </summary>
    public void GainLife(int amount)
    {
        if (amount < 0)
        {
            throw new ArgumentException("Amount must be non-negative", nameof(amount));
        }

        // CR 800.4a — a player who has lost has left the game; an effect
        // that would have them gain life simply does as much as it can and
        // skips them (graceful no-op, NOT a throw). The primary defence is
        // the game-over halt in PriorityLoop / TurnDriver (CR 104.1 /
        // 104.2a — the game ends immediately once only one player remains);
        // this backstop keeps a straggling resolution (lifelink damage from
        // a simultaneous-death exchange, a second spell already past the
        // halt) from crashing a live match.
        if (_hasLost)
        {
            return;
        }

        // CR 614 — when a replacement bus is attached, route the intent
        // through it so static "players can't gain life" effects (Roiling
        // Vortex / Sulfuric Vortex / Leyline of Punishment) can rewrite
        // the gain amount before commit. Players without a bus take the
        // direct path — every pre-existing caller keeps its semantics.
        var resolvedAmount = amount;
        if (Replacements != null)
        {
            var replaced = Replacements.Apply(new LifeGainIntent(this, amount));
            if (replaced == null) return; // cancelled entirely
            resolvedAmount = Math.Max(0, replaced.Amount);
        }

        if (resolvedAmount == 0) return;
        _lifeTotal = _lifeTotal.Add(resolvedAmount);
    }

    /// <summary>
    /// Lose life.
    /// </summary>
    public void LoseLife(int amount)
    {
        if (amount < 0)
        {
            throw new ArgumentException("Amount must be non-negative", nameof(amount));
        }

        // CR 800.4a — a player who has lost has left the game; damage / life
        // loss that still resolves at them is a graceful no-op, NOT a throw
        // (resolution "does as much as possible" and simply skips the departed
        // player). The rules-correct primary defence is the game-over halt in
        // PriorityLoop / TurnDriver (CR 104.1 / 104.2a — in a two-player game
        // the game ends immediately when one player loses, so nothing should
        // resolve at all); this backstop covers any residual caller — 150+
        // call sites reach LoseLife (burn spells, triggers, drain effects)
        // and a single unguarded one used to crash a live match ("Cannot
        // lose life after losing the game").
        if (_hasLost)
        {
            return;
        }

        _lifeTotal = _lifeTotal.Subtract(amount);

        // CR 119.3 — track life lost this turn for alt-costs/triggers
        // (Spectacle, Revolt, etc.). amount==0 doesn't count as "losing
        // life" per CR 119.4, so guard before bumping.
        if (amount > 0)
        {
            LifeLostThisTurn += amount;
        }

        // CR 704.5a / 104.3a / 119.4 — a player with 0-or-less life loses
        // the game as a STATE-BASED ACTION, not instantaneously inside the
        // life change. We deliberately do NOT set _hasLost here: paying life
        // as a cost (Sunbaked Canyon / Sacred Foundry) can bring a player to
        // or below 0 mid-payment, and the cast/payment must still complete.
        // The loss is applied by PlayerLifeCheck (the SBA loop) the next time
        // SBAs are checked, which keys off the life total — not _hasLost.
    }

    /// <summary>
    /// Add mana to the player's mana pool. Optionally tag every colored unit
    /// added with the <see cref="Abilities.IManaAbility"/> that produced it
    /// (slot-level provenance, CR 106.4) so cards can react to "if THAT mana
    /// is spent on X" (Arena of Glory's exert haste rider; Roku's firebending
    /// "lasts until end of combat"). When <paramref name="provenanceSource"/>
    /// is null no slots are recorded (plain mana). Generic mana is never
    /// tagged — provenance is matched by color at spend time.
    /// </summary>
    /// <param name="onSpent">Optional reaction fired by
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> for each tagged slot
    /// it consumes, carrying the object the mana was spent on (the cast card,
    /// or null for an ability-activation context).</param>
    public void AddManaToPool(
        ValueObjects.ManaCost mana,
        object? provenanceSource = null,
        Action<Cards.ICard?>? onSpent = null,
        Mana.SpendRestriction? restriction = null,
        bool doesNotEmpty = false)
    {
        if (mana == null)
        {
            throw new ArgumentNullException(nameof(mana));
        }

        if (_hasLost)
        {
            throw new Domain.Exceptions.InvalidPlayerActionException("Cannot add mana after losing the game");
        }

        _manaPool = _manaPool.Add(mana);

        // CR 106.4 — a unit is provenance-stamped when it has a reaction-firing
        // source (Arena of Glory's exert haste rider), a spend-restriction
        // rider (Ancient Ziggurat's "creature spell only"; Karn's "nonartifact
        // spells can't"), OR a CR 500.4 doesn't-empty rider (Karn's "you don't
        // lose this mana as steps and phases end"). Any one alone records a
        // slot. When only a restriction / doesn't-empty flag is present we fall
        // back to `this` as the slot source.
        if (provenanceSource != null || restriction != null || doesNotEmpty)
        {
            var source = provenanceSource ?? (object)this;
            AddProvenanceSlots(source, ValueObjects.ManaColor.White, mana.White, onSpent, restriction, doesNotEmpty);
            AddProvenanceSlots(source, ValueObjects.ManaColor.Blue, mana.Blue, onSpent, restriction, doesNotEmpty);
            AddProvenanceSlots(source, ValueObjects.ManaColor.Black, mana.Black, onSpent, restriction, doesNotEmpty);
            AddProvenanceSlots(source, ValueObjects.ManaColor.Red, mana.Red, onSpent, restriction, doesNotEmpty);
            AddProvenanceSlots(source, ValueObjects.ManaColor.Green, mana.Green, onSpent, restriction, doesNotEmpty);
            // CR 106.1b — colorless ({C}) mana is stored in the Generic pool
            // bucket but, unlike generic-cost pips, is a real produced unit
            // that can carry a spend-restriction, a doesn't-empty rider (Karn,
            // Legacy Reforged adds {C} that can't pay nonartifact spells and
            // doesn't empty), OR a spend REACTION (Boseiju, Who Shelters All's
            // {C}: "If that mana is spent on an instant or sorcery spell, that
            // spell can't be countered."). Tag those as ManaColor.Colorless
            // slots so the payment gate, the spend reaction, and the
            // EmptyManaPool sweep can find them. Plain generic pips
            // (covered-cost mana) are never tagged — only a colorless unit
            // produced WITH a rider OR a reaction records a slot. (Colored
            // units above always record once provenanceSource is set, so the
            // reaction fires there for free — Arena of Glory's {R}{R}; the
            // colorless bucket needs this explicit reaction case.)
            if (restriction != null || doesNotEmpty || onSpent != null)
            {
                AddProvenanceSlots(source, ValueObjects.ManaColor.Colorless, mana.Colorless, onSpent, restriction, doesNotEmpty);
            }
        }
    }

    private void AddProvenanceSlots(
        object source,
        ValueObjects.ManaColor color,
        int count,
        Action<Cards.ICard?>? onSpent,
        Mana.SpendRestriction? restriction = null,
        bool doesNotEmpty = false)
    {
        for (var i = 0; i < count; i++)
        {
            _manaProvenance.Add(new Mana.ManaProvenanceSlot(source, color, onSpent, restriction, doesNotEmpty));
        }
    }

    /// <summary>
    /// Slot-level mana provenance — one entry per colored floating unit a
    /// provenance-stamped source added (CR 106.4). Read-only view; mirrors the
    /// colored buckets of <see cref="ManaPool"/>. Consumed FIFO-by-color by
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> on spend; cleared
    /// when the pool empties (CR 500.4).
    /// </summary>
    public IReadOnlyList<Mana.ManaProvenanceSlot> ManaProvenance => _manaProvenance;

    /// <summary>
    /// Consume up to <paramref name="count"/> provenance slots matching
    /// <paramref name="source"/> + <paramref name="color"/>, FIFO. Returns how
    /// many were actually removed (clamped to available). Does NOT touch the
    /// mana pool — callers that also want to remove the mana itself (Roku's
    /// end-of-combat expiry) pay it separately. Used to keep the ledger in
    /// sync when tagged mana leaves the pool by a path other than a normal
    /// cost payment.
    /// </summary>
    public int RemoveProvenanceSlots(
        object source,
        ValueObjects.ManaColor color,
        int count)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        var removed = 0;
        for (var i = _manaProvenance.Count - 1; i >= 0 && removed < count; i--)
        {
            var slot = _manaProvenance[i];
            if (ReferenceEquals(slot.Source, source) && slot.Color == color)
            {
                _manaProvenance.RemoveAt(i);
                removed++;
            }
        }
        return removed;
    }

    /// <summary>
    /// Consume up to <paramref name="count"/> provenance slots of
    /// <paramref name="color"/> (FIFO, any source), firing each slot's
    /// <see cref="Mana.ManaProvenanceSlot.OnSpent"/> reaction with
    /// <paramref name="spentOn"/>. Called by
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> after a payment to
    /// report exactly which tagged units paid the cost (CR 106.4 / 702.10).
    /// Returns the number of slots consumed.
    /// </summary>
    public int ConsumeProvenanceSlotsOnSpend(
        ValueObjects.ManaColor color,
        int count,
        Cards.ICard? spentOn)
    {
        // CR 106.4 — a restricted slot may only be CONSUMED to pay a spend its
        // restriction permits. The resolver's payment gate already guaranteed
        // the cost is payable from the satisfying mana, so here we skip
        // restricted slots that don't match the spent-on object and consume the
        // satisfying ones (unrestricted slots always match). This keeps a
        // creature-only green floating when an instant was paid from an
        // unrestricted green in the same colored bucket.
        var spell = spentOn != null ? new Majik.Core.Spells.Spell(spentOn, this) : null;

        var consumed = 0;
        // Slots with a reaction first (#4384 — CR 106.6: Cavern of Souls' unit
        // before another source's of the same colour), then the rest; FIFO in
        // each. Skip slots whose restriction the spend doesn't satisfy (they
        // stay floating).
        foreach (var withReaction in new[] { true, false })
        {
            for (var i = 0; i < _manaProvenance.Count && consumed < count;)
            {
                var slot = _manaProvenance[i];
                if (slot.Color == color && slot.OnSpent is not null == withReaction && slot.CanSpendOn(spell))
                {
                    _manaProvenance.RemoveAt(i);
                    slot.OnSpent?.Invoke(spentOn);
                    consumed++;
                }
                else
                {
                    i++;
                }
            }
        }
        return consumed;
    }

    /// <summary>The spend a mana ability's cost is paid under while it is
    /// being paid (<see cref="PayingManaAbilityCost"/>); null otherwise.</summary>
    private Mana.ManaSpendContext? _manaAbilityCostSpend;

    /// <summary>
    /// #4094 — CR 106.4, 106.6, 605.3a: while a mana ability's cost is paid,
    /// <see cref="PayMana"/> spends only mana that may be spent on an ability
    /// of <paramref name="source"/>: mana restricted to a spell (Cavern of
    /// Souls' coloured mana for a creature spell) stays in the pool. Every
    /// mana ability's cost payer runs inside this scope
    /// (<see cref="Abilities.ManaAbility.Activate"/>), so no card's payer has
    /// to know about restrictions.
    /// </summary>
    internal IDisposable PayingManaAbilityCost(Cards.ICard? source)
    {
        var previous = _manaAbilityCostSpend;
        _manaAbilityCostSpend = Mana.ManaSpendContext.ForAbilityCost(source);
        return new RestoreManaAbilityCostSpend(this, previous);
    }

    private sealed class RestoreManaAbilityCostSpend(Player player, Mana.ManaSpendContext? previous) : IDisposable
    {
        public void Dispose() => player._manaAbilityCostSpend = previous;
    }

    /// <summary>
    /// Pay mana from the player's mana pool. While a mana ability's cost is
    /// paid (<see cref="PayingManaAbilityCost"/>), only mana that may be spent
    /// on that ability pays (CR 106.4).
    /// </summary>
    public bool PayMana(ValueObjects.ManaCost cost)
    {
        if (cost == null)
        {
            throw new ArgumentNullException(nameof(cost));
        }

        if (_hasLost)
        {
            return false;
        }

        if (_manaAbilityCostSpend is { } abilitySpend)
        {
            return PayManaUnderSpendContext(cost, abilitySpend);
        }

        var (newPool, success) = _manaPool.Pay(cost);
        if (success)
        {
            _manaPool = newPool;
        }

        return success;
    }

    /// <summary>
    /// CR 106.4 — count the floating provenance slots of <paramref name="color"/>
    /// whose spend-restriction the <paramref name="context"/> does NOT permit
    /// (so they are unavailable for this payment). Unrestricted slots never
    /// count. Pure read.
    /// </summary>
    private int CountBlockedSlots(ValueObjects.ManaColor color, Mana.ManaSpendContext context)
    {
        var blocked = 0;
        foreach (var slot in _manaProvenance)
        {
            if (slot.Color == color && slot.Restriction != null && !slot.CanSpendOn(context))
            {
                blocked++;
            }
        }
        return blocked;
    }

    /// <summary>
    /// CR 106.4 — whether <paramref name="cost"/> can be paid from this player's
    /// pool with spend-restricted floating mana the <paramref name="context"/>
    /// does NOT permit treated as UNAVAILABLE. The bucketed
    /// <see cref="ValueObjects.ManaPool"/> has no per-slot view, so we withhold
    /// the blocked colored/colorless restricted units (computed from the
    /// provenance ledger) and check payability against only the spendable
    /// remainder. Mirrors the spell-cast gate in
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/>.
    /// </summary>
    public bool CanPayManaUnderSpendContext(ValueObjects.ManaCost cost, Mana.ManaSpendContext context)
    {
        if (cost == null) throw new ArgumentNullException(nameof(cost));
        if (_hasLost) return false;

        var blockedW = CountBlockedSlots(ValueObjects.ManaColor.White, context);
        var blockedU = CountBlockedSlots(ValueObjects.ManaColor.Blue, context);
        var blockedB = CountBlockedSlots(ValueObjects.ManaColor.Black, context);
        var blockedR = CountBlockedSlots(ValueObjects.ManaColor.Red, context);
        var blockedG = CountBlockedSlots(ValueObjects.ManaColor.Green, context);
        var blockedC = CountBlockedSlots(ValueObjects.ManaColor.Colorless, context);

        var spendable = _manaPool.RemoveColored(
            white: blockedW, blue: blockedU, black: blockedB,
            red: blockedR, green: blockedG, colorless: blockedC);
        return spendable.CanPay(cost);
    }
    /// <summary>
    /// CR 106.4 — the floating pool without the spend-restricted mana
    /// <paramref name="context"/> does not permit (what that spend can use).
    /// </summary>
    public ValueObjects.ManaPool SpendablePool(Mana.ManaSpendContext context) =>
        _manaPool.RemoveColored(
            white: CountBlockedSlots(ValueObjects.ManaColor.White, context),
            blue: CountBlockedSlots(ValueObjects.ManaColor.Blue, context),
            black: CountBlockedSlots(ValueObjects.ManaColor.Black, context),
            red: CountBlockedSlots(ValueObjects.ManaColor.Red, context),
            green: CountBlockedSlots(ValueObjects.ManaColor.Green, context),
            colorless: CountBlockedSlots(ValueObjects.ManaColor.Colorless, context));

    /// <summary>
    /// CR 106.4 — pay <paramref name="cost"/> honouring spend restrictions under
    /// <paramref name="context"/>: floating restricted mana the context doesn't
    /// permit is withheld across the bucketed spend so it can't pay a
    /// non-matching pip, then restored (still floating, slots intact). After a
    /// successful spend the satisfying provenance slots are consumed FIFO,
    /// firing their <see cref="Mana.ManaProvenanceSlot.OnSpent"/> reactions.
    /// Returns <c>false</c> (and pays nothing) when the spendable remainder
    /// can't cover the cost. This is the ability-cost analogue of the
    /// resolver's spell-cast gate.
    /// </summary>
    public bool PayManaUnderSpendContext(ValueObjects.ManaCost cost, Mana.ManaSpendContext context)
    {
        if (cost == null) throw new ArgumentNullException(nameof(cost));
        if (_hasLost) return false;

        var blockedW = CountBlockedSlots(ValueObjects.ManaColor.White, context);
        var blockedU = CountBlockedSlots(ValueObjects.ManaColor.Blue, context);
        var blockedB = CountBlockedSlots(ValueObjects.ManaColor.Black, context);
        var blockedR = CountBlockedSlots(ValueObjects.ManaColor.Red, context);
        var blockedG = CountBlockedSlots(ValueObjects.ManaColor.Green, context);
        var blockedC = CountBlockedSlots(ValueObjects.ManaColor.Colorless, context);
        var hasBlocked = blockedW + blockedU + blockedB + blockedR + blockedG + blockedC > 0;

        // Snapshot the pre-spend pool so we can derive per-color spent counts
        // (the multiplicity of each color consumed) to consume matching slots.
        var poolBefore = _manaPool;

        if (hasBlocked)
        {
            WithholdColoredMana(blockedW, blockedU, blockedB, blockedR, blockedG, colorless: blockedC);
        }
        var (newPool, success) = _manaPool.Pay(cost);
        if (success)
        {
            _manaPool = newPool;
        }
        if (hasBlocked)
        {
            RestoreColoredMana(blockedW, blockedU, blockedB, blockedR, blockedG, colorless: blockedC);
        }
        if (!success)
        {
            return false;
        }

        // CR 106.4 — consume the satisfying provenance slots by the per-color
        // delta (colored pips + colored mana spent on generic). The withheld
        // restricted mana was held back across the spend, so the delta only ever
        // covers spendable mana; a satisfying restricted slot whose unit paid the
        // cost fires its OnSpent reaction here.
        ConsumeSlotsForSpend(ValueObjects.ManaColor.White, poolBefore.White - _manaPool.White, context);
        ConsumeSlotsForSpend(ValueObjects.ManaColor.Blue, poolBefore.Blue - _manaPool.Blue, context);
        ConsumeSlotsForSpend(ValueObjects.ManaColor.Black, poolBefore.Black - _manaPool.Black, context);
        ConsumeSlotsForSpend(ValueObjects.ManaColor.Red, poolBefore.Red - _manaPool.Red, context);
        ConsumeSlotsForSpend(ValueObjects.ManaColor.Green, poolBefore.Green - _manaPool.Green, context);
        ConsumeSlotsForSpend(ValueObjects.ManaColor.Colorless, poolBefore.Colorless - _manaPool.Colorless, context);

        return true;
    }

    /// <summary>
    /// CR 106.4 — consume up to <paramref name="count"/> provenance slots of
    /// <paramref name="color"/> (FIFO) that the <paramref name="context"/>
    /// permits, firing each slot's <see cref="Mana.ManaProvenanceSlot.OnSpent"/>
    /// reaction with the spent-on card (the ability source for an ability spend,
    /// the cast card for a spell spend). Restricted slots the context doesn't
    /// permit are skipped (they stay floating). No-op for a non-positive count.
    /// </summary>
    private void ConsumeSlotsForSpend(ValueObjects.ManaColor color, int count, Mana.ManaSpendContext context)
    {
        if (count <= 0) return;
        var spentOn = context.IsAbilitySpend ? context.AbilitySource : context.Spell?.Card;
        var consumed = 0;
        for (var i = 0; i < _manaProvenance.Count && consumed < count;)
        {
            var slot = _manaProvenance[i];
            if (slot.Color == color && slot.CanSpendOn(context))
            {
                _manaProvenance.RemoveAt(i);
                slot.OnSpent?.Invoke(spentOn);
                consumed++;
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>
    /// CR 106.4 — temporarily remove the given colored mana from the pool
    /// WITHOUT touching the provenance ledger, so the
    /// <see cref="Majik.Core.Costs.ManaPaymentResolver"/> can hold back
    /// spend-restricted mana across a bucketed payment (the pool has no
    /// per-slot view and would otherwise greedily spend a restricted unit on a
    /// generic pip). Pair with <see cref="RestoreColoredMana"/> — the withheld
    /// mana stays floating with its restriction slots intact. Clamped at zero.
    /// </summary>
    public void WithholdColoredMana(int white, int blue, int black, int red, int green, int colorless = 0)
    {
        _manaPool = _manaPool.RemoveColored(white, blue, black, red, green, colorless: colorless);
    }

    /// <summary>
    /// CR 106.4 — restore mana previously held back by
    /// <see cref="WithholdColoredMana"/> after a payment, again without
    /// touching the provenance ledger (the slots were never removed). The
    /// <paramref name="colorless"/> count restores withheld colorless ({C})
    /// restricted mana into the Generic bucket (Karn, Legacy Reforged).
    /// </summary>
    public void RestoreColoredMana(int white, int blue, int black, int red, int green, int colorless = 0)
    {
        _manaPool = _manaPool.AddColored(white, blue, black, red, green, colorless: colorless);
    }

    /// <summary>
    /// Empty the mana pool (happens at end of steps/phases per Rule 500.4).
    /// All slot-level mana provenance (CR 106.4) dies with the floating mana.
    ///
    /// <para>CR 500.4 exception: a unit of mana flagged
    /// <see cref="Mana.ManaProvenanceSlot.DoesNotEmpty"/> ("Until end of turn,
    /// you don't lose this mana as steps and phases end" — Karn, Legacy
    /// Reforged) survives a STEP/PHASE-boundary empty (<paramref name="endOfTurn"/>
    /// = <c>false</c>): its pool unit and provenance slot are retained. The
    /// END-OF-TURN empty (<paramref name="endOfTurn"/> = <c>true</c>, the
    /// default) clears everything — the "until end of turn" rider then lapses
    /// (CR 514.2).</para>
    /// </summary>
    /// <param name="endOfTurn"><c>true</c> (default) ⇒ the cleanup/end-of-turn
    /// empty: every floating unit clears, doesn't-empty rider included.
    /// <c>false</c> ⇒ a step/phase-boundary empty: doesn't-empty mana is
    /// retained.</param>
    public void EmptyManaPool(bool endOfTurn = true)
    {
        if (endOfTurn || _manaProvenance.All(s => !s.DoesNotEmpty))
        {
            // End of turn, OR no protected mana floating — full empty (fast
            // path identical to the legacy behaviour).
            _manaPool = _manaPool.EmptyPool();
            _manaProvenance.Clear();
            return;
        }

        // Step/phase boundary with at least one doesn't-empty unit floating.
        // Retain exactly those units (and their provenance slots); empty the
        // rest. Rebuild the pool from the surviving slots so the bucket counts
        // stay in lock-step with the ledger (CR 500.4 exception). Colorless
        // ({C}) survivors map back into the Generic pool bucket (CR 106.1b).
        var survivors = _manaProvenance.Where(s => s.DoesNotEmpty).ToList();
        _manaProvenance.Clear();
        _manaProvenance.AddRange(survivors);

        int w = 0, u = 0, b = 0, r = 0, g = 0, colorless = 0;
        foreach (var slot in survivors)
        {
            switch (slot.Color)
            {
                case ValueObjects.ManaColor.White: w++; break;
                case ValueObjects.ManaColor.Blue: u++; break;
                case ValueObjects.ManaColor.Black: b++; break;
                case ValueObjects.ManaColor.Red: r++; break;
                case ValueObjects.ManaColor.Green: g++; break;
                default: colorless++; break; // Colorless → Colorless bucket (CR 107.4c)
            }
        }
        _manaPool = ValueObjects.ManaPool.Empty
            .AddColored(white: w, blue: u, black: b, red: r, green: g, colorless: colorless);
    }

    // ── Simulation support ────────────────────────────────────────────────────

    /// <summary>
    /// Sim-only: a new Player carrying this player's scalar runtime state
    /// (life, counters, mana pool, flag bits) but with empty zones.
    /// Zone contents and reference fields are populated by
    /// <see cref="Simulation.GameStateCloner"/> in later passes.
    /// </summary>
    internal Player CloneEmpty()
    {
        // preserves: Name, LifeTotal
        var clone = new Player(Name, startingLife: LifeTotal);

        // ── Identity ─────────────────────────────────────────────────────────
        // Preserve the original's stable Id so snapshot equality holds:
        // Player.Id is the key emitted into PlayerDto and GameStateDto.
        clone.Id = Id;

        // ── Scalar counters ──────────────────────────────────────────────────
        // PoisonCounters has internal set — assign directly.
        clone.PoisonCounters = PoisonCounters;
        // EnergyCounters has private set — CommitCounters is internal and writes
        // the right field (no replacement bus in a sim shell; guard omitted).
        clone.EnergyCounters = EnergyCounters;
        // _otherCounters: copy all generic player-counter entries (Experience, etc.)
        foreach (var (type, count) in _otherCounters)
            clone._otherCounters[type] = count;

        // ── Mana pool ────────────────────────────────────────────────────────
        // ManaPool is an immutable value object — safe to assign directly.
        clone._manaPool = _manaPool;
        // _manaProvenance: List<ManaProvenanceSlot> — copy into a NEW list.
        // Slots are records (source refs are kept as-is; sim doesn't need them
        // independently mutable at slot level).
        clone._manaProvenance.AddRange(_manaProvenance);

        // ── Boolean / flag bits ──────────────────────────────────────────────
        clone._hasLost = _hasLost;
        clone.TriedToDrawFromEmptyLibrary = TriedToDrawFromEmptyLibrary;
        clone.LifeLostThisTurn = LifeLostThisTurn;
        clone.SpellsCastThisTurn = SpellsCastThisTurn;
        clone.WasDealtDamageThisTurn = WasDealtDamageThisTurn;
        clone.CompanionUsedThisGame = CompanionUsedThisGame;
        clone.AutoPayKeepsLastLife = AutoPayKeepsLastLife;
        clone.NeverPaysLastLifeForMana = NeverPaysLastLifeForMana;
        clone.HasNoMaximumHandSizeForRestOfGame = HasNoMaximumHandSizeForRestOfGame;
        clone._hasCitysBlessing = _hasCitysBlessing;

        // ── Emblems ──────────────────────────────────────────────────────────
        // Emblem definitions are immutable — share by reference in the new list.
        clone._emblems.AddRange(_emblems);

        // Ring / Replacements: later task (reference-bearing)

        return clone;
    }

    /// <summary>
    /// #4148 — simulation pass 2d: this copy's mana provenance (the abilities
    /// that made the mana in its pool, with their spend reactions) and its
    /// emblems are the copy's own, bound to the copy's cards and players.
    /// </summary>
    internal void RebindBehaviour(Simulation.SimRebinder rebinder)
    {
        for (var i = 0; i < _manaProvenance.Count; i++)
            _manaProvenance[i] = (Mana.ManaProvenanceSlot)rebinder.Rebind(_manaProvenance[i])!;
        for (var i = 0; i < _emblems.Count; i++)
            _emblems[i] = (Majik.Core.Cards.Emblem)rebinder.Rebind(_emblems[i])!;
    }

    /// <summary>
    /// Sim/test-only: set the life total directly, bypassing event
    /// publication. Use <see cref="GainLife"/> / <see cref="LoseLife"/>
    /// for in-game changes.
    /// </summary>
    internal void SetLifeTotal(int value) => LifeTotal = value;

    public override string ToString()
    {
        return $"{Name} ({_lifeTotal.Value} life, {_manaPool} mana)";
    }
}
