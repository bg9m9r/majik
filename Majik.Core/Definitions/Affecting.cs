using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>The legality of an object an until-end-of-turn effect is registered on.</summary>
internal static class Affecting
{
    /// <summary>The creature <paramref name="affected"/> is as the effect resolves, or null:
    /// a battlefield permanent that is a creature by its current types (CR 613.4c: a land
    /// animated into a creature is one) with a continuous-effects service to register on.
    /// An illegal object is not affected (CR 608.2b).</summary>
    public static Permanent? Creature(object affected) =>
        affected is Permanent { Zone: ZoneType.Battlefield, ActiveEffects: not null } permanent
        && permanent.IsEffectivelyCreature()
            ? permanent
            : null;
}
