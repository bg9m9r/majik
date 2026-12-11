using Majik.Core.Cards;

namespace Majik.Core.Rules;

/// <summary>
/// #4118 — a spell's mana value on the stack (CR 202.3): its mana cost with
/// each X counted as the value announced for it (CR 202.3e, 107.3a). {X}{X}
/// with X = 1 is 2. The one place this is computed; elsewhere (a card in a
/// hand, a permanent) X is 0 and the mana value is the printed one.
/// </summary>
public static class SpellManaValue
{
    public static int Of(ICard card) => With(card, 0);

    public static int Of(Spells.ISpell spell) => With(BasisOf(spell), spell.ChosenX ?? 0);

    // CR 707.2, 709.3. A copy keeps the mana-value basis of the face(s) copied,
    // including their X symbols, even if the physical card changes zones.
    internal static ValueObjects.ManaCost BasisOf(Spells.ISpell spell) =>
        (spell as Spells.Spell)?.CopiedManaValueBasis ?? BasisOf(spell.Card);

    /// <summary>The mana value with X taken as <paramref name="x"/>, whatever
    /// the card still carries from an earlier cast.</summary>
    internal static int With(ICard card, int x) => With(BasisOf(card), x);

    private static ValueObjects.ManaCost BasisOf(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card switch
        {
            Card permanent when Definitions.SelectedFaces.CopyOn(permanent) is { Faces.IsFlip: true } copy
                => ValueObjects.ManaCost.Parse(copy.Values.ManaCost),
            Card concrete => concrete.ManaCostValue,
            _ => ValueObjects.ManaCost.Parse(card.ManaCost),
        };
    }

    internal static int With(ValueObjects.ManaCost cost, int x) => cost.TotalValue + x * cost.XSymbols;
}
