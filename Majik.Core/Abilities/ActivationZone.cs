using Majik.Core.Costs;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 113.6 / 602.1 — the zone an activated ability can be activated from.
/// An object's abilities function only on the battlefield unless the ability
/// itself says otherwise; for an activated ability the cost says so: "Discard
/// this card" (cycling, typecycling, channel, Faerie Macabre; CR 702.29a,
/// 207.2c) works from its owner's hand, and "Exile this card from your
/// graveyard" works from its owner's graveyard. The costs themselves can only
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
            if (cost is DiscardSelfCost) return ZoneType.Hand;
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
}
