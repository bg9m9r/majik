namespace Majik.Core.Zones;

/// <summary>
/// Enumeration of zone types in Magic: The Gathering.
/// </summary>
public enum ZoneType
{
    Library,
    Hand,
    Battlefield,
    Graveyard,
    Exile,
    Stack,
    Command,

    /// <summary>
    /// CR 100.4 / CR 702.139 — Sideboard. A "zone outside the game"
    /// (CR 400.11) that holds cards available before the game starts:
    /// the up-to-15-card MTG sideboard plus the single Companion slot
    /// (CR 702.139a). The engine tracks this zone explicitly so
    /// Companion's once-per-game "cast from outside the game" pipeline
    /// has a concrete source to draw from.
    /// </summary>
    Sideboard,

    /// <summary>
    /// #3933 — no zone: a new object that is being made and is not yet
    /// anywhere, such as a token being created (CR 111.1-2: a token is put
    /// onto the battlefield; it comes from no zone, and is not a card,
    /// CR 111.6). It is the from-zone of that object's move onto the
    /// battlefield and no list ever holds a card in it, so a player has no
    /// zone of this type (<see cref="ZoneManager.GetZone"/>). Kept last so
    /// the other values keep their numbers.
    /// </summary>
    None,
}
