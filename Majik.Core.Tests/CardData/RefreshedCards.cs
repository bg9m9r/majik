using Majik.Core.CardData;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4633 — a card a seed refresh added that has no card definition is refused
/// outright (<c>NewCards</c>), whatever the binders make of its text. The pool
/// guards about what a castable spell's binding does leave it out; it comes
/// back into them as soon as it has a definition.
/// </summary>
internal static class RefreshedCards
{
    public static bool IsRefused(CardEntity card) =>
        card.JoinedPool is not null && NewCards.AwaitsDefinition(card.Name);
}
