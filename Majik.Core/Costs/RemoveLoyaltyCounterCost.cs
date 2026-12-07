using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Costs;

/// <summary>
/// "Remove a loyalty counter from a planeswalker you control" (Heart of Kiran,
/// instead of its crew cost). The player chooses the planeswalker (CR 601.2h).
/// </summary>
public sealed class RemoveLoyaltyCounterCost : ICost, IChooseCardsCost
{
    public string Description => "remove a loyalty counter from a planeswalker you control";

    public int CardCount => 1;

    public BotIntent ChoiceIntent => BotIntent.None;

    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    /// <summary>Most loyalty first: the one that misses a counter least.</summary>
    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        SacrificeChoice.Controlled(player)
            .Where(p => p.Zone == Majik.Core.Zones.ZoneType.Battlefield && p.GetEffectiveLoyalty() > 0)
            .OrderByDescending(p => p.GetEffectiveLoyalty())
            .Cast<ICard>()
            .ToList();

    public bool CanPay(Player player) => player != null && EligibleCards(player).Count > 0;

    public void Pay(Player player)
    {
        var chosen = (Permanent)Costs.ChosenCards.Resolve(this, player)[0];
        ChosenCards = null;
        Fx.RemoveCounter(chosen, CounterType.Loyalty);
    }
}
