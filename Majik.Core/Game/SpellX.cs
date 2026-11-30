using Majik.Core.ValueObjects;

namespace Majik.Core.Game;

/// <summary>
/// CR 107.3 / 601.2b / 601.2f — the one rule for a spell's X, used by every
/// way of casting (the dispatcher, the cast flow, the legacy facade loop).
/// <list type="bullet">
///   <item>The caster announces X when the cost being paid (the mana cost, or
///   the alternative cost when one is used) has an {X} symbol, whatever kind
///   of spell it is: an instant, a sorcery or a permanent (Walking Ballista,
///   Chalice of the Void). It is read from the cost, not from a card's
///   definition, so a card with no cast-time definition still asks.</item>
///   <item>A definition whose X sizes only a non-mana cost ("pay X life",
///   <see cref="SpellDefinition.XInManaCost"/> false) also asks.</item>
///   <item>A spell whose definition reads X but whose cost being paid has no
///   {X} (a free cast, an alternative cost without X) has X = 0 without a
///   prompt (CR 107.3b), unless that alternative cost declares X itself
///   (<see cref="Majik.Core.Costs.IAlternativeCostWithX"/>).</item>
///   <item>Each {X} symbol is paid with X (<see cref="ManaCost.WithX"/>):
///   {X}{X} with X = 2 is four mana.</item>
/// </list>
/// </summary>
public static class SpellX
{
    /// <summary>
    /// Implemented permanents with {X} in their cost whose X has no effect in
    /// the engine yet: X is asked and paid, and nothing reads it. A bot pays
    /// X = 0 for them. Exact and shrink-only (XCostClassTests).
    /// <list type="bullet">
    ///   <item>Engineered Explosives: sunburst (CR 702.44) counts no colours
    ///   yet, so it enters with no charge counters whatever is paid (#4048).</item>
    /// </list>
    /// </summary>
    public static readonly IReadOnlySet<string> PermanentsWhoseXDoesNothing =
        new HashSet<string>(StringComparer.Ordinal) { "Engineered Explosives" };

    /// <summary>Whether the caster announces X for this cast (CR 601.2b).</summary>
    public static bool IsAnnounced(SpellDefinition? definition, ManaCost costBeingPaid)
    {
        ArgumentNullException.ThrowIfNull(costBeingPaid);
        return costBeingPaid.HasX || definition is { HasVariableX: true, XInManaCost: false };
    }

    /// <summary>The X a cast uses when the caster does not announce one: 0 when
    /// the spell reads X and its printed mana cost has {X} but the cost being
    /// paid does not (a free cast, CR 107.3b); else null (the spell has no X
    /// for this cast: a card whose X comes only from an alternative cost, such
    /// as a madness {X}, cast for its normal cost).</summary>
    public static int? Unannounced(
        SpellDefinition? definition, Majik.Core.Cards.ICard card, Majik.Core.Costs.IAlternativeCost? alternativeCost)
    {
        ArgumentNullException.ThrowIfNull(card);
        // CR 107.3b — an alternative cost that includes X (a Shoal's "exile a
        // card with mana value X") declares X itself.
        if (alternativeCost is Majik.Core.Costs.IAlternativeCostWithX withX) return withX.X;
        return definition is { HasVariableX: true } && ManaCost.Parse(card.ManaCost ?? "").HasX ? 0 : null;
    }
}
