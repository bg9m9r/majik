using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Costs;

/// <summary>
/// "Discard [two or more] cards" as the cost of an activated ability (CR 701.8,
/// 602.2b): the player chooses exactly that many cards of their hand.
/// </summary>
public sealed class DiscardCardsCost : CostWithSource, ICost, IChooseCardsCost
{
    public DiscardCardsCost(int count)
    {
        if (count <= 1) throw new ArgumentOutOfRangeException(nameof(count));
        CardCount = count;
    }

    public int CardCount { get; }

    public string Description => $"discard {CardCount} cards";

    public BotIntent ChoiceIntent => BotIntent.DiscardCost;

    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player?.Zones.Hand.GetCards().ToList() ?? new List<ICard>();

    public bool CanPay(Player player) => EligibleCards(player).Count >= CardCount;

    public void Pay(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var picks = Majik.Core.Costs.ChosenCards.Resolve(this, player).ToList();
        ChosenCards = null;
        foreach (var card in picks)
            Fx.DiscardCard(player, card, wasCost: true, source: CostSource);
    }
}
