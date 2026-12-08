using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613 — a single continuous effect. Applies in <see cref="Layer"/>
/// order. Stays active while <see cref="IsActive"/> returns true.
/// Mutators receive the in-flight <see cref="CreatureCharacteristics"/>
/// and modify it in place.
/// </summary>
public abstract class ContinuousEffect
{
    public abstract Layer Layer { get; }

    /// <summary>Card the effect targets — used by the service to scope.</summary>
    public abstract bool AppliesTo(Creature creature);

    /// <summary>Whether the effect applies at this moment. See <see cref="HasEnded"/>
    /// for whether it is over for good.</summary>
    public virtual bool IsActive() => true;

    /// <summary>
    /// CR 611.2b, 400.7 — true when this effect is over for good, so
    /// <see cref="ContinuousEffectsService.Prune"/> drops it. For an effect of a
    /// resolved spell or ability, inactive means over: the object it affects
    /// left the battlefield, or its "for as long as" duration lapsed. A static
    /// ability's effect derives from <see cref="StaticAbilityEffect"/>, which
    /// ends only with its source object (CR 611.3a).
    /// </summary>
    public virtual bool HasEnded() => !IsActive();

    /// <summary>True if this effect expires in the cleanup step (CR 514).</summary>
    public virtual bool ExpiresAtEndOfTurn => false;

    /// <summary>False for an effect that changes no characteristic (CR 613):
    /// a restriction the combat or activation checks query directly, whose
    /// <see cref="Apply(CreatureCharacteristics)"/> is a no-op. The layer
    /// pass skips it without evaluating <see cref="AppliesTo(Creature)"/>,
    /// so its predicate may itself read a permanent's characteristics
    /// ("creatures without flying can't block") without re-entering the
    /// pass it would otherwise be part of.</summary>
    public virtual bool ChangesCharacteristics => true;

    /// <summary>
    /// CR 514.2 / CR 800.4-class duration — true iff this effect lasts "until
    /// <see cref="ExpiryController"/>'s next turn" rather than merely until end
    /// of turn. The two differ on the opposing turn(s) that immediately follow
    /// the source's turn: an until-end-of-turn effect ends in this turn's
    /// cleanup, whereas an "until your next turn" effect persists across those
    /// intervening turns and ends only when its controller's own next turn
    /// begins (drained in the untap step — see
    /// <see cref="ContinuousEffectsService.ExpireAtControllersNextUntap"/>).
    ///
    /// <para>An effect that returns true here MUST also expose a non-null
    /// <see cref="ExpiryController"/>, and MUST leave <see cref="ExpiresAtEndOfTurn"/>
    /// false (the two durations are mutually exclusive — the end-of-turn sweep
    /// would otherwise drop it a full turn early).</para>
    /// </summary>
    public virtual bool ExpiresAtControllersNextTurn => _untilNextTurnOf is not null;

    /// <summary>
    /// The player whose next turn ends this effect's duration (the controller of
    /// the ability that created it — Liliana / Vivien / Karn "+1: … until your
    /// next turn"). Null unless <see cref="ExpiresAtControllersNextTurn"/> is true.
    /// </summary>
    public virtual Player? ExpiryController => _untilNextTurnOf;

    private Player? _untilNextTurnOf;

    /// <summary>
    /// CR 611.2b, 514.2 — give this effect the duration "until <paramref name="player"/>'s next turn":
    /// the one mechanism for every effect with that wording (Karn, Liliana, Vivien, ...). It
    /// replaces an end-of-turn duration the effect would otherwise have (the cleanup sweep leaves
    /// it alone) and ends when the player's next turn begins
    /// (<see cref="ContinuousEffectsService.ExpireAtControllersNextUntap"/>). Call it before
    /// registering the effect; returns the effect.
    /// </summary>
    public ContinuousEffect UntilNextTurnOf(Player player)
    {
        _untilNextTurnOf = player ?? throw new ArgumentNullException(nameof(player));
        return this;
    }

    /// <summary>The player a duration given by <see cref="UntilNextTurnOf"/> names, or null.</summary>
    internal Player? NextTurnDuration => _untilNextTurnOf;

    /// <summary>Carry another effect's duration (a sim clone), the player named by <paramref name="map"/>.</summary>
    internal void CopyNextTurnDurationFrom(ContinuousEffect other, Func<Player, Player?> map)
    {
        if (other._untilNextTurnOf is { } p && map(p) is { } mapped) _untilNextTurnOf = mapped;
    }

