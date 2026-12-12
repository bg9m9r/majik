using Majik.Core.Cards;
using Majik.Core.Decisions;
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
    /// The prompt is cancellable (CR 732.1: nothing is paid yet): a cancel
    /// throws <see cref="CastCancelledException"/>.
    /// </summary>
    public static async Task<IReadOnlyList<ICard>> ChooseForCostAsync(
        IDecisions decisions,
        Majik.Core.Game.GameContext ctx,
        Player chooser,
        IReadOnlyList<ICard> eligible,
        int count,
        string description,
        BotIntent intent,
        CancellationToken ct = default,
        bool mayFinish = false)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(eligible);
        if (!mayFinish && eligible.Count <= count) return eligible;
        var chosen = await decisions.Ask(DeclarativeChoice.Of(chooser, ctx, new ChoiceRequest(
            Kind: ChoiceKind.PickN,
            Description: description,
            Min: mayFinish ? 0 : count,
            Max: count,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: intent,
            Optional: mayFinish)
        {
            Chooser = chooser,
            Cancellable = true,
        }), ct).ConfigureAwait(false);
        return chosen.Cast<ICard>().ToList();
    }
}
