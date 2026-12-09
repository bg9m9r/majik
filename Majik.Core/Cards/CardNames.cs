namespace Majik.Core.Cards;

/// <summary>
/// #4390 — the names an object has now, the one reader for "has the chosen
/// name". A card cast as a face has that face's name (CR 709.3a, 712, 715.3b).
/// A split card, and a fused split spell, has both halves' names and never the
/// combined one: it has the chosen name if either is it (CR 201.3, 709.4a,
/// 709.4d). Any other card built under a combined data name (a pathway land,
/// a transforming card, a reversible printing) has only its front face's name
/// (CR 712.8a).
/// </summary>
public static class CardNames
{
    /// <summary>How a card's two names are joined, in card data and in
    /// <see cref="Card.Name"/>.</summary>
    private const string Join = " // ";

    public static IReadOnlyList<string> Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        // CR 708.2a — a face-down permanent or spell has no name.
        if (card is Permanent { IsFaceDown: true, Zone: Zones.ZoneType.Battlefield or Zones.ZoneType.Stack }) return [];
        var names = card.Name.Split(Join);
        return names.Length == 1 || Game.SplitCards.For(card) is not null ? names : [names[0]];
    }

    /// <summary>Whether <paramref name="card"/> has <paramref name="name"/>.</summary>
    public static bool Has(ICard card, string name) =>
        Of(card).Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>CR 201.2a — whether two permanents have the same name now, the
    /// one comparison of two objects' names: one with no name (face down) has
    /// the same name as none, not even another with no name.</summary>
    public static bool Shared(Permanent one, Permanent other)
    {
        var name = one.GetEffectiveName();
        return name.Length > 0 && string.Equals(name, other.GetEffectiveName(), StringComparison.Ordinal);
    }
}
