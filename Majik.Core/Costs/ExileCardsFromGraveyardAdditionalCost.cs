using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, exile N cards from your
/// graveyard." (CR 601.2f.) Generic shape — no card-type restriction
/// (sibling of <see cref="ExileCreaturesFromGraveyardAdditionalCost"/>
/// which gates picks to <see cref="Cards.Types.CardType.Creature"/>).
///
/// First consumer: Abhorrent Oculus (Duskmourn: House of Horror) —
/// "As an additional cost to cast this spell, exile six cards from
/// your graveyard." Future consumers: Treasure Cruise / Dig Through
/// Time's Delve cousins that print as additional costs rather than
/// alternative costs (none in Modern today, but the shape is here for
/// reuse).
///
/// <see cref="Exiled"/> captures the cards exiled by <see cref="Pay"/>
/// so downstream effects that reference "the exiled cards" can read
/// them (Oculus doesn't need this hook but it parallels
/// <see cref="ExileCreaturesFromGraveyardAdditionalCost.Exiled"/>).
/// </summary>
public sealed class ExileCardsFromGraveyardAdditionalCost : IAdditionalCost, IChooseCardsCost
{
    private readonly int _count;
    private readonly List<ICard> _exiled = new();

    public IReadOnlyList<ICard> Exiled => _exiled.AsReadOnly();

    public int Count => _count;

    public ExileCardsFromGraveyardAdditionalCost(int count)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        _count = count;
    }

    public string Description => $"exile {_count} cards from your graveyard";

    public int CardCount => _count;

    public BotIntent ChoiceIntent => BotIntent.GraveyardExileCost;

    /// <summary>The cards the player chose (CR 601.2h).</summary>
    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : GraveyardExileCostPolicy.LeastValuableFirst(player.Zones.Graveyard.GetCards());

    public bool CanPay(Player caster)
    {
        if (caster == null) return false;
        return caster.Zones.Graveyard.GetCards().Count() >= _count;
    }

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;

        // CR 601.2h — exactly the cards the player chose; never a pick made
        // for them (ChosenCards.Resolve).
        foreach (var pick in Majik.Core.Costs.ChosenCards.Resolve(this, caster).ToList())
        {
            caster.Zones.Graveyard.RemoveCard(pick);
            caster.Zones.Exile.AddCard(pick); // Zone.AddCard sets the zone
            _exiled.Add(pick);
        }

        return true;
    }
}
