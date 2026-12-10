using Majik.Core.Players;

namespace Majik.Core.Targeting;

/// <summary>
/// CR 115 — given a <see cref="TargetTypeFilter"/> and the current game state,
/// enumerate legal targets and check one candidate's legality (at declaration
/// and on resolution, CR 608.2b). Whether the candidate can be targeted at all
/// (shroud, hexproof, hexproof from a quality, protection: CR 702.18a,
/// 702.11b-d, 702.16b) is the one predicate's,
/// <see cref="Majik.Core.Rules.Targetability"/> (#5299), for every permanent
/// and player alike.
/// </summary>
public static class TargetLegality
{
    /// <summary>
    /// True if <paramref name="candidate"/> is a legal target for the given
    /// spec, chosen by <paramref name="caster"/> for a spell or ability from
    /// <paramref name="source"/> (its card, or the ability; null when unknown).
    /// </summary>
    public static bool IsLegal(
        TargetTypeFilter spec,
        object candidate,
        Player caster,
        object? source = null) =>
        spec.Matches(candidate)
        // CR 110.1 — a filter of permanent types names permanents: objects on
        // the battlefield.
        && candidate is not Majik.Core.Cards.Permanent { Zone: not Majik.Core.Zones.ZoneType.Battlefield }
        && Majik.Core.Rules.Targetability.CanTarget(candidate, caster, source);

    /// <summary>
    /// Enumerate every legal candidate currently on the battlefield (for
    /// permanent targets) and every player (for player targets).
    /// </summary>
    public static IEnumerable<object> EnumerateLegal(
        TargetTypeFilter spec,
        Player caster,
        IReadOnlyList<Player> players,
        object? source = null)
    {
        if (spec.AcceptsPlayers)
        {
            foreach (var p in players)
            {
                if (IsLegal(spec, p, caster, source)) yield return p;
            }
        }

        foreach (var p in players)
        {
            foreach (var card in p.Zones.Battlefield.GetCards())
            {
                if (IsLegal(spec, card, caster, source)) yield return card;
            }
        }
    }
}
