using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5020 — a permanent one player owns and another controls (CR 108.3,
/// 110.2), for the cases that tell "you control" from "you own".
/// </summary>
internal static class ControlledNotOwned
{
    /// <summary><paramref name="owner"/>'s card <paramref name="name"/> is put
    /// from their graveyard onto the battlefield under
    /// <paramref name="controller"/>'s control, by the zone service's move.</summary>
    public static Permanent Put(TestGame game, Player owner, Player controller, string name)
    {
        var card = (Permanent)game.Place(owner, name, ZoneType.Graveyard);
        using (game.Game.EnterScope()) game.Services.Zones.MoveCard(card, ZoneType.Graveyard, ZoneType.Battlefield, controller);
        return card;
    }
}
