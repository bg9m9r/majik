using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 601.2h / 602.2b — the one place a cost asks its player which cards it
/// uses (a discard, an exile from the graveyard). The permanent counterpart is
/// <see cref="SacrificeChoice.ChooseForCostAsync"/>.
/// </summary>
public static class CardChoice
{
    /// <summary>
    /// Ask <paramref name="chooser"/> for exactly <paramref name="count"/> of
    /// <paramref name="eligible"/>. When there are no more eligible cards than
    /// needed there is nothing to choose and they are returned as they are.
    /// The prompt is cancellable (CR 732.1: nothing is paid yet). Returns
    /// <c>null</c> when the answer is not a valid choice (a cancel, too few or
    /// too many cards, or a card that was not offered): the caller backs the
    /// cast or activation out; no card is substituted.
    /// </summary>
    public static async Task<IReadOnlyList<ICard>?> ChooseForCostAsync(
        IPlayerAgent agent,
        Majik.Core.Game.GameContext ctx,
        Player chooser,
        IReadOnlyList<ICard> eligible,
        int count,
        string description,
        BotIntent intent,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(eligible);
        if (eligible.Count <= count) return eligible;
        var chosen = await agent.ChooseAsync(ctx, new ChoiceRequest(
            Kind: ChoiceKind.PickN,
            Description: description,
            Min: count,
            Max: count,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: intent,
            Optional: false)
        {
            Chooser = chooser,
            Cancellable = true,
        }, ct).ConfigureAwait(false);
        var picks = (chosen ?? Array.Empty<object>()).OfType<ICard>()
            .Where(c => eligible.Contains(c))
            .Distinct(ReferenceEqualityComparer.Instance).Cast<ICard>().ToList();
        return picks.Count == count && (chosen?.Count ?? 0) == count ? picks : null;
    }
}
