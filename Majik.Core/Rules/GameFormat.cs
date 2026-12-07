namespace Majik.Core.Rules;

/// <summary>
/// The constructed format a game is played in (CR 100.2), Modern unless the
/// game says otherwise. Which cards a deck may hold is card data
/// (<see cref="CardData.CardEntity.LegalityIn"/>). These formats share the
/// deck rules <see cref="DeckValidator"/> checks; a format with other deck
/// rules (Commander) is added together with those rules.
/// </summary>
public enum GameFormat
{
    Modern,
    Standard,
    Pioneer,
    Legacy,
    Vintage,
    Pauper,
}

/// <summary>Whether a card may be in a deck of one format.</summary>
public enum CardLegality
{
    /// <summary>The card is not part of the format.</summary>
    NotLegal,

    Legal,

    /// <summary>One copy in main deck and sideboard together (Vintage).</summary>
    Restricted,

    /// <summary>No copy.</summary>
    Banned,
}

public static class GameFormats
{
    /// <summary>The format's name in Scryfall's <c>legalities</c>, the key of
    /// <see cref="CardData.CardEntity.Legalities"/>.</summary>
    public static string Key(this GameFormat format) => format switch
    {
        GameFormat.Modern => "modern",
        GameFormat.Standard => "standard",
        GameFormat.Pioneer => "pioneer",
        GameFormat.Legacy => "legacy",
        GameFormat.Vintage => "vintage",
        GameFormat.Pauper => "pauper",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };
}
