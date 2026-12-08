using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.27 — Buyback. Optional additional cost. If paid, the spell
/// returns to its owner's hand instead of going to the graveyard as it
/// resolves (CR 702.27c). Implemented as an <see cref="IAdditionalCost"/>
/// whose mana is part of the total cost (CR 601.2f) and that queues a
/// return-to-hand on resolve.
///
/// To use: caller adds a buyback cost via SpellCastFlow.additionalCosts,
/// then chains a "return to hand" cleanup as a final effect on the spell
/// (using a small wrapper effect that calls <see cref="ReturnOnResolve"/>).
/// </summary>
public sealed class BuybackAdditionalCost : IAddsManaToTotalCost
{
    private readonly ICard _card;
    private readonly ManaCost _cost;

    public BuybackAdditionalCost(ICard card, ManaCost cost)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _cost = cost ?? throw new ArgumentNullException(nameof(cost));
    }

    public string Description => $"Buyback {_cost}";

    /// <summary>CR 601.2f / 702.27a — the buyback mana joins the total.</summary>
    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell) => _cost;

    /// <summary>Whether the mana can be paid is the payment's question; the
    /// cost has no other part.</summary>
    public bool CanPay(Player caster) => true;

    public bool Pay(Player caster) => true;

    /// <summary>Cleanup effect to chain onto the spell: returns card from
    /// stack to caster's hand on resolution.</summary>
    public void ReturnOnResolve(Player caster)
    {
        if (caster == null) throw new ArgumentNullException(nameof(caster));
        if (_card.Zone != ZoneType.Stack) return;
        // CR 702.27a — to its OWNER's hand, out of the stack zone list.
        if (_card.Owner is null) { caster.Zones.Hand.AddCard(_card); _card.SetZone(ZoneType.Hand); return; }
        Majik.Core.Spells.SpellStackExit.MoveWithoutEvents(_card, ZoneType.Hand);
    }
}
