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
    public static int Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var cost = card is Card concrete
            ? concrete.ManaCostValue
            : Majik.Core.ValueObjects.ManaCost.Parse(card.ManaCost);
        var x = (card as Card)?.PendingCastX ?? 0;
        return cost.TotalValue + x * cost.XSymbols;
    }
}
