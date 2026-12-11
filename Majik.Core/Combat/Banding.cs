using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Players.Agents;

namespace Majik.Core.Combat;

/// <summary>CR 702.22 — declaring bands and who divides the damage dealt to creatures with banding.</summary>
public static class Banding
{
    private const string Named = "creatures named ";

    public static bool HasBanding(Permanent creature) => CombatAbilities.HasKeyword(creature, BandingKeywords.Ordinary);

    public static IReadOnlyList<string> Qualities(Permanent creature) =>
        (creature.ActiveEffects?.Compute(creature).Keywords
            ?? creature.Abilities.OfType<KeywordAbility>().Select(a => a.Keyword))
        .Where(BandingKeywords.IsQualified).Select(keyword => keyword[BandingKeywords.QualifiedPrefix.Length..]).ToArray();

    internal static bool Legal(IGrouping<int?, AttackerDeclaration> band)
    {
        var first = band.First();
        if (band.Any(a => !ReferenceEquals(a.DefendingPlayerOrPlaneswalker, first.DefendingPlayerOrPlaneswalker)))
            return false;

        var creatures = band.Select(a => a.Attacker).ToArray();
        var ordinary = creatures.Count(HasBanding);
        return ordinary > 0 && ordinary >= creatures.Length - 1
            || creatures.Any(bearer => Qualities(bearer).Any(quality => creatures.All(c => Matches(c, quality))));
    }

    // CR 702.22j-k — an ordinary banding creature works on its own. A qualified
    // one must itself match and have another matching creature on the same side
    // of this block. A declared attacking band's continued existence is separate.
    internal static bool AssignsIncomingDamage(IReadOnlyList<Permanent> recipients) =>
        recipients.Any(HasBanding) || recipients.Count > 1 && recipients.Any(bearer =>
            Qualities(bearer).Any(quality => Matches(bearer, quality)
                && recipients.Any(other => !ReferenceEquals(other, bearer) && Matches(other, quality))));

    private static bool Matches(Permanent creature, string quality)
    {
        if (quality.Equals("legendary creatures", StringComparison.OrdinalIgnoreCase))
            return creature.HasEffectiveSupertype(CardSupertype.Legendary);
        if (quality.StartsWith(Named, StringComparison.OrdinalIgnoreCase))
            return CardNames.Has(creature, quality[Named.Length..]);
        return false;
    }
}
