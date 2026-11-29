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

    /// <summary>CR 712.8 — the face a modal double-faced card's back-face cast
    /// puts on the stack, or null when the card has no castable back face.</summary>
    public static SpellFace? BackFace(ICard card, Player caster) =>
        card is Card { MdfcState.CastableBackFace: { } back } ? back.SpellFace(caster) : null;

}
