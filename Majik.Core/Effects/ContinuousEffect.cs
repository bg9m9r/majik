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
public abstract class ContinuousEffect : IHoldsObjects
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

    /// <summary>A sim clone is the same effect: it keeps its creation stamp, so the
    /// copy orders it as the live game does (CR 613.7).</summary>
    internal void CopyCreationTimeFrom(ContinuousEffect other) => CreatedAt = other.CreatedAt;

    /// <summary>CR 613.7b — a copy of this effect made for another object is created now: stamped by the game it is made in.</summary>
    internal void RenewCreationTime(TimestampAuthority game) => CreatedAt = game.ForAnEffect();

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
    /// keyword grant to "creatures you control", "creatures lose all
    /// abilities")? It answers by the card types after layers 1-4
    /// (<see cref="Permanent.IsEffectivelyCreature"/>, which reads
    /// <see cref="ContinuousEffectsService.EffectiveTypes"/>), so a land animated
    /// into a creature counts, a creature card that is no creature now does not,
    /// and asking never re-enters the later layer's pass.
    /// Effects of layer 4 or earlier must not call it for the object they are
    /// deciding on (they would depend on themselves).
    /// </summary>
    protected internal static bool IsCreatureForLaterLayer(Permanent permanent) =>
        permanent.IsEffectivelyCreature();

    /// <summary>
    /// CR 613 — mutate the working-set for a permanent. Default dispatches
    /// to <see cref="Apply(CreatureCharacteristics)"/> when the chars are a
    /// creature row; otherwise no-op. Permanent-level effects override.
    /// </summary>
    public virtual void Apply(PermanentCharacteristics chars)
    {
        if (chars is CreatureCharacteristics cc) Apply(cc);
    }

    /// <summary>CR 613.1f, 613.6 — true for an effect that gives abilities in
    /// layer 6 and does the rest in its own later <see cref="Layer"/> ("get
    /// +1/+1 and have islandwalk").</summary>
    internal virtual bool GrantsAbilitiesBeforeItsLayer => false;

    /// <summary>What the effect does in <paramref name="layer"/>: all of it,
    /// unless <see cref="GrantsAbilitiesBeforeItsLayer"/>.</summary>
    internal virtual void ApplyIn(Layer layer, PermanentCharacteristics chars) => Apply(chars);

    /// <summary>
    /// CR 613.7b — when this effect was created: stamped by the game's
    /// timestamp authority as the effect object is made, which for the effect
    /// of a resolving spell or ability is as it resolves.
    /// </summary>
    internal Majik.Core.Layers.Timestamp CreatedAt { get; private set; } = TimestampAuthority.Current.ForAnEffect();

    /// <summary>
    /// CR 611.3 — the permanent whose own static ability generates this effect,
    /// while it is on the battlefield; null for an effect a resolving spell or
    /// ability created (CR 611.2). The one answer for the layer order here and
    /// for the layer engine's view of the game.
    /// </summary>
    internal Permanent? StaticAbilityOf =>
        this is StaticAbilityEffect { StaticSource: { Zone: Majik.Core.Zones.ZoneType.Battlefield } bearer }
        && !ExpiresAtEndOfTurn && !ExpiresAtControllersNextTurn
            ? bearer
            : null;

    /// <summary>
    /// CR 613.7 — the timestamp the effect is ordered by within its layer. The
    /// effect of a permanent's static ability has the timestamp of that
    /// permanent (CR 613.7a), which is renewed as it becomes attached, is turned
    /// face up or down, or transforms (CR 613.7e-g); any other effect has the
    /// time it was created (CR 613.7b). Every value comes from the game's
    /// <see cref="TimestampAuthority"/>.
    /// </summary>
    public Majik.Core.Layers.Timestamp Timestamp =>
        this is StaticAbilityEffect own && StaticAbilityOf is { } bearer
            ? TimestampAuthority.OfAStaticAbility(bearer.Timestamp, own.GainedAt) : CreatedAt;

    /// <summary>
    /// CR 613.1g — the permanent generating this continuous effect, when one
    /// exists. Null for floating effects (e.g. spell-resolution Giant Growth)
    /// that have no on-battlefield source; an effect created for one object may
    /// name that object here. It says nothing about whose ability the effect
    /// is, so "loses all abilities" asks <see cref="StaticAbilityOf"/> instead.
    /// </summary>
    public virtual Permanent? Source => null;

    /// <summary>
    /// CR 609.7 — the source object of the spell or ability that was resolving
    /// when this effect was registered (<see cref="DamageSourceScope"/>): the card
    /// of a spell, the source of an ability. Null for an effect made outside any
    /// resolution (a replacement as an object enters, a test).
    /// </summary>
    internal Majik.Core.Cards.ICard? CreatedBy { get; set; }

    /// <summary>
    /// CR 113.7, 611.3 — the object this effect comes from, for saying where an
    /// ability it adds comes from (<see cref="AbilityOrigin"/>): the permanent
    /// whose static ability generates it, else the object whose spell or
    /// ability created it, else its <see cref="Source"/>. The one answer for
    /// every effect, whatever its class.
    /// </summary>
    internal Majik.Core.Cards.ICard? OriginObject =>
        (this as StaticAbilityEffect)?.StaticSource ?? CreatedBy ?? Source;

    private AbilityOrigin? _origin;

    /// <summary>What an ability this effect adds is said to come from, made once.</summary>
    internal AbilityOrigin Origin => _origin ??= new AbilityOrigin(OriginObject);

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
    /// <see cref="Majik.Core.Effects.PtEffects.BecomesPt"/> created by Dress Down or Oko, whose source is the
    /// Dress Down/Oko enchantment/planeswalker but whose <c>_target</c> is the affected
    /// creature) — override this to return their <c>_target</c> field instead.
    ///
    /// <para>This intentionally does NOT override <see cref="Source"/>. <c>Source</c>
    /// carries live semantics (CES cache-invalidation wiring via
    /// <c>ActiveEffects</c>, the log's label); the anchor is sim-only.</para>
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
    /// <see cref="ControlEffects"/>, which swaps the target's
    /// real <see cref="Permanent.Controller"/> — override this to restore that
    /// state when their duration ends. The service drops the effect from
    /// <c>_effects</c> in the same pass, so the hook fires at most once per
    /// removal; making the override idempotent is still recommended (mirrors
    /// <see cref="Majik.Core.Effects.AbilityEffects"/> grant).</para>
    /// </summary>
    public virtual void OnExpired() { }

    /// <summary>Fired by <see cref="ContinuousEffectsService.Register"/> once
    /// the effect is registered there: an effect that changes real game state
    /// (<see cref="ControlEffects"/>) does it here.</summary>
    internal virtual void OnRegistered(ContinuousEffectsService service) { }

    // ── CR 400.7 / 611.2c — the objects a created effect applies to ─────────

    private List<TrackedObject>? _tracked;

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
        if (TrackedObject.Of(card) is { } tracked) (_tracked ??= new()).Add(tracked);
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
        if (TrackedObject.NextOnTheBattlefield(card) is { } tracked) (_tracked ??= new()).Add(tracked);
    }

    /// <summary>Called by <see cref="ContinuousEffectsService.Register"/>: the
    /// effect applies to its objects as they are when it is registered.</summary>
    internal void StampTrackedObjects()
    {
        if (_tracked is null) return;
        foreach (var t in _tracked) t.TakeNow();
    }

    /// <summary>The objects this effect applies to are still those objects
    /// (CR 400.7, <see cref="TrackedObject.Current"/>). An effect that tracks
    /// nothing is unaffected.</summary>
    internal bool TrackedObjectsPresent()
    {
        if (_tracked is null) return true;
        foreach (var t in _tracked)
        {
            if (t.Current is null) return false;
        }
        return true;
    }

    /// <summary>A tracked object is gone for good (<see cref="TrackedObject.IsGone"/>).</summary>
    internal bool TrackedObjectGone()
    {
        if (_tracked is null) return false;
        foreach (var t in _tracked)
        {
            if (t.IsGone) return true;
        }
        return false;
    }

    /// <summary>What the service asks: the effect applies now and its objects
    /// are still the objects it was created for.</summary>
    public bool IsLive() => IsActive() && TrackedObjectsPresent()
        && (RequiredAbility is not { } requirement || requirement.Card.HasAttachedAbility(requirement.Ability));

    internal (Card Card, Abilities.IAbility Ability)? RequiredAbility { get; set; }

    /// <summary>The objects this effect tracks, for the sim clone and tests.</summary>
    internal IEnumerable<Card> TrackedCards => _tracked?.Select(t => t.Card) ?? Enumerable.Empty<Card>();

    /// <summary>
    /// CR 608.2h — the objects whose last known information this effect may
    /// still ask for, for as long as it is registered: the ones it applies to
    /// and the permanent it comes from.
    /// </summary>
    IEnumerable<ObjectRef> IHoldsObjects.HeldObjects
    {
        get
        {
            if (_tracked is not null)
            {
                foreach (var t in _tracked) yield return t.Ref;
            }

            if (_sourceWhenRegistered is { } source) yield return source;
        }
    }

    // The object the source was as the effect was first registered.
    private ObjectRef? _sourceWhenRegistered;

    /// <summary>Called by <see cref="ContinuousEffectsService.Register"/>.</summary>
    internal void NoteSourceObject() => _sourceWhenRegistered ??= Source?.Ref;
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

    /// <summary>CR 613.4d — an odd number of switches has applied, so the
    /// counters (7c, applied after the cached layers) land the other way round.</summary>
    internal bool Switched { get; set; }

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
