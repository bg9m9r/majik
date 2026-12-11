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

    /// <summary>
    /// CR 601.3e — whether <paramref name="card"/> may be cast as at least one
    /// of the spells it can be: its printed self, an adventurer's adventure
    /// (CR 715.3), either half of a split card (CR 709.3) or a modal
    /// double-faced card's back spell face (CR 712.8). A permission's own
    /// filter ("creature spells", "artifact spells") is judged against the
    /// spell as it will be cast, so each face is read as it would be cast
    /// while <paramref name="meets"/> is asked.
    /// </summary>
    public static bool AnyFaceMeets(ICard card, Player caster, Func<ICard, bool> meets)
    {
        if (card is not Card concrete) return meets(card);
        var split = SplitCards.For(card);
        // A split card is never cast as its printed self: its halves are the spells.
        if (split is null && Judged(concrete, null, meets)) return true;
        if (concrete.AdventureSpec is { } adventure
            && Judged(concrete, SpellFace.Spell(adventure.Name, adventure.ManaCost, adventure.AdventureType) with { Selection = Definitions.FaceSelection.Back }, meets))
        {
            return true;
        }
        if (split is not null && (Judged(concrete, split.Left.Face, meets) || Judged(concrete, split.RightFace, meets)))
        {
            return true;
        }
        if (CastConvertedCost.Of(card) is { } converted && Judged(concrete, converted.Face(card), meets)) return true;
        return concrete.MdfcState is { CanCastEitherFace: true, CastableBackFace: { IsLand: false } back }
            && Judged(concrete, back.SpellFace(caster), meets);
    }

    private static bool Judged(Card card, SpellFace? face, Func<ICard, bool> meets)
    {
        using var asCast = card.ReadAsFace(face);
        return meets(card);
    }
}
