using Majik.Core.Cards.Types;

namespace Majik.Core.Cards;

/// <summary>
/// CR 205.4c / 305.8 — a basic land card is a land with the basic supertype:
/// the ten basic lands, the snow-covered ones and Wastes, whatever their name.
/// "Basic land card" is checked by supertype and type, never by name.
/// </summary>
public static class BasicLand
{
    /// <summary>Whether <paramref name="card"/> is a basic land (CR 205.4c).</summary>
    public static bool Is(ICard card) =>
        card is not null && CurrentTypes.HasType(card, CardType.Land) && card.HasSupertype(CardSupertype.Basic);
}
