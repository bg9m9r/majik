using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2f, 701.8: "As an additional cost to cast this spell, discard
/// [N] cards" (Cathartic Reunion: two). The caster chooses which N cards when
/// the hand holds more; the cast is illegal with fewer than N (CR 601.2g).
/// </summary>
public sealed class DiscardCardsAdditionalCost : IChooseAdditionalCostPayment
{
    public DiscardCardsAdditionalCost(int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        Count = count;
    }

    public int Count { get; }

    /// <summary>The cards chosen to discard; null until chosen.</summary>
    public IReadOnlyList<ICard>? Targets { get; set; }

    public IReadOnlyList<ICard> Discarded { get; private set; } = Array.Empty<ICard>();

    public string Description => $"discard {Count} cards";

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) =>
        caster != null && AdditionalCostHand.Without(caster, spell).Count() >= Count;

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        var hand = caster.Zones.Hand.GetCards().ToList();
        // CR 400.7 — chosen cards count only while still in hand.
        var picks = Targets is { } chosen && chosen.Count == Count && chosen.All(hand.Contains) && chosen.Distinct().Count() == Count
            ? chosen.ToList()
            : hand.Take(Count).ToList();

        foreach (var pick in picks)
        {
            Majik.Core.Primitives.Fx.DiscardCard(caster, pick, wasCost: true);
        }
        Discarded = picks;
        return true;
    }

    public ChoiceRequest? BuildChoiceRequest(Player caster)
    {
        if (caster == null || Targets != null) return null;
        var hand = caster.Zones.Hand.GetCards().ToList();
        if (hand.Count <= Count) return null; // no choice: the whole hand goes.
        return new ChoiceRequest(
            Kind: ChoiceKind.PickN,
            Description: $"Choose {Count} cards to discard ({Description})",
            Min: Count,
            Max: Count,
            Candidates: hand.Cast<object>().ToList(),
            Intent: BotIntent.DiscardCost,
            Optional: false);
    }

    public void ApplyChoice(IReadOnlyList<object> chosen) =>
        Targets = chosen?.OfType<ICard>().ToList();
}
