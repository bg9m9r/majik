using Majik.Core.Cards;
using Majik.Core.Costs;

namespace Majik.Core.Players.Agents;

/// <summary>
/// Which permanents a bot taps for a tap cost (<see cref="ChoiceRequest.Tap"/>),
/// shared by every bot: a noncreature or a creature that can't attack this turn
/// first, then the weakest; for a power total, none that is not needed.
/// </summary>
public static class TapCostPolicy
{
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        answer = Array.Empty<object>();
        if (request.Tap is not { } requirement) return false;

        var cheapest = (request.Candidates ?? Array.Empty<object>()).OfType<Permanent>()
            .OrderBy(Keeps)
            .ThenBy(p => p.GetEffectivePower() + p.GetEffectiveToughness())
            .ToList();
        if (requirement.TotalPower is not { } needed)
        {
            answer = cheapest.Take(requirement.Count).Cast<object>().ToList();
            return true;
        }

        var picks = new List<Permanent>();
        foreach (var p in cheapest.Where(p => p.GetEffectivePower() > 0))
        {
            if (picks.Sum(x => x.GetEffectivePower()) >= needed) break;
            picks.Add(p);
        }
        // Drop what turned out to be surplus, the most valuable first.
        foreach (var p in Enumerable.Reverse(picks).ToList())
        {
            if (picks.Sum(x => x.GetEffectivePower()) - p.GetEffectivePower() >= needed) picks.Remove(p);
        }
        // Not reachable the cheap way: the fewest that pay.
        answer = requirement.Refusal(picks) is null
            ? picks.Cast<object>().ToList()
            : (requirement.Fewest(cheapest) ?? cheapest).Cast<object>().ToList();
        return true;
    }

    // 0 = tapping it costs no attack: not a creature, or one that arrived this turn.
    private static int Keeps(Permanent p) =>
        !p.IsEffectivelyCreature() || p is Creature { HasSummoningSickness: true } ? 0 : 1;
}
