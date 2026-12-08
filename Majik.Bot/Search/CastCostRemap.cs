using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Search;

/// <summary>
/// Moves a cast's kicker (CR 702.33), evoke (CR 702.74) and spectacle (CR 702.118) costs from one game
/// copy to another (live game to search sandbox, or back). Both costs hold card
/// references: a kicker marks the spell it was paid for as kicked, and an evoke
/// that exiles a card names the card to exile. Reusing the other copy's objects
/// would mark or exile a card in the wrong game.
/// </summary>
internal static class CastCostRemap
{
    /// <summary>
    /// The cast of <paramref name="card"/> (in <paramref name="self"/>'s game)
    /// with <paramref name="action"/>'s costs rebound to that game, or null
    /// when a card a cost names is not in <paramref name="self"/>'s hand there.
    /// Other costs are passed through unchanged.
    /// </summary>
    public static PriorityAction.CastSpell? Rebind(
        PriorityAction.CastSpell action, ICard card, Player self, IReadOnlyList<object> targets,
        IReadOnlyList<Player> players)
    {
        var alternative = action.AlternativeCost;
        // CR 702.118a — a spectacle cost reads the opponents' life lost this
        // turn: rebuild it against this game's players.
        if (alternative is SpectacleAlternativeCost)
        {
            alternative = PrintedCastCosts.Spectacle(card, self, players);
            if (alternative is null) return null;
        }
        if (alternative is EvokeAlternativeCost evoke)
        {
            if (evoke.PitchColor is { } color && evoke.ExiledCard is { } exiled)
            {
                var liveExiled = self.Zones.Hand.GetCards().FirstOrDefault(c => c.InstanceId == exiled.InstanceId);
                if (liveExiled is null) return null;
                alternative = new EvokeAlternativeCost(evoke.AlternativeManaCost, color, liveExiled);
            }
            else
            {
                alternative = new EvokeAlternativeCost(evoke.AlternativeManaCost);
            }
        }

        // CR 601.2h — a printed alternative cost holds the objects chosen for
        // one cast in one game: each copy of the game gets its own, unchosen.
        if (alternative is PrintedAlternativeCost printed) alternative = printed.ForNewCast();

        var additional = action.AdditionalCosts?
            .Select(c => c is KickerAdditionalCost k
                ? new KickerAdditionalCost(card, k.KickerCost, k.PaidWithManaCost)
                : c)
            .ToList();

        return new PriorityAction.CastSpell(
            card, targets, action.HoldPriority, alternative, additional, action.MdfcBackFace);
    }
}
