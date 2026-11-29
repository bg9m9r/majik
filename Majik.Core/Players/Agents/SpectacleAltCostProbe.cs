using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;

namespace Majik.Core.Players.Agents;

/// <summary>
/// CR 702.118a — surfaces a card's printed spectacle cost to the bot's
/// spell-cast enumeration, for every card that prints spectacle (read when the
/// deck card is built, <see cref="Card.PrintedSpectacleCost"/>). Yielded only
/// while an opponent of the caster has lost life this turn.
/// </summary>
public sealed class SpectacleAltCostProbe : IAlternativeCostProbe
{
    public IEnumerable<IAlternativeCost> CandidatesFor(ICard card, Player caster, GameContext ctx)
    {
        if (PrintedCastCosts.Spectacle(card, caster, ctx.AllPlayers) is { } spectacle
            && spectacle.CanCastFor(card, caster))
        {
            yield return spectacle;
        }
    }
}
