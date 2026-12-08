using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Services;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #4005 — the one selector for "all" and "each" effects ("destroy all
/// creatures", "exile all", "return all ... to their owners' hands", "deals
/// N damage to each creature", "all creatures get -N/-N"). Unqualified, such a
/// phrase means every matching permanent on the battlefield, whoever controls
/// it (CR 109.2, 110.1: there is one battlefield; each player's battlefield
/// zone here is that player's part of it). The sweep templates used to read
/// only the caster's part, so in a real game a board wipe destroyed its
/// caster's own permanents and left the opponent's untouched.
/// <para>
/// The players are the cast's <see cref="ChosenSpellParams.AllPlayers"/>
/// (stamped by the cast flow in a real game), else the game's registered
/// players (<see cref="GamePlayersRegistry"/>), else the caster alone (a
/// shape-only path outside a game, where no other player exists).
/// "You control" / "your opponents control" effects do not use this: they
/// read the controller's part of the battlefield on purpose.
/// </para>
/// </summary>
public static class EveryBattlefield
{
    /// <summary>Every player whose part of the battlefield an "all"/"each"
    /// effect sweeps, in APNAP order (CR 101.4).</summary>
    public static IReadOnlyList<Player> Players(Player caster, ChosenSpellParams? chosen)
    {
        ArgumentNullException.ThrowIfNull(caster);
        // CR 101.4, 616.1 — in APNAP order: where what happens to one
        // player's permanents is theirs to choose about (two replacement
        // effects, a commander going to its owner's hand), the players choose
        // active player first, then in turn order.
        if (chosen?.AllPlayers is { Count: > 0 } stamped) return ApnapOrdering.PlayersThisTurn(stamped);
        if (GamePlayersRegistry.AllPlayers is { Count: > 0 } seated) return ApnapOrdering.PlayersThisTurn(seated);
        return new[] { caster };
    }

    /// <summary>A snapshot of every permanent on the battlefield (each
    /// player's part), taken before the effect changes anything: an "all"
    /// effect acts on the permanents there as it begins (CR 608.2h).</summary>
    public static List<ICard> Permanents(Player caster, ChosenSpellParams? chosen)
    {
        var seen = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        var all = new List<ICard>();
        foreach (var player in Players(caster, chosen))
        {
            foreach (var card in player.Zones.Battlefield.GetCards())
            {
                if (seen.Add(card)) all.Add(card);
            }
        }
        return all;
    }

    /// <summary>The creatures among <see cref="Permanents"/>. A Creature
    /// object that is not a creature now (a transforming card with its
    /// planeswalker face up, CR 712.8e) is not one of them.</summary>
    public static List<Permanent> Creatures(Player caster, ChosenSpellParams? chosen) =>
        Permanents(caster, chosen).Creatures().ToList();
}
