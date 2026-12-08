using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Zones;

/// <summary>
/// Manages all zones for a player.
/// </summary>
public class ZoneManager
{
    private readonly Dictionary<ZoneType, IZone> _zones = new();
    private readonly Player _player;
    private readonly IEventBus? _eventBus;

    public ZoneManager(Player player, IEventBus? eventBus = null)
    {
        _player = player;
        _eventBus = eventBus;
        
        // Initialize all zones
        InitializeZones();
    }

    private void InitializeZones()
    {
        _zones[ZoneType.Library] = new Zone(ZoneType.Library, $"{_player.Name}'s Library", _player);
        _zones[ZoneType.Hand] = new Zone(ZoneType.Hand, $"{_player.Name}'s Hand", _player);
        _zones[ZoneType.Battlefield] = new Zone(ZoneType.Battlefield, $"{_player.Name}'s Battlefield", _player);
        _zones[ZoneType.Graveyard] = new Zone(ZoneType.Graveyard, $"{_player.Name}'s Graveyard", _player);
        _zones[ZoneType.Exile] = new Zone(ZoneType.Exile, $"{_player.Name}'s Exile", _player);
        _zones[ZoneType.Stack] = new Zone(ZoneType.Stack, $"{_player.Name}'s Stack", _player);
        _zones[ZoneType.Command] = new Zone(ZoneType.Command, $"{_player.Name}'s Command", _player);
        _zones[ZoneType.Sideboard] = new Zone(ZoneType.Sideboard, $"{_player.Name}'s Sideboard", _player);
    }

    /// <summary>
    /// Get a zone by type.
    /// </summary>
    public IZone GetZone(ZoneType zoneType)
    {
        return _zones[zoneType];
    }

    /// <summary>
    /// Move a card from one zone to another.
    /// </summary>
    public void MoveCard(ICard card, ZoneType fromZone, ZoneType toZone) =>
        MoveCard(card, fromZone, toZone, this);

    /// <summary><see cref="MoveCard(ICard, ZoneType, ZoneType)"/> into
    /// <paramref name="destination"/>'s <paramref name="toZone"/>: a permanent
    /// entering the battlefield goes to its controller's list, whoever owns it
    /// (CR 110.2).</summary>
    internal void MoveCard(ICard card, ZoneType fromZone, ZoneType toZone, ZoneManager destination)
    {
        var sourceZone = _zones[fromZone];
        var targetZone = destination._zones[toZone];

        if (sourceZone.RemoveCard(card))
        {
            // The zone service's own move (it is committing the card):
            // already replaced and announced, so the add is a plain one.
            targetZone.AddCard(card);
            _eventBus?.Publish(new CardMovedEvent(card, fromZone, toZone));
        }
    }

    /// <summary>
    /// Get the library zone.
    /// </summary>
    public IZone Library => _zones[ZoneType.Library];

    /// <summary>
    /// Get the hand zone.
    /// </summary>
    public IZone Hand => _zones[ZoneType.Hand];

    /// <summary>
    /// Get the battlefield zone.
    /// </summary>
    public IZone Battlefield => _zones[ZoneType.Battlefield];

    /// <summary>
    /// Get the graveyard zone.
    /// </summary>
    public IZone Graveyard => _zones[ZoneType.Graveyard];

    /// <summary>
    /// Get the exile zone.
    /// </summary>
    public IZone Exile => _zones[ZoneType.Exile];

    /// <summary>
    /// Get the stack zone.
    /// </summary>
    public IZone Stack => _zones[ZoneType.Stack];

    /// <summary>
    /// Get the command zone.
    /// </summary>
    public IZone Command => _zones[ZoneType.Command];

    /// <summary>
    /// CR 100.4 / CR 702.139 — The sideboard zone. Holds the up-to-15
    /// card sideboard alongside the player's nominated Companion slot.
    /// Sourced by the Companion cast-from-outside-the-game pipeline
    /// (<see cref="Majik.Core.Game.SpellCastFlow.CastCompanionAsync"/>).
    /// </summary>
    public IZone Sideboard => _zones[ZoneType.Sideboard];
}
