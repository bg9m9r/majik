using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// The printed optional costs a card in hand can be cast with (CR 601.2b:
/// the player announces them as the spell is cast), built from the costs
/// read off the card's oracle text (<see cref="Card.PrintedKickerCost"/>,
/// <see cref="Card.PrintedEvoke"/>). Shared by the priority prompt's cast
/// options and the bot, so both offer the same ways to cast.
/// </summary>
public static class PrintedCastCosts
{
    /// <summary>
    /// CR 702.33a — the kicker of <paramref name="card"/>, paid with the
    /// spell's mana cost, or null when it has no (plain mana) kicker.
    /// </summary>
    public static KickerAdditionalCost? Kicker(ICard card) =>
        card is Card { PrintedKickerCost: { } kicker }
            ? new KickerAdditionalCost(card, kicker, paidWithManaCost: true)
            : null;

    /// <summary>
    /// CR 702.74a — the evoke costs <paramref name="caster"/> could cast
    /// <paramref name="card"/> for from hand: one for a mana evoke, and one per
    /// other card of the named colour in hand for an evoke that exiles a card.
    /// </summary>
    public static IEnumerable<EvokeAlternativeCost> Evokes(ICard card, Player caster)
    {
        if (card is not Card { PrintedEvoke: { } evoke }) yield break;
        if (evoke.PitchColor is not { } color)
        {
            yield return new EvokeAlternativeCost(evoke.ManaCost);
            yield break;
        }
        foreach (var other in caster.Zones.Hand.GetCards())
        {
            if (ReferenceEquals(other, card) || other.Zone != ZoneType.Hand) continue;
            if (!CardColors.GetColors(other).Contains(color)) continue;
            yield return new EvokeAlternativeCost(evoke.ManaCost, color, other);
        }
    }
}
