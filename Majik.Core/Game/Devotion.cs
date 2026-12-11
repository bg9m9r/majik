using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game;

/// <summary>
/// CR 700.5 — a player's devotion to one or more colors: the number of mana
/// symbols of those colors among the mana costs of permanents that player
/// controls, hybrid and Phyrexian symbols included.
/// </summary>
public static class Devotion
{
    /// <summary>Devotion of <paramref name="player"/> to <paramref name="colors"/>;
    /// 0 for no player or for a value that is not a color.</summary>
    public static int To(Player? player, params ReadOnlySpan<ManaColor> colors)
    {
        if (player == null) return 0;
        var total = 0;
        foreach (var perm in player.Zones.Battlefield.GetCards())
        {
            if (perm is Card concrete)
            {
                var cost = concrete.ManaCostValue;
                total += Symbols(cost, colors);
            }
        }
        return total;
    }

    /// <summary>
    /// CR 700.5 — the mana symbols of <paramref name="cost"/> that are any of
    /// <paramref name="colors"/>, each counted once: a hybrid or Phyrexian
    /// symbol is a symbol of its color or colors (CR 107.4e, 107.4f).
    /// </summary>
    internal static int Symbols(ManaCost cost, ReadOnlySpan<ManaColor> colors)
    {
        var total = 0;
        foreach (var color in colors)
        {
            total += color switch
            {
                ManaColor.White => cost.White,
                ManaColor.Blue => cost.Blue,
                ManaColor.Black => cost.Black,
                ManaColor.Red => cost.Red,
                ManaColor.Green => cost.Green,
                _ => 0,
            };
        }
        foreach (var pip in cost.HybridPips)
            if (colors.Contains(pip.Color1) || colors.Contains(pip.Color2)) total++;
        // A hybrid Phyrexian symbol counts once, for either of its colours.
        for (var i = 0; i < cost.PhyrexianPips.Count; i++)
            if (colors.Contains(cost.PhyrexianPips[i])
                || (i < cost.PhyrexianPartners.Count && colors.Contains(cost.PhyrexianPartners[i]))) total++;
        return total;
    }
}
