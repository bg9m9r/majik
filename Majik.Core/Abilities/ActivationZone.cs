using Majik.Core.Costs;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 113.6 / 602.1 — the zone an activated ability can be activated from.
/// An object's abilities function only on the battlefield unless the ability
/// itself says otherwise; for an activated ability the cost says so: "Discard
/// this card" (cycling, typecycling, channel, Faerie Macabre; CR 702.29a,
/// 207.2c) works from its owner's hand, and "Exile this card from your
/// graveyard" works from its owner's graveyard; an ability whose cost does not
/// say so declares its zone (<see cref="ActivatedAbility.ActivatedFrom"/>:
/// unearth, Squee's reanimation). The costs themselves can only
/// be paid from that zone; this names the zone so the priority offer and the
/// command translation look in the right place.
/// </summary>
public static class ActivationZone
{
    /// <summary>The zone <paramref name="ability"/> is activated from.</summary>
    public static ZoneType Of(IActivatedAbility ability)
    {
        ArgumentNullException.ThrowIfNull(ability);
        if (ability is ActivatedAbility { ActivatedFrom: { } printed }) return printed;
        foreach (var cost in ability.Costs)
        {
            if (cost is DiscardSelfCost or RevealSelfFromHandCost) return ZoneType.Hand;
            if (cost is ExileSelfFromGraveyardCost) return ZoneType.Graveyard;
        }
        return ZoneType.Battlefield;
    }

    /// <summary>CR 113.6 — whether <paramref name="ability"/> can be activated
    /// while its card is in <paramref name="zone"/>: the zone it is activated
    /// from, or the second one an ability names (commander ninjutsu: the hand
    /// and the command zone, CR 702.49d).</summary>
    public static bool WorksFrom(IActivatedAbility ability, ZoneType zone) =>
        Of(ability) == zone || (ability is ActivatedAbility { AlsoActivatedFrom: { } also } && also == zone);

    /// <summary>True when <paramref name="ability"/> is activated from the hand or a graveyard.</summary>
    public static bool IsOffBattlefield(IActivatedAbility ability) => Of(ability) != ZoneType.Battlefield;

    /// <summary>
    /// CR 113.6 / 602.2 — why <paramref name="player"/> cannot activate
    /// <paramref name="ability"/> where its card is now; null when the zone
    /// allows it. The one rule the priority offer, the bot's list and the
    /// dispatch of an activation read (through <c>ActionValidator</c>):
    /// <list type="bullet">
    /// <item>an ability that works from the hand, a graveyard or the command
    /// zone (cycling, unearth, ninjutsu) is activated only while its card is
    /// in that zone, by the card's owner (a card there has no controller,
    /// CR 108.4), and only if the engine plays the card at all (#4156: a
    /// refused card is not played by its own ability either);</item>
    /// <item>any other ability is not activated while its card is in a hand,
    /// a graveyard, a library or exile (CR 113.6: it works on the battlefield).</item>
    /// </list>
    /// An ability whose source is no card (an emblem's) is not judged here.
    /// </summary>
    public static string? WhyNotFromItsZone(IActivatedAbility ability, Majik.Core.Players.Player? player)
    {
        ArgumentNullException.ThrowIfNull(ability);
        if (ability.Source is not Majik.Core.Cards.ICard card) return null;
        if (!IsOffBattlefield(ability))
        {
            return card.Zone is ZoneType.Hand or ZoneType.Graveyard or ZoneType.Library or ZoneType.Exile
                ? $"{card.Name}'s ability works only on the battlefield (CR 113.6)"
                : null;
        }
        if (!WorksFrom(ability, card.Zone))
            return $"{card.Name}'s ability works only from the {Of(ability).ToString().ToLowerInvariant()} (CR 113.6)";
        if (player is not null && card.Owner is { } owner && !ReferenceEquals(owner, player))
            return $"Only {card.Name}'s owner can activate its ability there (CR 602.2)";
        return Majik.Core.CardData.CardImplementation.IsPlayable(card, out var notPlayable)
            ? null
            : notPlayable ?? $"{card.Name} is not playable";
    }
}
