using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.44 — Sunburst:
///
///   "If this object is entering as a creature, ignoring any type-changing
///    effects that would affect it, it enters with a +1/+1 counter on it
///    for each color of mana spent to cast it. Otherwise, it enters with
///    a charge counter on it for each color of mana spent to cast it."
///
/// <para>#4050 — "enters with" counters are a replacement (CR 122.6, 614.1c),
/// never an enters trigger: the permanent enters with them and no player gets
/// priority while it has none. <see cref="Replacement"/> builds it;
/// <see cref="Majik.Core.CardData.EntersWithCountersBinder"/> registers it on
/// the game's replacement bus for every card that prints Sunburst. The count is
/// the number of distinct colours in <see cref="Card.PendingCastColors"/> and
/// applies only to the spell entering from the stack as it resolves; any other
/// entry (blink, reanimation, a copy) has none (CR 702.44b).</para>
/// </summary>
public static class SunburstFactory
{
    /// <summary>
    /// Attach the "Sunburst" keyword marker (value only) and return the
    /// enters-with-counters replacement, which the caller registers on a bus.
    /// The game's card builder registers it from the oracle text
    /// (<see cref="Majik.Core.CardData.EntersWithCountersBinder"/>), so a
    /// factory needs only the marker.
    /// </summary>
    public static EntersWithCountersReplacement Build(Permanent source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var owner = source.Owner
            ?? throw new InvalidOperationException("Sunburst source must have an owner.");
        var controller = source.Controller ?? owner;

        source.AddAbility(new KeywordAbility("Sunburst", source, controller));
        return Replacement(source);
    }

    /// <summary>
    /// CR 702.44a — the replacement: one counter per colour of mana spent to cast
    /// it, +1/+1 if it enters as a creature and charge otherwise; none unless it
    /// enters from the stack (CR 702.44b).
    /// </summary>
    public static EntersWithCountersReplacement Replacement(ICard source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new EntersWithCountersReplacement(
            source,
            _ => CurrentTypes.HasType(source, CardType.Creature) ? CounterType.PlusOnePlusOne : CounterType.Charge,
            intent => intent.FromZone == ZoneType.Stack ? (source as Card)?.PendingCastColors?.Distinct().Count() ?? 0 : 0);
    }
}
