using Majik.Core.Cards;
using Majik.Core.Game;

namespace Majik.Core.Players.Agents;

/// <summary>
/// #3880 — on a pick a player makes for another player (CR 113.3: "an
/// opponent chooses ..."), whom the pick is for and whether the picked cards
/// help that player. A bot choosing for an opponent picks against them.
/// Carried on <see cref="ChoiceRequest.ForAnother"/>; null on a player's own
/// choices.
/// </summary>
/// <param name="For">The player the cards are picked for (whose cards they are).</param>
/// <param name="PickedHelpThem">True when the picked cards go to that player's
/// benefit (Tasigur: returned to their hand); false when the picked cards are
/// lost to them (Gifts Ungiven: put into their graveyard).</param>
public sealed record PickForAnother(Player For, bool PickedHelpThem);

/// <summary>
/// #3880 — the one step for "a chosen player picks N of these cards for
/// another player": Tasigur, the Golden Fang; Gifts Ungiven. The chooser's
/// own seat is asked (a person gets the prompt; a bot answers through
/// <see cref="TryChoose"/>, against the other player). A card definition
/// does not fetch another player's agent for a pick itself
/// (<c>PickForAnotherPlayerGuardTests</c>).
/// </summary>
public static class PickForAnotherPlayer
{
    /// <summary>
    /// <paramref name="chooser"/> picks exactly <paramref name="count"/> of
    /// <paramref name="candidates"/> for <paramref name="forPlayer"/> (fewer
    /// when there are fewer: all of them, CR 609.3). The pick is mandatory
    /// (CR 113.3): an answer that is not <paramref name="count"/> distinct
    /// candidates is completed from the candidates in order.
    /// </summary>
    public static async Task<IReadOnlyList<ICard>> PickAsync(
        GameContext? ctx,
        Player chooser,
        Player forPlayer,
        IReadOnlyList<ICard> candidates,
        int count,
        bool pickedHelpThem,
        string label,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chooser);
        ArgumentNullException.ThrowIfNull(forPlayer);
        ArgumentNullException.ThrowIfNull(candidates);
        if (count <= 0 || candidates.Count == 0) return Array.Empty<ICard>();
        if (candidates.Count <= count) return candidates.ToList();

        var agent = AgentRegistry.Get(chooser);
        var picked = new List<ICard>();
        if (agent != null)
        {
            var request = new ChoiceRequest(
                count == 1 ? ChoiceKind.PickOne : ChoiceKind.PickN,
                label, Min: count, Max: count,
                Candidates: candidates.Cast<object>().ToList(),
                Intent: pickedHelpThem ? BotIntent.None : BotIntent.Removal,
                ForAnother: new PickForAnother(forPlayer, pickedHelpThem));
            var answer = await agent.ChooseAsync(ctx!, request, ct).ConfigureAwait(false);
            foreach (var o in answer)
                if (o is ICard c && candidates.Contains(c) && !picked.Contains(c) && picked.Count < count)
                    picked.Add(c);
        }
        foreach (var c in candidates)
        {
            if (picked.Count >= count) break;
            if (!picked.Contains(c)) picked.Add(c);
        }
        return picked;
    }

    /// <summary>
    /// The bot's answer to a pick made for another player (both bot agents):
    /// the cards worth least to them when the picked cards help them, the
    /// cards worth most when the picked cards are lost to them (worth from
    /// <see cref="SacrificeTradePolicy"/>). False when the request is not
    /// such a pick.
    /// </summary>
    public static bool TryChoose(ChoiceRequest request, out IReadOnlyList<object> answer)
    {
        answer = Array.Empty<object>();
        if (request.ForAnother is not { } forAnother) return false;
        var cards = request.Candidates.OfType<ICard>().ToList();
        if (cards.Count == 0) return false;
        var ordered = forAnother.PickedHelpThem
            ? cards.OrderBy(Worth)
            : cards.OrderByDescending(Worth);
        answer = ordered.Take(Math.Max(request.Min, 1)).Cast<object>().ToList();
        return true;
    }

    // A permanent on the battlefield is worth what it does there; any other
    // card is worth what it is as a card (a creature card in a graveyard has
    // no power to count).
    private static int Worth(ICard card) =>
        card is Permanent { Zone: Majik.Core.Zones.ZoneType.Battlefield }
            ? SacrificeTradePolicy.Value(card)
            : SacrificeTradePolicy.CardValue(card);
}
