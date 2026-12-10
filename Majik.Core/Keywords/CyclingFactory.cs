using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Keywords;

/// <summary>
/// Primitive shared builder for the Cycling keyword (CR 702.32).
///
/// <para>
/// CR 702.32a — "Cycling is an activated ability that functions only
/// while the card with cycling is in a player's hand. '[Cost], Discard
/// this card: Draw a card' is the activated ability." This factory
/// attaches that activated ability to a card shape using the canonical
/// activated-from-hand surface every modern factory uses (Channel lands,
/// Faerie Macabre, Street Wraith): an <see cref="ActivatedAbility"/> with
/// cost stack <c>[cycleCost, DiscardSelfCost(card)]</c> + resolve body
/// <see cref="Fx.DrawCards"/>(1). The <see cref="DiscardSelfCost"/> hand-
/// zone gate (CR 702.32a) is the activated-from-hand surface — no
/// separate <c>ActiveZones</c> flag needed on
/// <see cref="ActivatedAbility"/>.
/// </para>
///
/// <para>
/// CR 702.29c — "When you cycle" means "when you discard this card to pay a
/// cycling cost", so the ability's <see cref="DiscardSelfCost"/> is marked as
/// a cycling discard: paying it publishes <see cref="CardCycledEvent"/> (on
/// the game bus, or the bus passed here) as the ability is activated. Those
/// triggers (Nimble Obstructionist, Curator of Mysteries) go on the stack
/// above the cycling ability and fire even if it is countered. The paired
/// <see cref="DiscardedEvent"/> carries <see cref="DiscardedEvent.ForCycling"/>
/// so a "cycle or discard" ability counts the act once (CR 702.29d).
/// </para>
///
/// <para>
/// Cost is <see cref="ICost"/>, not <see cref="Majik.Core.ValueObjects.ManaCost"/>.
/// Most printed cycling is mana (<see cref="ManaCostCost"/>) but
/// alt-cost cycling (Street Wraith — <see cref="PayLifeCost"/>(2),
/// typecycling, etc.) is common enough that taking an <see cref="ICost"/>
/// here means every cycling shape routes through this single builder.
/// </para>
///
/// <para>
/// This primitive co-exists with the legacy
/// <see cref="CyclingAbility"/> stack-bypass MVP. New factories should
/// route through this builder; the MVP stays for its existing tests
/// until a follow-up sweep removes it.
/// </para>
/// </summary>
public static class CyclingFactory
{
    /// <summary>
    /// Attach the Cycling activated ability + the
    /// <see cref="KeywordAbility"/> marker to <paramref name="source"/>.
    ///
    /// <para>
    /// The activated ability resolves to a single card draw for the
    /// card's owner (CR 108.4 — a card in a hand has no controller
    /// distinct from its owner; the controller of the activated ability
    /// is the player who activated it, which is the hand's owner).
    /// </para>
    ///
    /// <para>
    /// <paramref name="eventBus"/>, when supplied, is where the cycling cost
    /// publishes <see cref="CardCycledEvent"/> if it is paid without a bus;
    /// otherwise the owner's game bus (<see cref="EventBusRegistry"/>) is used.
    /// </para>
    /// </summary>
    /// <param name="source">The card the cycling ability lives on. Must
    /// have its <see cref="ICard.Owner"/> already wired — the resolve
    /// body reads <c>source.Owner</c> as the draw target.</param>
    /// <param name="cycleCost">The "[Cost]" half of "[Cost], Discard
    /// this card: Draw a card." Typically a
    /// <see cref="ManaCostCost"/> ({1}, {G}, etc.) but
    /// <see cref="PayLifeCost"/>, sacrifice-rider, etc. are all
    /// supported. Must NOT include the discard-self half — that's
    /// appended automatically.</param>
    /// <param name="eventBus">Optional bus for <see cref="CardCycledEvent"/>
    /// when the cost is paid without one; null means the owner's game bus.</param>
    /// <returns>The attached <see cref="ActivatedAbility"/>, for callers
    /// that need to wire test assertions or stamp additional metadata.
    /// The ability has already been added to <paramref name="source"/>
    /// via <see cref="Card.AddAbility"/>.</returns>
    public static ActivatedAbility Build(
        ICard source,
        ICost cycleCost,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cycleCost);
        if (source.Owner is null)
        {
            throw new ArgumentException(
                "CyclingFactory.Build: card.Owner must be set before attaching the cycling ability — the resolve body draws for the owner.",
                nameof(source));
        }

        // CR 702.32a — Cycling is a *keyword* activated ability. The
        // KeywordAbility marker exposes "Cycling" so any consumer that
        // keys on keyword presence (oracle audit, future static effects
        // that grant or remove cycling, bot decision layer) can see it
        // without scanning the activated-ability cost stack.
        source.AddAbility(new KeywordAbility("Cycling", source, source.Owner));
        return AddAbility(source, cycleCost, label: null, eventBus);
    }

    /// <summary>
    /// The cycling ability alone, with no keyword marker: what
    /// <c>KeywordBinder</c> gives every card that prints "Cycling [cost]"
    /// (<see cref="ZoneKeywords"/>; it has already added the printed
    /// keyword's marker), and what <see cref="Build"/> adds after its marker.
    /// <paramref name="label"/> is the keyword as printed ("Cycling {2}").
    /// </summary>
    public static ActivatedAbility AddAbility(
        ICard source,
        ICost cycleCost,
        string? label = null,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cycleCost);
        var owner = source.Owner
            ?? throw new ArgumentException("A cycling ability draws for the card's owner: set the owner first.", nameof(source));

        // CR 702.32a — "[Cost], Discard this card: Draw a card."
        // Cost stack: caller-supplied cycle cost + DiscardSelfCost.
        // The DiscardSelfCost provides the activated-from-hand zone gate
        // (CR 702.32a — activates only while the card is in its owner's
        // hand); DiscardSelfCost.CanPay returns false when the card is
        // anywhere else, so activation fails before the ability hits
        // the stack.
        var drawEffect = Effect.WithContext(
            $"{source.Name}: cycling — draw a card",
            rc =>
            {
                Fx.DrawCards(rc.YouOf(owner), 1);
            });

        var ability = new ActivatedAbility(
            source: source,
            controller: owner,
            costs: new ICost[]
            {
                cycleCost,
                // CR 702.29c — paying this discard is cycling the card:
                // it publishes CardCycledEvent on the game bus (or the
                // bus supplied here), so "when you cycle" triggers fire on
                // activation, in a real game as well as in a wired test.
                new DiscardSelfCost(source, cycling: true, cyclingBus: eventBus),
            },
            effects: new IEffect[] { drawEffect })
        {
            Label = label,
            KeywordName = ZoneKeywords.Cycling,
        };

        source.AddAbility(ability);
        return ability;
    }
}