    /// <summary>
    /// The 1-based turn number on which this effect was registered, stamped by
    /// <see cref="ContinuousEffectsService.Register"/>. The controller-keyed
    /// expiry sweep skips the untap step of the SAME turn the effect was created
    /// on (an effect created during its controller's own turn must survive that
    /// turn's already-elapsed untap and end at the controller's NEXT untap), so
    /// it compares this against the live turn number. Zero until stamped (effects
    /// built outside a live game graph — pure unit tests — that never reach the
    /// untap sweep).
    /// </summary>
    internal int CreatedOnTurn { get; set; }

    public abstract void Apply(CreatureCharacteristics chars);

    /// <summary>
    /// CR 613 — does this effect apply to <paramref name="permanent"/>?
    /// Default routes to the creature overload when the permanent IS a
    /// creature, otherwise returns false. Permanent-level effects (e.g.
    /// land type-changers like Blood Moon) override.
    /// </summary>
    public virtual bool AppliesTo(Permanent permanent) =>
        permanent is Creature c && AppliesTo(c);

    /// <summary>
    /// #4352 — CR 205.1b / 613.8: is <paramref name="permanent"/> a creature for
    /// an effect of layer 5 or later that applies to creatures (an anthem, a
    /// keyword grant to "creatures you control")? An object of the
    /// <see cref="Creature"/> class answers as it always has; any other
    /// permanent answers by its card types after layers 1-4
    /// (<see cref="Permanent.IsEffectivelyCreature"/>, which reads
    /// <see cref="ContinuousEffectsService.EffectiveTypes"/>), so a land animated
    /// into a creature counts, and asking never re-enters the later layer's pass.
    /// Effects of layer 4 or earlier must not call it for the object they are
    /// deciding on (they would depend on themselves).
    /// </summary>
    protected static bool IsCreatureForLaterLayer(Permanent permanent) =>
        permanent is Creature || permanent.IsEffectivelyCreature();

    /// <summary>
    /// CR 613 — mutate the working-set for a permanent. Default dispatches
    /// to <see cref="Apply(CreatureCharacteristics)"/> when the chars are a
    /// creature row; otherwise no-op. Permanent-level effects override.
    /// </summary>
    public virtual void Apply(PermanentCharacteristics chars)
    {
        if (chars is CreatureCharacteristics cc) Apply(cc);
    }

    // Determinism (PLAN 08 prerequisite): CR 613.7 layer-ordering timestamp
    // comes from the per-game logical clock, not wall-clock. Consumed by
    // ContinuousEffectsService layer ordering. Assigned in construction order
    // (the order UtcNow approximated) so layer ordering is unchanged but
    // reproducible on replay.
    public DateTime Timestamp { get; } = LogicalClockScope.Current.NextTimestamp();

    /// <summary>
    /// CR 613.1g — the permanent generating this continuous effect, when one
    /// exists. Null for floating effects (e.g. spell-resolution Giant Growth)
    /// that have no on-battlefield source. The service uses this to suppress
    /// effects whose source has had its abilities removed by a Humility-class
    /// Layer 6 effect.
    /// </summary>
    public virtual Permanent? Source => null;

    /// <summary>
    /// Human-readable label for the action log (CR 613 layer effects).
    /// Defaults to the source card name; notable effects (lords, control
    /// swaps) may override for a more specific phrase.
    /// </summary>
    public virtual string Description => Source?.Name is { Length: > 0 } n ? $"{n} effect" : "continuous effect";

    /// <summary>
    /// CR 613.8 — return true iff this effect depends on <paramref name="other"/>:
    /// applying <c>other</c> first would change this effect's existence, what it
    /// does, or the set of objects it applies to. Default: no dependency.
    /// </summary>
    public virtual bool DependsOn(ContinuousEffect other) => false;

    /// <summary>
    /// Sim-only: the permanent the <see cref="Majik.Core.Simulation.GameStateCloner"/> uses
    /// to locate and re-register this effect on the cloned battlefield. Defaults to
    /// <see cref="Source"/> (correct for effects whose source IS the affected permanent,
    /// e.g. lord/anthem effects). Target-capturing effects — where <see cref="Source"/>
    /// is null or a DIFFERENT permanent from the one the effect applies to (e.g.
    /// <see cref="BecomesPTEffect"/> created by Dress Down or Oko, whose source is the
    /// Dress Down/Oko enchantment/planeswalker but whose <c>_target</c> is the affected
    /// creature) — override this to return their <c>_target</c> field instead.
    ///
    /// <para>This intentionally does NOT override <see cref="Source"/>. <c>Source</c>
    /// carries live semantics (CR 613.6 ability-suppression, CES cache-invalidation
    /// wiring via <c>ActiveEffects</c>); pointing it at <c>_target</c> caused the
    /// Phase 2A B2 regression (DressDownTests / OkoTests failed because
    /// <c>ComputeStrippedSet</c> included the target in the stripped set, then the
    /// suppression filter dropped the BecomesPTEffect). The anchor is sim-only.</para>
    /// </summary>
    internal virtual Permanent? SimAnchorPermanent => Source;

