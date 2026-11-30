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
/// say so declares its zone (<see cref="ActivatedAbility.ActivatesFrom"/>:
/// unearth, CR 702.84a). The costs themselves can only
/// be paid from that zone; this names the zone so the priority offer and the
/// command translation look in the right place.
/// </summary>
public static class ActivationZone
{
    /// <summary>The zone <paramref name="ability"/> is activated from.</summary>
    public static ZoneType Of(IActivatedAbility ability)
    {
        ArgumentNullException.ThrowIfNull(ability);
        if (ability is ActivatedAbility { ActivatesFrom: { } declared }) return declared;
        foreach (var cost in ability.Costs)
        {
            if (cost is DiscardSelfCost) return ZoneType.Hand;
            if (cost is ExileSelfFromGraveyardCost) return ZoneType.Graveyard;
        }
        return ZoneType.Battlefield;
    }

    /// <summary>True when <paramref name="ability"/> is activated from the hand or a graveyard.</summary>
    public static bool IsOffBattlefield(IActivatedAbility ability) => Of(ability) != ZoneType.Battlefield;
}
