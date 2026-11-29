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
    public virtual bool ExpiresAtControllersNextTurn => false;

    /// <summary>
    /// The player whose next turn ends this effect's duration (the controller of
    /// the ability that created it — Liliana / Vivien / Karn "+1: … until your
    /// next turn"). Null unless <see cref="ExpiresAtControllersNextTurn"/> is true.
    /// </summary>
    public virtual Player? ExpiryController => null;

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
}

/// <summary>
/// Mutable working-set the layer system builds up. Starts from the card's
/// printed values; each layer mutates in turn. The service hands the final
/// result back to <see cref="Creature.Power"/> / Toughness / keyword checks.
/// </summary>
public sealed class CreatureCharacteristics : PermanentCharacteristics
{
    public int Power { get; set; }
    public int Toughness { get; set; }
}
