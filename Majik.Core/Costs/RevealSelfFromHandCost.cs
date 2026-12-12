using Majik.Core.Cards;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Reveal this card from your hand" as the cost of an activated ability
/// (forecast, CR 702.57b). The card stays in the hand; paying announces it to
/// the table (CR 701.16a).
/// </summary>
public sealed class RevealSelfFromHandCost : ICost, IRebindableCost, IBusAwareCost
{
    private readonly ICard _self;

    public RevealSelfFromHandCost(ICard self) => _self = self ?? throw new ArgumentNullException(nameof(self));

    public ICost RebindTo(object oldSource, object newSource) =>
        ReferenceEquals(_self, oldSource) && newSource is ICard card ? new RevealSelfFromHandCost(card) : this;

    public string Description => $"reveal {_self.Name} from your hand";

    public bool CanPay(Player caster) =>
        caster is not null && _self.Zone == ZoneType.Hand && caster.Zones.Hand.ContainsCard(_self);

    public void Pay(Player caster) => PayCore(caster, EventBusRegistry.Get(caster));

    public void Pay(Player caster, IEventBus eventBus) => PayCore(caster, eventBus);

    private void PayCore(Player caster, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(caster);
        if (!CanPay(caster))
            throw new InvalidPlayerActionException($"Cannot pay {Description}: the card is not in {caster.Name}'s hand.");
        using var showing = HandReveals.RevealToAll([_self]);
        eventBus?.Publish(new CardRevealedEvent(_self, caster, ZoneType.Hand, Description));
    }
}
