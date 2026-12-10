using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>The legality of an object an until-end-of-turn effect is registered on.</summary>
internal static class Affecting
{
    /// <summary>The permanent <paramref name="affected"/> is as the effect resolves, or null: a
    /// battlefield permanent with a continuous-effects service to register on. When
    /// <paramref name="who"/> picks it as a creature it must still be one by its current types
    /// (CR 613.4c: a land animated into a creature is one); an illegal object is not affected
    /// (CR 608.2b). An object the words name is affected whatever its types (CR 611.2c).</summary>
    public static Permanent? Permanent(object affected, Affected who) =>
        affected is Permanent { Zone: ZoneType.Battlefield, ActiveEffects: not null } permanent
        && (!who.OnlyWhileACreature || permanent.IsEffectivelyCreature())
            ? permanent
            : null;
}
