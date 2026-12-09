using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 118.9 — alternative cost. May be paid INSTEAD of the spell's
/// printed mana cost. Each alternative may also impose its own zone
/// restrictions (e.g. Flashback only legal from graveyard) and
/// post-resolution side-effects (Flashback exiles).
/// </summary>
public interface IAlternativeCost
{
    string Description { get; }
    ManaCost AlternativeManaCost { get; }
    bool CanCastFor(ICard card, Player caster);

    /// <summary>
    /// <see cref="CanCastFor"/> apart from where the card is: what a cast an
    /// effect makes while it resolves asks, since the effect chose the card
    /// where it lies (CR 608.2g). A cost that asks nothing of the zone keeps
    /// the default.
    /// </summary>
    bool ConditionsHold(ICard card, Player caster) => CanCastFor(card, caster);
    /// <summary>Called after the spell resolves to apply any side-effect
    /// the alternative cost imposes (e.g. exile the card).</summary>
    void OnResolved(ICard card, Player caster);

    /// <summary>
    /// CR 601.2h — whether the non-mana part of this cost (a card to exile, a
    /// permanent to sacrifice, life or energy) can still be paid as the spell
    /// is cast. Checked before any cost is paid; false makes the cast illegal
    /// and it is reversed (CR 732.1).
    /// </summary>
    bool CanPayAtCast(ICard card, Player caster) => true;

    /// <summary>
    /// CR 601.2h — pay the non-mana part of this cost as the spell is cast,
    /// after its mana. Never deferred to resolution: a spell that is countered
    /// has still paid its costs.
    /// </summary>
    void PayAtCast(ICard card, Player caster) { }

    /// <summary>
    /// Optional override of the spell's post-resolution destination zone.
    /// Used by alt-costs that need the card to land somewhere other than
    /// the printed-type default (CR 608.2: instants/sorceries → graveyard,
    /// permanents → battlefield). Adventure (CR 715.3d) overrides to
    /// <see cref="ZoneType.Exile"/> so a Creature card cast as an Adventure
    /// sorcery does not enter the battlefield as a permanent on resolve.
    /// Null = follow the printed-type default (the historical behaviour;
    /// every pre-existing alt-cost type still returns null).
    /// </summary>
    ZoneType? PostResolutionZone => null;
}

/// <summary>
/// CR 702.66a / 702.51a / 702.127a — delve, convoke and improvise as an
/// alternative-cost shim: they do not change the spell's total cost; each
/// exiled card or tapped permanent pays part of it once the total (with its
/// increases, reductions and minimums, CR 601.2f) is locked in.
/// <see cref="CostReduction.TotalCost"/> computes the total from
/// <see cref="PrintedCost"/> and then applies <see cref="PayPartOf"/>.
/// </summary>
public interface IPaysPartOfTotalCost : IAlternativeCost
{
    /// <summary>The spell's printed mana cost, the base of the total.</summary>
    ManaCost PrintedCost { get; }

    /// <summary>The mana left to pay once this pays its part of <paramref name="total"/>.</summary>
    ManaCost PayPartOf(ManaCost total);
}

/// <summary>
/// CR 107.3b — an alternative cost that includes X without an {X} mana
/// symbol (the Shoals: "exile a card with mana value X from your hand rather
/// than pay this spell's mana cost"). Casting for it, X is the value the
/// cost declares, not 0; <see cref="Majik.Core.Game.SpellX"/> reads it.
/// </summary>
public interface IAlternativeCostWithX : IAlternativeCost
{
    /// <summary>The value of X this cost declares.</summary>
    int X { get; }
}
