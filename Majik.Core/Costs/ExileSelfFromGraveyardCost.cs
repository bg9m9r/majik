using Majik.Core.Cards;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Exile this card from your graveyard." A cost of an activated ability that
/// functions only while its card is in its owner's graveyard (CR 113.6: the
/// cost says the ability works from that zone; Seasoned Pyromancer, Squee).
/// The graveyard counterpart of <see cref="DiscardSelfCost"/>: it can be paid
/// only while the card is in the activating player's graveyard, so the ability
/// is neither offered nor payable anywhere else, and the card is exiled as the
/// cost is paid (CR 602.2b, 601.2h), not when the ability resolves.
/// </summary>
public sealed class ExileSelfFromGraveyardCost : ICost, IRebindableCost
{
    public ExileSelfFromGraveyardCost(ICard self)
    {
        Self = self ?? throw new ArgumentNullException(nameof(self));
    }

    /// <summary>The card this cost exiles.</summary>
    public ICard Self { get; }

    /// <inheritdoc/>
    public ICost RebindTo(object oldSource, object newSource) =>
        ReferenceEquals(Self, oldSource) && newSource is ICard newCard ? new ExileSelfFromGraveyardCost(newCard) : this;

    /// <inheritdoc/>
    public string Description => $"exile {Self.Name} from your graveyard";

    /// <inheritdoc/>
    public bool CanPay(Player caster) =>
        caster is not null
        && ReferenceEquals(Self.Owner, caster)
        && Self.Zone == ZoneType.Graveyard
        && caster.Zones.Graveyard.ContainsCard(Self);

    /// <inheritdoc/>
    public void Pay(Player caster)
    {
        ArgumentNullException.ThrowIfNull(caster);
        if (!CanPay(caster))
            throw new InvalidPlayerActionException($"Cannot pay {Description}: card is not in {caster.Name}'s graveyard.");

        // Through the player's zone service when there is one, so the move
        // publishes CardMovedEvent like any other zone change.
        if (Majik.Core.Services.ZoneServiceRegistry.Get(caster) is { } zones)
        {
            zones.MoveCard(Self, ZoneType.Graveyard, ZoneType.Exile);
            return;
        }
        caster.Zones.Graveyard.RemoveCard(Self);
        caster.Zones.Exile.AddCard(Self);
        Self.SetZone(ZoneType.Exile);
    }
}
