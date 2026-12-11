using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// "Would deal damage" intent passed through <see cref="ReplacementBus"/>
/// before damage is actually applied (CR 614 + 615 prevention).
/// The recipient is one player or permanent. A permanent can qualify for
/// several recipient types.
///
/// <see cref="IsCombatDamage"/> discriminates combat damage (CR 510.1) from
/// every other damage-dealing path (spell resolution, activated/triggered
/// abilities, "ping" effects). Combat damage is stamped <c>true</c> by
/// <see cref="Majik.Core.Combat.CombatFlow"/> when it publishes the
/// per-creature damage intent during the combat damage step; every other
/// caller leaves the flag at its default <c>false</c>. Replacement effects
/// that specifically read combat damage (e.g. "If equipped creature would
/// deal combat damage, it deals double that damage instead" on Inquisitor's
/// Flail, the Fog family's "prevent all combat damage" shields) gate on
/// this flag rather than guessing from the source/target shape.
/// </summary>
public sealed record DamageIntent(
    object Source,
    int Amount,
    // #4352 — typed Permanent: damage to a land animated into a creature
    // (earthbend, a manland) is damage to a creature (CR 120.3e) and passes
    // through the same prevention and replacement effects (CR 615, 614).
    Permanent? TargetCreature = null,
    Player? TargetPlayer = null,
    // Typed Permanent (not Planeswalker) so combat damage to a creature-front
    // DFC flipped to its planeswalker back (CR 711, IsEffectivePlaneswalker)
    // flows through the same replacement pipeline as a real planeswalker.
    Permanent? TargetPlaneswalker = null) : IReplaceableEvent
{
    public Permanent? TargetBattle { get; init; }
    internal Permanent? TargetPermanent => TargetCreature ?? TargetPlaneswalker ?? TargetBattle;
    internal Player? RecipientController => TargetPlayer ?? TargetPermanent?.Controller;
    internal object? Target => (object?)TargetPlayer ?? TargetPermanent;

    Player? IReplaceableEvent.AffectedPlayer =>
        TargetPlayer ?? TargetPermanent?.Controller ?? TargetPermanent?.Owner;

    string IReplaceableEvent.Outcome =>
        Amount > 0 ? $"{Amount} damage is dealt to {TargetName}" : $"no damage is dealt to {TargetName}";

    string IReplaceableEvent.CancelledOutcome => $"no damage is dealt to {TargetName}";

    int IReplaceableEvent.Preference => -Amount;

    private string? TargetName => TargetPlayer?.Name ?? TargetPermanent?.Name;

    /// <summary>
    /// True when the intent was raised by combat damage assignment
    /// (CR 510.1). Combat damage is stamped <c>true</c> by
    /// <see cref="Majik.Core.Combat.CombatFlow"/>; non-combat sources
    /// (spells, activated/triggered abilities, ping effects) leave this
    /// at its default <c>false</c>.
    /// </summary>
    public bool IsCombatDamage { get; init; }

    /// <summary>CR 615.12 — "this damage can't be prevented", carried by the
    /// damage itself (as opposed to a turn-wide or static effect registered on
    /// the bus). Prevention effects are skipped for it.</summary>
    public bool CantBePrevented { get; init; }

    /// <summary>#3991 — what the rules read from the source (lifelink,
    /// deathtouch, wither, infect, its controller), captured by
    /// <see cref="DamageFunnel"/> when the damage is dealt. Null on an intent
    /// built outside the funnel.</summary>
    public DamageSourceInfo? SourceInfo { get; init; }
}
