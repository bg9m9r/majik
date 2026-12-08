using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 615 — Fog-style damage prevention. Cancels every
/// <see cref="DamageIntent"/> whose source is a creature (combat damage)
/// for the remainder of the turn.
///
/// Backs <c>FogTemplate</c> ("Prevent all combat damage that would be
/// dealt this turn") and similar single-clause prevention spells.
/// Auto-drops on cleanup via <see cref="IEndOfTurnExpirable"/>.
///
/// Non-combat damage (Lightning Bolt, Shock) is NOT prevented — those
/// spells today bypass <see cref="ReplacementBus"/> entirely. When direct-
/// damage spells start routing through the bus the source-is-Creature
/// gate here will keep Fog combat-only without further change.
/// </summary>
public sealed class PreventAllCombatDamageShield
    : IDamagePrevention, IEndOfTurnExpirable
{
    public bool OneShot => false;
    public object? Tag => this;  // unique per shield instance; fires once per intent
    public bool ExpiresAtEndOfTurn => true;

    public bool Applies(DamageIntent intent, IReadOnlyList<object> history) =>
        // CR 510.2 / 615.1 — combat damage only (stamped by CombatFlow), from a
        // creature card or an attacking land animated into one (#4352). Damage
        // a creature deals by an ability or a fight is not combat damage.
        intent.IsCombatDamage && intent.Amount > 0;

    public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) =>
        // Returning null cancels the intent entirely — no damage applied,
        // no lifelink, no deathtouch flag (CR 615.6).
        null;
}
