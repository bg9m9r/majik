using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// The one way a real-game test harness puts a card into a starting position
/// (<see cref="LiveTable"/> and the deck-coverage probe): the engine's
/// placement (<see cref="GameFacade.Place"/>, #4510), which says what a placed
/// card is and what a placement deliberately does not do. A test that needs the
/// entry itself casts the card or puts it onto the battlefield in the game.
/// </summary>
internal static class StartingPosition
{
    public static ICard Put(GameFacade facade, Player p, ICard card, ZoneType to) => facade.Place(p, card, to);
}
