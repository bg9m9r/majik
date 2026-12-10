using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Tests.Helpers;

/// <summary>
/// Wires a directly built creature to a game's layers and player roster, as
/// the live build does, so its characteristic-defining ability (CR 604.3) can
/// read the other players.
/// </summary>
internal static class CdaTestGame
{
    public static T InGame<T>(this T creature, ContinuousEffectsService effects, params Player[] players)
        where T : Creature
    {
        if (players.Length > 0) effects.PlayersProvider = () => players;
        creature.ActiveEffects = effects;
        return creature;
    }
}
