namespace Majik.Core.Cards;

/// <summary>
/// #4390 — the names an object has now, the one reader for "has the chosen
/// name". A card cast as a face has that face's name (CR 709.3a, 712, 715.3b).
/// A split card, and a fused split spell, has both halves' names and never the
/// combined one: it has the chosen name if either is it (CR 201.3, 709.4a,
/// 709.4d).
/// </summary>
public static class CardNames
{
    /// <summary>How <see cref="Card.Name"/> joins a split card's two names.</summary>
    private const string Join = " // ";

    public static IReadOnlyList<string> Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Name.Split(Join);
    }

    /// <summary>Whether <paramref name="card"/> has <paramref name="name"/>.</summary>
    public static bool Has(ICard card, string name) =>
        Of(card).Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
}
