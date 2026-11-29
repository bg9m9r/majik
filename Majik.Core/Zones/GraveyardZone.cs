using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.Zones;

/// <summary>
/// A player's graveyard: the one funnel every move into a graveyard goes
/// through (#3882, #3888).
/// <para>
/// A move made through <see cref="ZoneService"/> is already replaced and
/// announced, and reaches the list through <see cref="AddAnnounced"/>. Every
/// other way a card is put into a graveyard (a sacrifice cost, a mill, a
/// surveil, a factory moving a card itself: a caller that takes the card out
/// of its zone and adds it here) is a move the game has not seen. In a live
/// game (a zone service is registered) <see cref="AddCard"/> hands it to the
/// zone service, which consults the replacement effects (CR 614: Rest in
/// Peace, Leyline of the Void exile it instead) and announces the move once
/// with its last-known controller, so dies, leaves-the-battlefield and
/// put-into-a-graveyard triggers see it (CR 603.6c, 603.10a, 700.4).
/// </para>
/// <para>
/// Such callers usually set the card's zone to the graveyard right after
/// adding it. When a replacement sent the card elsewhere, that one trailing
/// set is ignored (<see cref="Card.Zone"/>), so the card stays where the
/// replacement put it.
/// </para>
/// </summary>
public sealed class GraveyardZone : Zone
{
    private readonly Player _owner;

    public GraveyardZone(Player owner, string name) : base(ZoneType.Graveyard, name)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    public override void AddCard(ICard card)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (!TryFunnel(card)) base.AddCard(card);
    }

    public override void InsertCardAt(int index, ICard card)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (!TryFunnel(card)) base.InsertCardAt(index, card);
    }

    /// <summary>Add a card whose move the zone service already replaced and
    /// announced.</summary>
    internal void AddAnnounced(ICard card) => base.AddCard(card);

    /// <summary>Hand a direct add to the live zone service; false when it is
    /// not a move (the card is already in a graveyard or this list) or no
    /// game is live.</summary>
    private bool TryFunnel(ICard card)
    {
        if (ContainsCard(card) || card.Zone == ZoneType.Graveyard || card is not Card) return false;
        var zones = ZoneServiceRegistry.Get(_owner);
        if (zones is null) return false;
        zones.CommitDirectMove(card, card.Zone, this);
        return true;
    }
}
