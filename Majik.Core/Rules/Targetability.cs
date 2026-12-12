using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Rules;

/// <summary>
/// #5299 — THE targetability predicate: can a spell or ability controlled by
/// a player, from a source, target this object or player? Every question of
/// "can this be targeted" asks here: the candidates a prompt offers, the dry
/// run, the cast-time gate and the CR 608.2b resolution recheck (all through
/// <see cref="Majik.Core.Targeting.TargetEvaluator"/> and
/// <see cref="Majik.Core.Targeting.TargetCandidateService.IsTargetableBy"/>).
/// <c>TargetabilityGuardTests</c> fails on a second check.
/// <list type="bullet">
///   <item>CR 702.18a — shroud: a permanent or player with shroud can't be
///   the target of spells or abilities, its controller's included.</item>
///   <item>CR 702.11b, 702.11c — hexproof: a permanent or player with
///   hexproof can't be the target of spells or abilities its controller's
///   opponents control (for a permanent, its controller now: a stolen
///   permanent's new controller can target it).</item>
///   <item>CR 702.11d — "hexproof from [quality]": can't be the target of
///   [quality] spells or of abilities from [quality] sources that opponents
///   control. The quality is a <see cref="ProtectionQuality"/>, so hexproof
///   from and protection share one vocabulary (colour, "monocolored",
///   "multicolored", "each color", a card type, abilities).</item>
///   <item>CR 702.16b — protection: <see cref="Protection.IsProtectedFrom"/>.</item>
/// </list>
/// <para>Any permanent, whatever its types, is read through its layered
/// characteristics (CR 613): a keyword granted to a planeswalker, an artifact,
/// an enchantment or a land counts as one granted to a creature. These are
/// static abilities of permanents and players (CR 113.6): a card in a
/// graveyard, a spell or an ability on the stack has none of them in force, so
/// it is always targetable here; whether it is still where its target
/// requirement needs it is the requirement's business (CR 115.1, 400.7).</para>
/// </summary>
public static class Targetability
{
    private const string Shroud = "Shroud";
    private const string Hexproof = "Hexproof";
    private const string HexproofFromPrefix = "Hexproof from ";

    /// <summary>Why a target can't be chosen: the rule and a short reason.</summary>
    public sealed record Refusal(string Rule, string Reason);

    /// <summary>
    /// True when a spell or ability controlled by <paramref name="controller"/>,
    /// from <paramref name="source"/> (the spell's card, the ability, or the
    /// object the ability comes from; null when unknown), can target
    /// <paramref name="target"/> now.
    /// </summary>
    public static bool CanTarget(object target, Player controller, object? source) =>
        RefusalOf(target, controller, source) is null;

    /// <summary>
    /// The reason <paramref name="target"/> can't be targeted by a spell or
    /// ability <paramref name="controller"/> controls from
    /// <paramref name="source"/>; null when it can.
    /// </summary>
    public static Refusal? RefusalOf(object target, Player controller, object? source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(controller);
        var knownSource = source ?? Protection.UnknownSource;
        switch (target)
        {
            case Player player:
            {
                // A game context can still list a seat that has left (CR 800.4a, 608.2b).
                if (player.HasLost)
                    return new Refusal("800.4a", $"{player.Name} has left the game");
                // CR 702.18a — no exception for the player's own spells.
                if (PlayerStaticAbilities.HasShroud(player))
                    return new Refusal("702.18a", $"{player.Name} has shroud");
                var opponent = !ReferenceEquals(player, controller);
                if (opponent && PlayerStaticAbilities.HasHexproof(player))
                    return new Refusal("702.11c", $"{player.Name} has hexproof");
                if (opponent && PlayerStaticAbilities.HexproofFromQualities(player).Any(q => q.Matches(knownSource)))
                    return new Refusal("702.11d", $"{player.Name} has hexproof from a quality of the source");
                if (Protection.IsProtectedFrom(player, knownSource))
                    return new Refusal("702.16b", $"{player.Name} has protection from the source");
                return null;
            }
            case Permanent { Zone: ZoneType.Battlefield } permanent:
            {
                var keywords = KeywordsOf(permanent);
                if (keywords.Contains(Shroud))
                    return new Refusal("702.18a", $"{permanent.Name} has shroud");
                var opponent = !ReferenceEquals(permanent.Controller, controller);
                if (opponent && keywords.Contains(Hexproof))
                    return new Refusal("702.11b", $"{permanent.Name} has hexproof");
                if (opponent && HexproofFrom(keywords).Any(q => q.Matches(knownSource)))
                    return new Refusal("702.11d", $"{permanent.Name} has hexproof from a quality of the source");
                if (Protection.IsProtectedFrom(permanent, knownSource))
                    return new Refusal("702.16b", $"{permanent.Name} has protection from the source");
                return null;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// CR 702.11d — the qualities of every "hexproof from" keyword in
    /// <paramref name="keywords"/>: "Hexproof from blue", "Hexproof from
    /// monocolored", "Hexproof from blue and from black", "Hexproof from
    /// artifacts, creatures, and enchantments". A quality the vocabulary does
    /// not read is <see cref="ProtectionQuality.Unknown"/> and matches nothing.
    /// </summary>
    public static IEnumerable<ProtectionQuality> HexproofFrom(IEnumerable<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        foreach (var keyword in keywords)
        {
            if (!keyword.StartsWith(HexproofFromPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var quality in ProtectionQuality.Parse(keyword[Hexproof.Length..].Trim()))
                yield return quality;
        }
    }

    /// <summary>CR 613 — the permanent's keywords after the layers; its printed
    /// ones when it has no layer service (a shape-only object).</summary>
    private static IReadOnlySet<string> KeywordsOf(Permanent permanent)
    {
        if (permanent.ActiveEffects is { } fx) return fx.Compute(permanent).Keywords;
        return permanent.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
