using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Nethergoyf (Modern Horizons 3, {B}).
///
/// Creature — Lhurgoyf. Oracle text:
///   "Nethergoyf's power is equal to the number of card types among cards
///    in your graveyard and its toughness is equal to that number plus 1.
///    Escape—{2}{B}, Exile any number of other cards from your graveyard
///    with four or more card types among them. (You may cast this card
///    from your graveyard for its escape cost.)"
///
/// ## Implementation
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// Shape closely mirrors <see cref="TarmogoyfFactory"/> — the only
/// behavioural delta is the graveyard source closure, which is bound to
/// the live <see cref="Card.Controller"/> at evaluate time (CR 614.6 —
/// controller is assessed on the current battlefield state on every
/// Compute, so a control-change re-points the scan automatically).
///
/// Printed P/T is 0/1 (CR 208.2c — when a CDA defines a value, the
/// printed value is treated as that value; we keep <c>BasePower=0,
/// BaseToughness=1</c> as harmless seed values, since Layer 7a will
/// overwrite them on every
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/>).
///
/// ## Escape (CR 702.138) — wired via <see cref="EscapeAlternativeCost"/>
///
/// Cast-from-graveyard alt cost with the printed mana payment
/// <c>{2}{B}</c>. The printed exile rider is "exile any number of other
/// cards from your graveyard with four or more card types <em>among
/// them</em>" — a card-type-collective predicate distinct from the
/// fixed-N riders that <see cref="EscapeAlternativeCost"/> currently
/// supports. v1 ships a fixed exile count of 4 (the minimum legal pick
/// that the four-or-more-types rider can satisfy when the graveyard
/// happens to hold four monotype cards). The richer
/// "any-number-with-N-types-among-them" predicate is deferred — see gaps
/// below; same posture as Cabal Therapy's flashback-sacrifice rider
/// being shipped paired-and-noted.
///
/// ## Deferred (v1 gaps)
///
/// - <b>Escape exile rider's "any-number with 4+ types among them"
///   predicate</b>: the v1 fixed-4 exile count is observationally close
///   (four monotype cards in the graveyard satisfy the rider), but the
///   "any-number" surface needs an agent-pick over graveyard subsets
///   that collectively reach the 4-type threshold. Blocked on the same
///   agent-driven exile-subset prompt that Cabal Therapy / Tasigur's
///   "any number" graveyard surfaces need.
/// </summary>
[CardName("Nethergoyf")]
public static class NethergoyfFactory
{
    public const string CardName = "Nethergoyf";
    public const string Cost = "{B}";

    /// <summary>CR 702.138 — printed Escape mana cost: {2}{B}.</summary>
    public const string EscapeManaCost = "{2}{B}";

    /// <summary>
    /// CR 702.138a — v1 fixed exile count for Nethergoyf's escape rider.
    /// The printed text is "exile any number of other cards from your
    /// graveyard with four or more card types <em>among them</em>"; v1
    /// ships a fixed N=4 stub (see class xmldoc for the deferred
    /// any-number / type-collective predicate gap).
    /// </summary>
    public const int EscapeExileCount = 4;

    /// <summary>
    /// CR 702.138 — Nethergoyf's printed Escape alt-cost ({2}{B},
    /// exile four OTHER graveyard cards in v1; see class xmldoc for the
    /// any-number / 4-types-among-them deferred surface).
    /// </summary>
    public static EscapeAlternativeCost BuildAlternativeCost() =>
        new(ManaCost.Parse(EscapeManaCost), EscapeExileCount);

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T = 0/1 (the CDA will overwrite when active).
        var card = new Creature(
            CardName,
            Cost,
            power: 0,
            toughness: 1,
            subtypes: new[] { CardSubtype.Lhurgoyf });
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => TarmogoyfFactory.CountDistinctCardTypes(ctx.YourGraveyard),
            Toughness: ctx => TarmogoyfFactory.CountDistinctCardTypes(ctx.YourGraveyard) + 1));

        return card;
    }

    /// <summary>
    /// Sample Nethergoyf's CDA against a specific controller's graveyard.
    /// Pure helper exposed for tests; mirrors the closure baked into the
    /// live <see cref="CharacteristicPowerToughness"/>. Reuses
    /// <see cref="TarmogoyfFactory.CountDistinctCardTypes"/> for the
    /// distinct-type set arithmetic.
    /// </summary>
    public static int CountDistinctCardTypesInControllerGraveyard(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return TarmogoyfFactory.CountDistinctCardTypes(
            controller.Zones.Graveyard.GetCards());
    }

}
