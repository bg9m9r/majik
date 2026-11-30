using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;

namespace Majik.Core.Rules;

/// <summary>
/// CR 115 — targeting legality checks: hexproof (CR 702.11 — can't be
/// targeted by opponents) and shroud (CR 702.18 — can't be targeted by
/// anyone). Protection (CR 702.16b) is read only by
/// <see cref="Protection.IsProtectedFrom"/>, through
/// <see cref="Majik.Core.Targeting.TargetCandidateService.IsTargetableBy"/> (#3892).
/// </summary>
public static class TargetLegality
{
    /// <summary>
    /// True if <paramref name="target"/> can be the target of a spell/ability
    /// controlled by <paramref name="caster"/>.
    /// </summary>
    public static bool CanBeTargetedBy(Creature target, Player caster)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        if (caster == null) throw new ArgumentNullException(nameof(caster));

        if (Has(target, "Shroud")) return false;
        if (Has(target, "Hexproof") && !ReferenceEquals(target.Controller, caster))
            return false;
        return true;
    }

    private static bool Has(Creature c, string kw) =>
        c.Abilities.OfType<KeywordAbility>().Any(k =>
            string.Equals(k.Keyword, kw, StringComparison.OrdinalIgnoreCase))
        || (c.ActiveEffects?.Compute(c).Keywords.Contains(kw) ?? false);
}
