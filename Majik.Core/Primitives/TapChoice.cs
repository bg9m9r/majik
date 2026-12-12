using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 601.2h / 602.2b — ask which permanents a tap cost taps
/// (<see cref="ITapChoiceCost"/>), before anything is paid. The one prompt for
/// crew, saddle and "tap N untapped ... you control": a PickOne or PickN
/// <c>ChoiceCommand</c> with Cancel. For a power total any number from the
/// fewest that can reach it up to all of them may be picked, and an answer that
/// falls short is refused with the prompt left open.
/// </summary>
public static class TapChoice
{
    /// <summary>
    /// Ask <paramref name="actor"/> and record the answer on
    /// <paramref name="cost"/>. Nothing is asked when only one selection pays.
    /// A cancel throws <see cref="CastCancelledException"/> (CR 732.1).
    /// </summary>
    public static async Task ChooseForCostAsync(
        ITapChoiceCost cost,
        Player actor,
        IDecisions decisions,
        Majik.Core.Game.GameContext ctx,
        CancellationToken ct = default,
        IReadOnlySet<Majik.Core.Cards.ICard>? excluded = null)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(decisions);
        cost.ChooseTapped(null); // a choice from an earlier activation is not this one's
        var eligible = cost.EligibleToTap(actor);
        // What the same payment already taps for mana cannot be tapped again.
        if (excluded is { Count: > 0 }) eligible = eligible.Where(p => !excluded.Contains(p)).ToList();
        var chosen = await PickAsync(cost, actor, decisions, ctx, eligible, ct).ConfigureAwait(false);
        cost.ChooseTapped(chosen);
    }

    internal static async Task<IReadOnlyList<Permanent>?> PickAsync(ITapChoiceCost cost, Player actor,
        IDecisions decisions, Game.GameContext ctx, IReadOnlyList<Permanent> eligible, CancellationToken ct)
    {
        var requirement = cost.Requirement;
        // Strongest first for a power total, so the first Min candidates pay.
        if (requirement.TotalPower is not null)
            eligible = eligible.OrderByDescending(p => p.GetEffectivePower()).ToList();
        if (requirement.Fewest(eligible) is not { } fewest) return null; // unpayable: refused upstream

        if (IsForced(requirement, eligible))
            return fewest;

        var count = Math.Max(requirement.TotalPower is null ? 1 : 0, fewest.Count);
        var max = requirement.TotalPower is null ? fewest.Count : eligible.Count;
        var chosen = await decisions.Ask(DeclarativeChoice.Of(actor, ctx, new ChoiceRequest(
            Kind: max == 1 ? ChoiceKind.PickOne : ChoiceKind.PickN,
            Description: requirement.TotalPower is { } power
                ? $"Choose creatures with total power {power} or more to tap"
                : $"Choose what to tap ({cost.Description})",
            Min: count,
            Max: max,
            Candidates: eligible.Cast<object>().ToList())
        {
            Chooser = actor,
            Cancellable = true,
            Tap = requirement,
        }), ct).ConfigureAwait(false);

        return chosen.Cast<Permanent>().ToList();
    }

    // Only one selection pays: every eligible permanent is needed.
    private static bool IsForced(TapRequirement requirement, IReadOnlyList<Permanent> eligible) =>
        requirement.TotalPower is null
            ? eligible.Count == requirement.Count
            : eligible.All(left => requirement.Refusal(eligible.Where(p => !ReferenceEquals(p, left)).ToList()) is not null);
}
