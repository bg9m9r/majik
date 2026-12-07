using Majik.Core.Cards;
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

    /// <summary>Most loyalty first: the one a bot loses least by tapping into.</summary>
    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        SacrificeChoice.Controlled(player)
            .OfType<Planeswalker>()
            .Where(p => p.Zone == Majik.Core.Zones.ZoneType.Battlefield && p.Loyalty > 0)
            .OrderByDescending(p => p.Loyalty)
            .Cast<ICard>()
            .ToList();

    public bool CanPay(Player player) => player != null && EligibleCards(player).Count > 0;

    public void Pay(Player player)
    {
        var chosen = (Planeswalker)Costs.ChosenCards.Resolve(this, player)[0];
        ChosenCards = null;
        chosen.RemoveLoyalty(1);
    }
}
