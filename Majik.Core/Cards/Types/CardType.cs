namespace Majik.Core.Cards.Types;

/// <summary>
/// Card types as defined in Magic: The Gathering rules (Rule 3).
/// Cards can have multiple types.
/// </summary>
public enum CardType
{
    /// <summary>
    /// Artifact card type.
    /// </summary>
    Artifact,

    /// <summary>
    /// Creature card type.
    /// </summary>
    Creature,

    /// <summary>
    /// Enchantment card type.
    /// </summary>
    Enchantment,

    /// <summary>
    /// Instant card type.
    /// </summary>
    Instant,

    /// <summary>
    /// Land card type.
    /// </summary>
    Land,

    /// <summary>
    /// Planeswalker card type.
    /// </summary>
    Planeswalker,

    /// <summary>
    /// Sorcery card type.
    /// </summary>
    Sorcery,

    /// <summary>
    /// Kindred card type (CR 205.2a, 308), formerly "Tribal". A kindred card
    /// also has another card type, and its subtypes are creature types.
    /// </summary>
    Kindred,

    /// <summary>Rule 310. Printed battle type, including Siege fronts.</summary>
    Battle
}

/// <summary>What card types allow.</summary>
internal static class CardTypeRules
{
    /// <summary>CR 205.3d, 205.3m, 308 — only a creature or a kindred object has
    /// creature types. Both layer systems ask once layer 4 has applied
    /// (CR 613.1d) and take every creature type from any other object, whatever
    /// gave it them (#5164).</summary>
    public static bool CanHaveCreatureTypes(this IReadOnlyCollection<CardType> types) =>
        types.Contains(CardType.Creature) || types.Contains(CardType.Kindred);
}

/// <summary>Reads a card type as card data writes it.</summary>
public static class CardTypeWords
{
    /// <summary>A card type by its name, or by "Tribal", Kindred's former name.</summary>
    public static bool TryParse(string word, out CardType type)
    {
        if (!string.Equals(word, "Tribal", StringComparison.OrdinalIgnoreCase))
            return Enum.TryParse(word, ignoreCase: true, out type);
        type = CardType.Kindred;
        return true;
    }
}