    /// <summary>
    /// Sim-only: reconstruct this effect bound to <paramref name="clonedSource"/> for a
    /// search-sandbox clone, so it re-applies on the cloned battlefield. Returns null when
    /// this effect type isn't (yet) sim-cloneable — the cloner then skips it (eval loses
    /// that effect, acceptable until the bespoke long-tail is ported). P/T effects override.
    ///
    /// <para>Implementations must copy ALL configuration fields from <c>this</c> and point
    /// only the source reference at <paramref name="clonedSource"/>, so the reconstructed
    /// effect is behaviourally identical to the original within the clone universe.</para>
    /// </summary>
    internal virtual ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers) => null;

    /// <summary>
    /// Lifecycle hook fired by <see cref="ContinuousEffectsService"/> when this
    /// effect is dropped from the registry — during end-of-turn cleanup
    /// (<see cref="ContinuousEffectsService.ExpireEndOfTurn"/>, CR 514.2),
    /// inactive-effect pruning (<see cref="ContinuousEffectsService.Prune"/>),
    /// or explicit <see cref="ContinuousEffectsService.Unregister"/>.
    ///
    /// <para>Most effects are pure mutators of the computed working set and
    /// need no teardown (default: no-op). Effects that mutate <i>actual</i>
    /// game state on registration — e.g.
    /// <see cref="TemporaryControlChangeEffect"/>, which swaps the target's
    /// real <see cref="Permanent.Controller"/> — override this to restore that
    /// state when their duration ends. The service drops the effect from
    /// <c>_effects</c> in the same pass, so the hook fires at most once per
    /// removal; making the override idempotent is still recommended (mirrors
    /// <see cref="GrantAbilityEffect.Revoke"/>).</para>
    /// </summary>
    public virtual void OnExpired() { }

    // ── CR 400.7 / 611.2c — the objects a created effect applies to ─────────

    private List<TrackedObject>? _tracked;

    private sealed class TrackedObject(Card card, bool nextBattlefieldIncarnation)
    {
        public Card Card { get; } = card;
        public bool NextBattlefieldIncarnation { get; } = nextBattlefieldIncarnation;
        /// <summary>The <see cref="Card.ZoneChangeCount"/> of the object the
        /// effect applies to: stamped when the effect is registered, or, for
        /// the next battlefield object, when the card is first seen there.</summary>
        public int? Incarnation { get; set; }
        /// <summary>The count when the effect was registered (next battlefield object only).</summary>
        public int Registered { get; set; }

        /// <summary>For the next battlefield object: lock onto the permanent
        /// the card became, the first time it is seen on the battlefield after
        /// registration. On its way it may pass through the stack (a spell cast
        /// from the hand, graveyard or exile); any other zone ends it.</summary>
        public void Observe()
        {
            if (!NextBattlefieldIncarnation || Incarnation is not null) return;
            if (Card.ZoneChangeCount > Registered && Card.Zone == Majik.Core.Zones.ZoneType.Battlefield)
                Incarnation = Card.ZoneChangeCount;
        }

        /// <summary>For the next battlefield object not yet locked: the card
        /// moved somewhere other than the stack or the battlefield (countered,
        /// exiled, returned to hand), so no permanent will be that object.</summary>
        public bool MissedTheBattlefield =>
            NextBattlefieldIncarnation && Incarnation is null
            && Card.ZoneChangeCount > Registered
            && Card.Zone is not (Majik.Core.Zones.ZoneType.Stack or Majik.Core.Zones.ZoneType.Battlefield);
    }

    /// <summary>
    /// CR 611.2c / 400.7 — this effect, created by a resolving spell or
    /// ability, applies to <paramref name="card"/> as the object it is when
    /// the effect is registered. If the card changes zones, the new object
    /// is not affected: the effect stops applying and is pruned (Dismember's
    /// -5/-5 does not follow an undying Young Wolf back). Declared by each
    /// created effect that applies to particular objects; the service checks it.
    /// </summary>
    protected void Tracks(ICard? card, ObjectTracking how)
    {
        switch (how)
        {
            case ObjectTracking.ThisObject: Tracks(card); break;
            case ObjectTracking.NextBattlefieldObject: TracksNextBattlefieldIncarnation(card); break;
        }
    }

    /// <inheritdoc cref="Tracks(ICard?, ObjectTracking)"/>
    protected void Tracks(ICard? card)
    {
        if (card is not Card c) return;
        (_tracked ??= new()).Add(new TrackedObject(c, nextBattlefieldIncarnation: false));
    }

    /// <summary>
    /// CR 611.2 — as <see cref="Tracks"/>, for an effect created for a
    /// permanent spell (or a card being put onto the battlefield) before it
    /// lands: it applies to the permanent the card becomes when it next
    /// arrives on the battlefield, passing through the stack if it is being
    /// cast, and to nothing if it goes elsewhere first (countered, exiled).
    /// Never a default: each class that uses it says why.
    /// </summary>
    protected void TracksNextBattlefieldIncarnation(ICard? card)
    {
        if (card is not Card c) return;
        if (c.Zone == Majik.Core.Zones.ZoneType.Battlefield) { Tracks(c); return; }
        (_tracked ??= new()).Add(new TrackedObject(c, nextBattlefieldIncarnation: true));
    }

    /// <summary>Stamped by <see cref="ContinuousEffectsService.Register"/>.</summary>
    internal void StampTrackedObjects()
    {
        if (_tracked is null) return;
        foreach (var t in _tracked)
        {
            if (t.NextBattlefieldIncarnation) t.Registered = t.Card.ZoneChangeCount;
            else t.Incarnation ??= t.Card.ZoneChangeCount;
        }
    }

    /// <summary>The objects this effect applies to are still those objects
    /// (CR 400.7). An effect that tracks nothing is unaffected.</summary>
    internal bool TrackedObjectsPresent()
    {
        if (_tracked is null) return true;
        foreach (var t in _tracked)
        {
            t.Observe();
            if (t.NextBattlefieldIncarnation && t.Incarnation is null) return false; // not on the battlefield yet
            if (t.Incarnation is not { } n) continue;
            if (t.Card.ZoneChangeCount != n) return false;
        }
        return true;
    }

    /// <summary>A tracked object is gone for good: it changed zones again (or
    /// its next zone change was not onto the battlefield).</summary>
    internal bool TrackedObjectGone()
    {
        if (_tracked is null) return false;
        foreach (var t in _tracked)
        {
            t.Observe();
            if (t.MissedTheBattlefield) return true;
            if (t.Incarnation is { } n && t.Card.ZoneChangeCount != n) return true;
        }
        return false;
    }

    /// <summary>What the service asks: the effect applies now and its objects
    /// are still the objects it was created for.</summary>
    public bool IsLive() => IsActive() && TrackedObjectsPresent();

    /// <summary>The objects this effect tracks, for the sim clone and tests.</summary>
    internal IEnumerable<Card> TrackedCards => _tracked?.Select(t => t.Card) ?? Enumerable.Empty<Card>();
}

