using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2f, 701.8: "As an additional cost to cast this spell, discard
/// [N] cards" (Cathartic Reunion: two). The caster chooses which N cards when
/// the hand holds more; the cast is illegal with fewer than N (CR 601.2g).
/// </summary>
public sealed class DiscardCardsAdditionalCost : CostWithSource, IAdditionalCost, IChooseCardsCost
{
    public DiscardCardsAdditionalCost(int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
    }

    public int Count { get; }

    public IReadOnlyList<ICard> Discarded { get; private set; } = Array.Empty<ICard>();

    public string Description => $"discard {Count} cards";

    public int CardCount => Count;

    public BotIntent ChoiceIntent => BotIntent.DiscardCost;

    /// <summary>The cards the player chose (CR 601.2h), stamped by the cast's
    /// card choice.</summary>
    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null ? Array.Empty<ICard>() : player.Zones.Hand.GetCards().ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) =>
        caster != null && AdditionalCostHand.Without(caster, spell).Count() >= Count;

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        // CR 601.2h, 400.7 — exactly the chosen cards while still in hand;
        // never a pick made for the player (Majik.Core.Costs.ChosenCards.Resolve).
        var picks = Majik.Core.Costs.ChosenCards.Resolve(this, caster).ToList();
        foreach (var pick in picks)
        {
            // CR 701.8 — through the discard chokepoint (wasCost: true).
            Majik.Core.Primitives.Fx.DiscardCard(caster, pick, wasCost: true, source: CostSource);
        }
        Discarded = picks;
        return true;
    }
}
