using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// The face a cast puts on the stack, and the cost of that cast.
/// A split card's half or both halves fused (CR 709.3, 702.102) and an
/// adventure (CR 715.3) are spells with their own characteristics
/// (<see cref="SpellFace"/>); a split card cast with no half chosen is cast
/// as its left half.
/// </summary>
public static class CastFaces
{
    /// <summary>The face <paramref name="card"/> is cast as with
    /// <paramref name="alternativeCost"/>, or null for its printed self.</summary>
    public static SpellFace? For(ICard card, IAlternativeCost? alternativeCost) =>
        alternativeCost switch
        {
            IFaceCastCost face => face.Face(card),
            // CR 709.3 — a split card cast any other way (no half chosen, or
            // an alternative cost such as a cast from exile) is its left half.
            _ => SplitCards.For(card)?.Left.Face,
        };

    /// <summary>
    /// CR 601.2f — the total mana cost of casting <paramref name="card"/> with
    /// <paramref name="alternativeCost"/> before X and the other cast-time
    /// reductions: for a face (a split half, a fused split card, an
    /// adventure) the face's mana cost with cost increases and reductions
    /// applied to that spell; for another alternative cost, that cost; else
    /// the printed cost with increases and reductions.
    /// </summary>
    public static ManaCost CastCost(
        ICard card, Player caster, IEnumerable<Player>? allPlayers, IAlternativeCost? alternativeCost)
    {
        if (alternativeCost is IFaceCastCost && card is Card concrete && For(card, alternativeCost) is { } face)
        {
            using (concrete.ReadAsFace(face))
                return CostReduction.GetEffectiveCost(card, caster, allPlayers);
        }
        return alternativeCost?.AlternativeManaCost ?? CostReduction.GetEffectiveCost(card, caster, allPlayers);
    }
}
