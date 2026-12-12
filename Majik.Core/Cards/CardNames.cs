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
    public static IReadOnlyList<string> Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card is Permanent { IsFaceDown: true } || card is Card { IsExiledFaceDown: true }) return [];
        var effective = card is Permanent { Zone: Zones.ZoneType.Battlefield } permanent
            ? permanent.GetEffectiveName() : card.Name;
        if (effective.Length == 0) return [];
        if (card is Card c)
        {
            var copy = Definitions.SelectedFaces.CopyOn(c);
            var selected = copy is null ? Definitions.SelectedFaces.Physical(c) : copy.Faces;
            if (selected is not null)
            {
                var names = selected.Faces.Select(face => face.Printed.Name).Distinct(StringComparer.Ordinal).ToArray();
                // A layer can replace the printed name of the whole object (CR 707.9b).
                if (copy is not null && effective != string.Join(" // ", names)) return [effective];
                if (copy is null && effective != c.Name) return [effective];
                return names;
            }
            if (effective == c.Name && c.CastFace is not { Selection: not Definitions.FaceSelection.Both }
                && Game.SplitCards.For(c) is { } split) return [split.Left.Name, split.Right.Name];
        }
        return [effective];
    }

    /// <summary>CR 201.2a, 201.3. Compare the active names of the two objects, including Oracle aliases.</summary>
    public static bool Has(ICard card, string name) =>
        Of(card).Any(n => Equal(n, name));

    internal static bool Equal(string name, string other) =>
        name.Length > 0 && other.Length > 0
        && string.Equals(CardData.CardNameAliases.Resolve(name), CardData.CardNameAliases.Resolve(other),
            StringComparison.OrdinalIgnoreCase);

    public static bool Shared(Permanent one, Permanent other) =>
        Of(one).Select(CardData.CardNameAliases.Resolve).Intersect(Of(other).Select(CardData.CardNameAliases.Resolve),
            StringComparer.OrdinalIgnoreCase).Any();
}