/// <summary>
/// Mutable working-set the layer system builds up. Starts from the card's
/// printed values; each layer mutates in turn. The service hands the final
/// result back to <see cref="Creature.Power"/> / Toughness / keyword checks.
/// </summary>
/// <summary>
/// CR 400.7 / 611.2 — which object a created continuous effect applies to.
/// </summary>
public enum ObjectTracking
{
    /// <summary>The object the card is when the effect is registered; a zone
    /// change ends the effect for it (the default for created effects).</summary>
    ThisObject,
    /// <summary>The permanent the card's very next zone change puts onto the
    /// battlefield: an effect created for a card as it enters (an enters-as-copy
    /// replacement, a spell's "it gains haste"). Never a default; each caller
    /// says why.</summary>
    NextBattlefieldObject,
    /// <summary>Not tracked: the card's own static ability built with the card
    /// (a type chosen when the card is built), which applies to whatever
    /// object the card is on the battlefield.</summary>
    None,
}

public sealed class CreatureCharacteristics : PermanentCharacteristics
{
    public int Power { get; set; }
    public int Toughness { get; set; }

    /// <summary>CR 604.3 / 613.4a — the object's characteristic-defining power
    /// and toughness ability as the layers so far leave it: seeded from the
    /// card, replaced by a copy effect (layer 1), removed with all abilities
    /// (layer 6), applied in layer 7a.</summary>
    public Majik.Core.Cards.CharacteristicPowerToughness? CharacteristicPowerToughness { get; set; }

    /// <summary>CR 613.4c — the object's own "gets +N/+N" ability, carried
    /// through the layers like <see cref="CharacteristicPowerToughness"/> and
    /// applied in layer 7c.</summary>
    public Majik.Core.Cards.PowerToughnessModifier? PowerToughnessModifier { get; set; }
}
