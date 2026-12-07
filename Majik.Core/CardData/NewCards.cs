namespace Majik.Core.CardData;

/// <summary>
/// #4633 — a card new to the pool is not playable until it has a card
/// definition. The binders pick up single lines of a new card's text (a
/// keyword, a draw), so without this a new card is offered half-working.
/// Nothing is listed by hand: the rule reads the seed.
/// </summary>
internal static class NewCards
{
    /// <summary>The last refresh before this rule. A card first released after
    /// it needs a definition. Not to be moved forward by a later refresh:
    /// every later release is after it.</summary>
    internal const string ReleasedAfter = "2026-06-23";

    // The names of the embedded pool's new cards that have no definition,
    // under every name a built card can carry.
    private static readonly Lazy<HashSet<string>> Awaiting = new(() => Names(
        EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue)));

    /// <summary>Whether the row is new: released after <see cref="ReleasedAfter"/>,
    /// or brought into the pool by a later refresh (an old card a reprint has
    /// made legal keeps its old release date).</summary>
    internal static bool IsNew(CardEntity card) =>
        card.JoinedPool is not null
        || string.CompareOrdinal(card.FirstReleased, ReleasedAfter) > 0;

    /// <summary>Whether <paramref name="name"/> is a new card, or a face of
    /// one, with no card definition.</summary>
    internal static bool AwaitsDefinition(string name) =>
        // The factory check first: the pool's own load asks about names that
        // have one, and must not read the pool.
        !EmbeddedCardRepository.HasFactory(name) && Awaiting.Value.Contains(name);

    private static HashSet<string> Names(IReadOnlyList<CardEntity> pool)
    {
        var rowNames = pool.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in pool)
        {
            if (!IsNew(card) || EmbeddedCardRepository.HasFactory(card.Name)) continue;
            names.Add(card.Name);
            // A face that is also a card of its own stays that card.
            foreach (var face in card.Faces)
                if (!rowNames.Contains(face.Name)) names.Add(face.Name);
        }
        return names;
    }
}
