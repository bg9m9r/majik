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
    /// CR 702.118a — the spectacle cost of <paramref name="card"/> for
    /// <paramref name="caster"/>, or null when the card has none. It may be
    /// paid only if an opponent lost life this turn: the cost's
    /// <see cref="SpectacleAlternativeCost.CanCastFor"/> reads each opponent's
    /// <see cref="Player.LifeLostThisTurn"/>, the one record of life lost this
    /// turn that every "lost life this turn" check reads.
    /// </summary>
    public static SpectacleAlternativeCost? Spectacle(ICard card, Player caster, IReadOnlyList<Player> allPlayers) =>
        SpectacleCost(card) is { } cost
            ? new SpectacleAlternativeCost(cost, allPlayers.Where(p => !ReferenceEquals(p, caster)).ToList())
            : null;

    /// <summary>CR 702.118a — the printed spectacle cost the cast options
    /// offer, or null. The one read of it (#3963: the keyword table reads
    /// this too).</summary>
    public static ValueObjects.ManaCost? SpectacleCost(ICard card) =>
        card is Card { PrintedSpectacleCost: { } cost } ? cost : null;

    /// <summary>
    /// CR 118.9 — the printed "You may [cost] rather than pay this spell's
    /// mana cost" of <paramref name="card"/>, as a cost for one cast with
    /// nothing chosen yet, or null when the card prints none. The one read of
    /// it: the cast options and the bot both offer this.
    /// </summary>
    public static PrintedAlternativeCost? Alternative(ICard card) =>
        card is Card { PrintedAlternativeCost: { } spec } ? PrintedAlternativeCost.For(spec) : null;

    /// <summary>
    /// CR 702.138a — the escape costs <paramref name="card"/> could be cast
    /// for from its owner's graveyard: its printed one, and one an effect
    /// gives it there (Underworld Breach). Each exiles other cards of that
    /// graveyard, which the player chooses as the spell is cast.
    /// </summary>
    public static IEnumerable<(bool Granted, EscapeAlternativeCost Cost)> Escapes(ICard card)
    {
        if (card is not Card concrete) yield break;
        if (concrete.PrintedEscape is { } printed)
            yield return (false, new EscapeAlternativeCost(printed.ManaCost, printed.ExileCount, card));
        if (concrete.RuntimeEscapeCost is { } cost && concrete.RuntimeEscapeExileCount is { } count and > 0)
            yield return (true, new EscapeAlternativeCost(cost, count, card));
    }

    /// <summary>CR 702.62a — the printed suspend the cast options offer from
    /// hand, or null.</summary>
    public static SuspendAlternativeCost? Suspend(ICard card) =>
        card is Card { PrintedSuspend: { } suspend } ? suspend : null;

    /// <summary>CR 702.34a — the printed flashback the cast options offer
    /// from the graveyard, or null (a flashback whose cost has a part the
    /// engine cannot charge is never offered).</summary>
    public static CardData.FlashbackDescriptor? Flashback(ICard card) =>
        card is Card { PrintedFlashback: { UnsupportedCost: null } printed } ? printed : null;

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
