using Majik.Core.Cards;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2h / 602.2b — a cost that uses a fixed number of cards the player
/// chooses: "exile six cards from your graveyard" (Abhorrent Oculus), "exile a
/// land card from your graveyard" (Hostile Desert), "discard two cards",
/// "reveal a Dragon card from your hand". (A discard of one card is an
/// <see cref="IChooseCardToDiscardCost"/>.) The cast or activation asks among <see cref="EligibleCards"/>
/// through the one card-choice path
/// (<see cref="Majik.Core.Primitives.CardChoice.ChooseForCostAsync"/>, which
/// the discard costs, <see cref="IChooseCardToDiscardCost"/>, also use) and
/// stamps the picks with <see cref="ChooseCards"/> before anything is paid.
/// Payment uses exactly those cards (<see cref="ChosenCards.Resolve"/>) and
/// never picks for the player.
/// </summary>
public interface IChooseCardsCost
{
    /// <summary>The cost's own words, used in the prompt.</summary>
    string Description { get; }

    /// <summary>How many cards the cost uses.</summary>
    int CardCount { get; }

    /// <summary>The cards the cost may use, in the order a bot prefers to give them up.</summary>
    IReadOnlyList<ICard> EligibleCards(Player player);

    /// <summary>What a bot is answering when it picks.</summary>
    BotIntent ChoiceIntent { get; }

    /// <summary>The cards the player chose; payment uses exactly these.</summary>
    IReadOnlyList<ICard>? ChosenCards { get; }

    /// <summary>Stamp the player's choice before payment (CR 601.2h).</summary>
    void ChooseCards(IReadOnlyList<ICard>? chosen);
}

/// <summary>The one payment rule shared by every <see cref="IChooseCardsCost"/>.</summary>
public static class ChosenCards
{
    /// <summary>
    /// The cards to pay with: the player's choice while every chosen card is
    /// still eligible (CR 400.7) and the count is right; otherwise, when the
    /// eligible cards are exactly the number needed, those (there is nothing
    /// to choose). Anything else is refused: the cost never chooses for the
    /// player.
    /// </summary>
    public static IReadOnlyList<ICard> Resolve(IChooseCardsCost cost, Player player)
    {
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentNullException.ThrowIfNull(player);
        var eligible = cost.EligibleCards(player);
        var count = cost.CardCount;
        if (cost.ChosenCards is { } chosen
            && chosen.Count == count
            && chosen.Distinct(ReferenceEqualityComparer.Instance).Count() == count
            && chosen.All(c => eligible.Contains(c)))
            return chosen;
        if (eligible.Count == count) return eligible;
        throw new InvalidPlayerActionException(eligible.Count < count
            ? $"Cannot pay {cost.Description}: {player.Name} has too few eligible cards."
            : $"Cannot pay {cost.Description}: the cards were not chosen (CR 601.2h).");
    }
}
