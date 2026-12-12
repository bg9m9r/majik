using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// A cost that discards one card the player chooses from their hand
/// ("Discard a card", "Discard a creature card", "Discard a land card").
/// CR 602.2b / 601.2b — the player chooses the card while announcing the
/// ability, before paying: the activation dispatch
/// (<see cref="Majik.Core.Game.SacrificeCostPrompt"/>) asks for it among
/// <see cref="EligibleDiscards"/> and stamps it on <see cref="Target"/>.
/// <see cref="ICost.Pay"/> never picks for the player: with no valid
/// <see cref="Target"/> it pays only when exactly one card is eligible.
/// </summary>
public interface IChooseCardToDiscardCost : ICost
{
    /// <summary>The cards in <paramref name="player"/>'s hand this cost can discard.</summary>
    IReadOnlyList<ICard> EligibleDiscards(Player player);

    /// <summary>The card the player chose; null until chosen.</summary>
    ICard? Target { get; set; }
}

/// <summary>The one payment rule shared by every <see cref="IChooseCardToDiscardCost"/>.</summary>
public static class ChosenDiscard
{
    /// <summary>
    /// The card <paramref name="cost"/> discards for <paramref name="player"/>:
    /// its <see cref="IChooseCardToDiscardCost.Target"/> while that is an
    /// eligible card in hand (CR 400.7: a stale choice counts for nothing),
    /// else the only eligible card. Throws when the choice is missing among
    /// several eligible cards: the cost never chooses for the player.
    /// </summary>
    public static ICard Resolve(IChooseCardToDiscardCost cost, Player player)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(player);
        var eligible = cost.EligibleDiscards(player);
        if (cost.Target is { } chosen && eligible.Contains(chosen)) return chosen;
        if (eligible.Count == 1) return eligible[0];
        throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException(eligible.Count == 0
            ? $"Cannot pay {cost.Description}: {player.Name} has no eligible card in hand."
            : $"Cannot pay {cost.Description}: the card to discard was not chosen (CR 602.2b).");
    }

    /// <summary>
    /// CR 601.2h — pay a spell's discard cost with the card the player chose
    /// (<see cref="Resolve"/>: never a card picked for them), through the
    /// discard chokepoint so "whenever you discard" sees it (CR 701.8).
    /// Returns <c>null</c> when no card is eligible.
    /// </summary>
    public static ICard? DiscardChosen(IChooseCardToDiscardCost cost, Player player)
    {
        ArgumentNullException.ThrowIfNull(cost);
        if (player == null || cost.EligibleDiscards(player).Count == 0) return null;
        var pick = Resolve(cost, player);
        Majik.Core.Primitives.Fx.DiscardCard(player, pick, wasCost: true, source: (cost as CostWithSource)?.CostSource);
        return pick;
    }
}
