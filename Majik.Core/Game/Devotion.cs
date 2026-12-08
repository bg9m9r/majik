using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game;

/// <summary>
/// CR 700.5 — a player's devotion to a colour: the number of mana symbols of
/// that colour among the mana costs of permanents that player controls. Reads
/// the single-colour symbols of <see cref="ManaCost"/>; hybrid and Phyrexian
/// symbols (CR 700.5a) are not counted yet.
/// </summary>
public static class Devotion
{
    /// <summary>Devotion of <paramref name="player"/> to <paramref name="color"/>;
    /// 0 for no player or for a value that is not a colour.</summary>
    public static int To(Player? player, ManaColor color)
    {
        if (player == null) return 0;
        var total = 0;
        foreach (var perm in player.Zones.Battlefield.GetCards())
        {
            if (perm is Card concrete)
            {
                var cost = concrete.ManaCostValue;
                total += Pips(cost, color);
            }
        }
        return total;
    }

    /// <summary>The mana symbols of <paramref name="color"/> in one cost (CR 700.5).</summary>
    internal static int Pips(ManaCost cost, ManaColor color) => color switch
    {
        ManaColor.White => cost.White,
        ManaColor.Blue => cost.Blue,
        ManaColor.Black => cost.Black,
        ManaColor.Red => cost.Red,
        ManaColor.Green => cost.Green,
        _ => 0,
    };
}
